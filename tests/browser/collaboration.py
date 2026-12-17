"""Observe one Groundfly task on a disposable Windows runner.

The app opens Edge, visits the site, prepares the board and plays white.
The observer attaches after setup, plays only black and checks the site's
public history. Live runs use random black moves. Replays use a fixed
fixture, including an Escape check. The existing-board case opens a second
public site as the user before the assistant is invoked. The only messages
to the driver are READY (existing board) and QUIT. No positions flow back.
"""
import argparse
import csv
import hashlib
import os
from pathlib import Path
import queue
import random
import re
import secrets
import subprocess
import sys
import threading
import time

from playwright.sync_api import expect, sync_playwright

from gomoku import URL, child_environment, has_five


CELLS = tuple(f"{col}{row}" for row in range(1, 16) for col in "ABCDEFGHIJKLMNO")
STONE = re.compile(rb"GF:STONE ([A-O](?:1[0-5]|[1-9]))")
REPLAY_BLACK = ("D4", "M3", "B12", "G5", "N14")
REPLAY_WHITE = ("H8", "I8", "J8", "K8", "L8")


class Failure(RuntimeError):
    """Only fixed messages and validated board coordinates are safe to print."""


def options():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--driver", required=True, type=Path, help="Groundfly.Windows.Tests.dll")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--qwen", action="store_true", help="live Qwen with random black moves")
    mode.add_argument("--cancel", action="store_true", help="replay Escape at the first white preview")
    parser.add_argument("--voice", action="store_true", help="interrupt and resume a white preview, then end by voice")
    parser.add_argument("--vision", action="store_true", help="withhold textual board state from the live model")
    parser.add_argument("--existing", action="store_true", help="start from a different user-opened public board")
    args = parser.parse_args()
    if args.existing and (args.vision or args.voice or args.cancel):
        parser.error("existing is a separate full game")
    if args.vision and (not args.qwen or args.voice or args.cancel):
        parser.error("vision requires a full live game")
    if args.voice and args.cancel:
        parser.error("voice and pointer exercises are separate")
    workflow = os.getenv("GITHUB_WORKFLOW")
    if (sys.platform != "win32" or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted"
            or os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("CI") != "true"
            or os.getenv("GITHUB_REPOSITORY") != "Wimen/groundfly"
            or workflow not in ("Windows validation", "Groundfly model comparison")):
        parser.error("expected an isolated Groundfly Windows validation or comparison job")
    if args.qwen and (not os.getenv("DASHSCOPE_API_KEY") or os.getenv("GITHUB_REF") != "refs/heads/main"
                      or workflow != "Groundfly model comparison"):
        parser.error("live play requires the opted-in Qwen comparison on main")
    if os.getenv("MOSS_API_KEY") or not args.qwen and os.getenv("DASHSCOPE_API_KEY"):
        parser.error("unexpected model credentials")
    expected = Path(__file__).resolve().parents[1] / "Groundfly.Windows.Tests/bin/Release/net10.0-windows/Groundfly.Windows.Tests.dll"
    if args.driver.resolve() != expected or not args.driver.is_file():
        parser.error("expected the repository's built Windows driver")
    return args


def prepare_environment(live):
    # Start Playwright and its Node transport with an allowlist. Only the
    # .NET process gets the opted-in provider settings. BrowserLaunch also
    # strips these settings before it starts the disposable Edge process.
    driver = child_environment()
    for key in ("GITHUB_REPOSITORY", "GITHUB_REF", "GROUNDFLY_RECORD_MATCH"):
        if key in os.environ:
            driver[key] = os.environ[key]
    if live:
        for key in ("DASHSCOPE_API_KEY", "DASHSCOPE_BASE_URL", "GROUNDFLY_REGION", "GROUNDFLY_MODEL"):
            if key in os.environ:
                driver[key] = os.environ.pop(key)
    clean = child_environment()
    os.environ.clear()
    os.environ.update(clean)
    return driver


def read_events(stream, events):
    # Timestamp when the driver writes. A slow screenshot must not inflate
    # the apparent wait between a black click and a verified white reply.
    try:
        for line in stream:
            line = line.rstrip(b"\r\n")
            if line.startswith(b"GF:"):
                events.put((time.monotonic_ns(), line))
            elif (re.fullmatch(rb"(?: *[0-9]+ ms +(?:#[0-9]+)?|PASS /|FAIL /|Recording )[ A-Za-z0-9_.,():=+/%-]{1,320}", line)
                  and not re.search(rb"(?i)://|sk-|bearer|password|secret|credential|api.key|sig=", line)):
                # Only fixed, sanitized C# diagnostics. Never log unrecognized
                # protocol messages, browser output or provider errors.
                print(line.decode("ascii"), flush=True)
    finally:
        events.put((time.monotonic_ns(), None))


def receive(events, timeout=45):
    try:
        at, message = events.get(timeout=timeout)
    except queue.Empty:
        raise Failure("driver timed out") from None
    if message is None:
        raise Failure("driver exited before the task completed")
    return at, message


class Observer:
    def __init__(self, page, folder, seed):
        self.page = page
        self.folder = folder
        self.rng = random.Random(seed) if seed is not None else None
        self.moves = []
        self.winner = None
        page.set_default_timeout(4000)
        self.canvas = page.locator("canvas")
        self.mode = page.locator('select:has(option[value="local"])')
        self.size = page.locator('select:has(option[value="15"])')
        self.renju = page.get_by_role("checkbox", name="禁手规则（连珠）", exact=True)
        self.history = page.get_by_role("heading", name="落子记录", exact=True).locator("..")
        self.again = page.get_by_role("button", name="再玩一局", exact=True)

    def identity(self):
        if (self.page.url != URL or self.page.context.pages != [self.page]
                or not self.page.evaluate("() => document.visibilityState === 'visible'")):
            raise Failure("left the verified public game")

    def verify(self):
        self.identity()
        if self.mode.input_value() != "local" or self.size.input_value() != "15" or self.renju.is_checked():
            raise Failure("expected local play on a 15 by 15 board with Renju disabled")
        expect(self.canvas).to_be_in_viewport(ratio=1)
        expect(self.history).to_be_in_viewport(ratio=1)
        if self.winner:
            expect(self.again).to_be_visible()
            title = "黑方获胜！" if self.winner == "black" else "白方获胜！"
            # The win dialog and the status above the move list must agree.
            result = self.page.get_by_text(title, exact=True)
            expect(result).to_have_count(2)
            expect(result.first).to_be_visible()
            expect(result.last).to_be_visible()
        else:
            if self.again.is_visible():
                raise Failure("premature end of game")
            turn = "白方回合" if len(self.moves) % 2 else "黑方回合"
            expect(self.page.get_by_text(turn, exact=True)).to_be_in_viewport(ratio=1)
        if " ".join(self.history.inner_text().split()) != self.expected_history():
            raise Failure(f"site history mismatch at move {len(self.moves)}")

    def expected_history(self):
        rows = [f"{i}. {cell} ({'Black' if i % 2 else 'White'})"
                for i, cell in enumerate(self.moves, 1)]
        return "落子记录 " + (" ".join(rows) if rows else "—")

    def snapshot(self, label="history"):
        self.identity()
        self.page.screenshot(path=self.folder / f"{label}-{len(self.moves):02}.jpg",
                             type="jpeg", quality=76, scale="css", caret="initial")

    def point(self, cell):
        return (ord(cell[0]) - 64) / 16, int(cell[1:]) / 16

    def black_received(self):
        expect(self.history).to_contain_text(self.expected_history(), use_inner_text=True)

    def caught_up(self):
        return " ".join(self.history.inner_text().split()) == self.expected_history()

    def black(self, events):
        if self.winner or len(self.moves) % 2:
            raise Failure("WAIT did not correspond to a black turn")
        self.verify()
        if not self.moves:
            self.snapshot()
        self.page.wait_for_timeout(1350 if not self.moves else 700)
        self.verify()
        if self.rng is None:
            turn = len(self.moves) // 2
            if turn >= len(REPLAY_BLACK) or REPLAY_BLACK[turn] in self.moves:
                raise Failure("unexpected replay position")
            cell = REPLAY_BLACK[turn]
        else:
            # Stable row-major order lets a seed reproduce a live run given
            # its public history. No proposed white move is consulted.
            cell = self.rng.choice([point for point in CELLS if point not in self.moves])
        box = self.canvas.bounding_box()
        if not box:
            raise Failure("board is no longer visible")
        col, row = self.point(cell)
        x = box["x"] + box["width"] * col
        y = box["y"] + box["height"] * row
        if not self.canvas.evaluate("(board, p) => document.elementFromPoint(...p) === board", [x, y]):
            raise Failure("the chosen black intersection is covered")
        self.identity()
        if not events.empty():
            raise Failure("driver advanced before the human acted")
        at = time.monotonic_ns()
        self.page.mouse.click(x, y)
        self.moves.append(cell)
        if has_five(self.moves[::2]):
            self.winner = "black"
            self.verify()
        else:
            # The app may already have replied by the time Playwright reads
            # the log. The next STONE must still match every row exactly.
            self.black_received()
        return cell, at

    def white(self, cell):
        if self.winner or len(self.moves) % 2 != 1 or cell in self.moves:
            raise Failure("extra, repeated or out-of-turn white stone")
        if self.rng is None and cell != REPLAY_WHITE[len(self.moves) // 2]:
            raise Failure("unexpected white move in replay")
        self.moves.append(cell)
        if has_five(self.moves[1::2]):
            self.winner = "white"
        self.verify()


class ExistingObserver(Observer):
    """A different, unmodified public application. Only this independent
    observer knows the site's URL, selectors or JavaScript history format.
    The .NET client must discover the grid from pixels and the selected mode
    from visible accessibility controls, without navigating or configuring it.
    """
    site = "https://mountmyj.github.io/gomoku/"
    digest = "20ef11aee1e514e89c8754878b34aed330ec63769969e9d3574a443baac7faba"

    def __init__(self, page, folder, seed):
        self.page = page
        self.folder = folder
        self.rng = random.Random(seed) if seed is not None else None
        self.moves = []
        self.winner = None
        page.set_default_timeout(8_000)
        response = page.goto(self.site, wait_until="load", timeout=20_000)
        if not response or response.status != 200 or hashlib.sha256(response.body()).hexdigest() != self.digest:
            raise Failure("public board version changed")
        self.canvas = page.locator("canvas#board")
        self.mode = page.locator("#mode")
        self.mode.select_option("pvp")
        self.canvas.scroll_into_view_if_needed()
        self.page.mouse.move(4, 4)
        self.verify()

    def identity(self):
        if (self.page.url != self.site or self.page.context.pages != [self.page]
                or not self.page.evaluate("() => document.visibilityState === 'visible'")):
            raise Failure("left the original user board")

    def point(self, cell):
        def axis(index):
            return (26 + 468 * index / 14) / 520
        return axis(ord(cell[0]) - 65), axis(int(cell[1:]) - 1)

    def caught_up(self):
        expected = [[ord(cell[0]) - 65, int(cell[1:]) - 1, 1 + i % 2] for i, cell in enumerate(self.moves)]
        return self.page.evaluate("() => history.map(({x,y,color}) => [x,y,color])") == expected

    def black_received(self):
        self.verify()
        if len(self.moves) == 1:
            self.page.wait_for_timeout(350)
            self.identity()
            self.page.screenshot(path=self.folder / "first-stone.png", scale="device")

    def verify(self):
        self.identity()
        if self.mode.input_value() != "pvp" or not self.caught_up():
            raise Failure(f"local mode or move history mismatch at move {len(self.moves)}")
        expect(self.canvas).to_be_in_viewport(ratio=1)
        expect(self.mode).to_be_in_viewport(ratio=1)
        label = self.page.locator("#turn-text")
        if self.winner:
            expect(label).to_have_text("黑棋胜利" if self.winner == "black" else "白棋胜利")
        else:
            expect(label).to_contain_text("白方行棋" if len(self.moves) % 2 else "黑方行棋")


def play(board, events, record, cancel=False, voice=False):
    click = None
    held = False
    while True:
        at, event = receive(events)
        if cancel and click is not None:
            if event != b"GF:CANCELLED" or at < click or board.moves != [REPLAY_BLACK[0]]:
                raise Failure("expected Escape during the first white preview")
            record(at, "cancelled", 1, "", round((at - click) / 1e6))
            # The app handles Escape. Check the public board independently
            # for a delayed click or a queued reply after cancellation.
            board.verify()
            for _ in range(6):
                board.page.wait_for_timeout(250)
                board.verify()
                if not events.empty():
                    raise Failure("driver continued after cancellation")
            board.snapshot("cancelled")
            record(time.monotonic_ns(), "unchanged", 1, board.moves[0])
            return None
        if voice and event == b"GF:HELD":
            if click is None or held or len(board.moves) != 1:
                raise Failure("unexpected voice hold")
            board.verify()
            board.snapshot("held")
            record(at, "held", 1)
            held = True
            continue
        if voice and event == b"GF:STOPPED":
            if not held or len(board.moves) != 2 or click is not None:
                raise Failure("expected exactly one verified white move after voice resume")
            board.verify()
            for _ in range(6):
                board.page.wait_for_timeout(250)
                board.verify()
                if not events.empty():
                    raise Failure("driver continued after voice stop")
            board.snapshot("stopped")
            record(at, "stopped", 2)
            return None
        if event == b"GF:WAIT":
            if voice and board.moves:
                raise Failure("asked for another black move")
            record(at, "wait", len(board.moves))
            cell, click = board.black(events)
            record(click, "black", len(board.moves), cell)
            if cancel:
                board.verify()
            if board.caught_up():
                board.snapshot()
        elif match := STONE.fullmatch(event):
            if click is None or at < click or voice and not held:
                raise Failure("white moved without a preceding black click")
            cell = match[1].decode("ascii")
            board.white(cell)
            record(at, "white", len(board.moves), cell, round((at - click) / 1e6))
            click = None
            board.snapshot()
        elif event == b"GF:FINISH":
            if not board.winner:
                raise Failure("FINISH without a winning line")
            board.verify()
            board.page.wait_for_timeout(850)
            board.verify()
            if not events.empty():
                raise Failure("driver continued after FINISH")
            board.snapshot()
            record(at, "finish", len(board.moves))
            return board.winner
        else:
            raise Failure("unexpected event during the game")


def exercise(pw, args, env, folder, record):
    variant = "-voice" if args.voice else "-vision" if args.vision else "-existing" if args.existing else ""
    flag = "--collaboration-board" + variant + ("-qwen" if args.qwen else "-cancel" if args.cancel else "")
    events = queue.Queue()
    with subprocess.Popen(["dotnet", str(args.driver.resolve()), flag], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=env,
                          creationflags=subprocess.CREATE_NO_WINDOW) as proc:
        reader = threading.Thread(target=read_events, args=(proc.stdout, events), daemon=True)
        reader.start()
        try:
            at, event = receive(events, timeout=90)
            port = re.fullmatch(rb"GF:EDGE ([0-9]{4,5})", event)
            if not port or not 1024 <= int(port[1]) <= 65535:
                raise Failure("expected the isolated Edge observation port")
            record(at, "edge", 0)
            browser = pw.chromium.connect_over_cdp(f"http://127.0.0.1:{int(port[1])}",
                                                  no_defaults=True, timeout=10_000)
            if len(browser.contexts) != 1 or len(browser.contexts[0].pages) != 1:
                raise Failure("expected one isolated page")
            observer = ExistingObserver if args.existing else Observer
            board = observer(browser.contexts[0].pages[0], folder, args.seed)
            if args.existing:
                proc.stdin.write(b"READY\n")
                proc.stdin.flush()
            try:
                winner = play(board, events, record, args.cancel, args.voice)
            except AssertionError:
                raise Failure(f"visible board or turn mismatch at move {len(board.moves)}") from None
            proc.stdin.write(b"QUIT\n")
            proc.stdin.close()
            if receive(events)[1] != b"GF:DONE" or proc.wait(timeout=20):
                raise Failure("driver did not complete cleanly")
            reader.join(timeout=2)
            if reader.is_alive() or events.get_nowait()[1] is not None:
                raise Failure("driver continued after DONE")
            if args.voice:
                print("PASS / voice hold with only black, one new white after resume, unchanged after stop", flush=True)
            elif args.cancel:
                print("PASS / replay Escape, only the opening black stone remained", flush=True)
            else:
                print(f"PASS / {args.mode} verified {len(board.moves)} stones and {winner} victory", flush=True)
        finally:
            if proc.poll() is None:
                # EOF gives the driver a chance to dispose its isolated Edge
                # profile on observer failure. Never acknowledge a failed task.
                proc.stdin.close()
                try:
                    proc.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    proc.kill()


def main():
    args = options()
    env = prepare_environment(args.qwen)
    args.mode = "model" if args.qwen else "cancel" if args.cancel else "replay"
    if args.voice:
        args.mode += "-voice"
    if args.vision:
        args.mode += "-vision"
    if args.existing:
        args.mode += "-existing"
    args.seed = secrets.randbits(64) if args.qwen else None
    seed_hex = f"{args.seed:#018x}" if args.qwen else ""
    folder = Path("artifacts") / (args.mode + "-board")
    folder.mkdir(parents=True, exist_ok=True)
    origin = time.monotonic_ns()
    source = f"random black seed {seed_hex}" if args.qwen else "fixed offline fixture"
    print(f"Observer / {args.mode}, {source}", flush=True)
    with (folder / "timing.csv").open("w", newline="", encoding="ascii") as output:
        table = csv.writer(output)
        table.writerow(["mode", "seed_hex", "elapsed_ms", "event", "move", "cell", "click_to_receipt_ms"])

        def record(at, event, move, cell="", delay=""):
            elapsed = round((at - origin) / 1e6)
            table.writerow([args.mode, seed_hex, elapsed, event, move, cell, delay])
            output.flush()
            delta = f", click to receipt {delay} ms" if delay != "" else ""
            print(f"Observer / {elapsed} ms {event} {move} {cell}{delta}", flush=True)

        with sync_playwright() as pw:
            exercise(pw, args, env, folder, record)


if __name__ == "__main__":
    try:
        main()
    except Failure as error:
        sys.exit(f"FAIL / collaboration observer: {error}")
    except Exception as error:
        # Playwright and transport exceptions can include raw page text or URLs.
        sys.exit(f"FAIL / collaboration observer: {type(error).__name__}")
