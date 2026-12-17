"""Exercise the public local two-player board in a fresh Chromium profile.

--probe checks only the site's input and public move history. The separate
--driver uses the Windows client. With --match --packaged, Playwright only
observes the public history while the unpacked app handles keyboard input.
"""
import argparse
import os
from pathlib import Path
import queue
import re
import shutil
import subprocess
import sys
import threading

from playwright.sync_api import expect, sync_playwright


URL = "https://playgomokuonline.com/zh-hans/play/"
MOVES = "H8 I8 G7 I9 I7 H7 J6 G9 H6 G6".split()
TIMEOUT = 45
SECRET = re.compile(r"(?:^|_)(?:TOKEN|KEY|PASSWORD|PASSWD|CREDENTIALS?|SECRET|SECRETS|CONNECTION_STRING)(?:_|$)", re.I)


def options():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--probe", action="store_true", help="site-only mouse and move-history check")
    mode.add_argument("--driver", type=Path, help="Groundfly.Windows.Tests.dll")
    parser.add_argument("--channel", choices=("msedge", "chromium"),
                        default="msedge" if sys.platform == "win32" else "chromium")
    parser.add_argument("--qwen", action="store_true", help="two voice requests, a center hint and a move")
    parser.add_argument("--conversation", action="store_true", help="one two-turn session, replayed unless --qwen is set")
    parser.add_argument("--packaged", action="store_true", help="verify first-use setup and a user-specified move")
    parser.add_argument("--match", action="store_true", help="compatibility flag for --packaged")
    parser.add_argument("--handoff", action="store_true",
                        help="follow the board requests with a spoken switch and a Notepad edit")
    parser.add_argument("--short", action="store_true", help="stop after the first stone and occupied-cell check")
    parser.add_argument("--artifacts", type=Path)
    args = parser.parse_args()
    if args.match != args.packaged:
        parser.error("use --match and --packaged together for the portable app check")
    if args.packaged and (not args.driver or args.qwen or args.handoff or args.short or args.conversation):
        parser.error("the portable app check requires a dedicated offline Windows driver")
    if args.handoff:
        if args.short or args.conversation:
            parser.error("select one board scenario")
        args.conversation = True
    if not args.artifacts:
        folder = "qwen-board" if args.qwen else "browser"
        args.artifacts = Path("artifacts") / (folder + ("-match" if args.packaged else "-handoff" if args.handoff else "-conversation" if args.conversation else ""))
    if (args.qwen or args.conversation) and not args.driver:
        parser.error("voice requires the Windows driver")
    if args.driver:
        if (sys.platform != "win32" or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted"
                or os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("CI") != "true"):
            parser.error("a driver run requires a GitHub-hosted Windows job")
        if args.qwen and (not os.getenv("DASHSCOPE_API_KEY") or os.getenv("GITHUB_REF") != "refs/heads/main"
                          or os.getenv("GITHUB_WORKFLOW") != "Groundfly model comparison"):
            parser.error("the Qwen test requires the opted-in comparison workflow on main")
        if not args.qwen and any(os.getenv(k) for k in ("DASHSCOPE_API_KEY", "MOSS_API_KEY")):
            parser.error("an offline driver run must not inherit model credentials")
        if args.driver.name != "Groundfly.Windows.Tests.dll" or not args.driver.is_file():
            parser.error("expected the built Windows test driver DLL")
    return args


def child_environment():
    allowed = {
        "CI", "GITHUB_ACTIONS", "GITHUB_WORKFLOW", "RUNNER_ENVIRONMENT", "RUNNER_OS",
        "PATH", "PATHEXT", "COMSPEC", "SYSTEMROOT", "WINDIR", "PROGRAMFILES", "PROGRAMFILES(X86)",
        "PROGRAMW6432", "PROGRAMDATA", "TEMP", "TMP", "TMPDIR", "HOME", "HOMEDRIVE", "HOMEPATH",
        "USERPROFILE", "APPDATA", "LOCALAPPDATA", "DOTNET_ROOT", "DOTNET_ROOT_X64",
        "LANG", "LC_ALL", "DISPLAY", "XAUTHORITY", "XDG_RUNTIME_DIR",
    }
    return {k: v for k, v in os.environ.items() if k.upper() in allowed}


class Board:
    def __init__(self, page):
        self.page = page
        page.set_default_timeout(10_000)
        response = page.goto(URL, wait_until="load", timeout=40_000)
        if not response or not response.ok or page.url != URL:
            raise RuntimeError("the original public board is unavailable")
        self.canvas = page.locator("canvas")
        self.mode = page.locator('select:has(option[value="local"])')
        self.size = page.locator('select:has(option[value="15"])')
        self.history = page.get_by_role("heading", name="落子记录", exact=True).locator("..")
        self.canvas.wait_for()
        self.mode.select_option(label="与朋友对战")
        expect(page.get_by_text("执子颜色", exact=True)).to_have_count(0)
        self.size.select_option(label="15×15")
        self.moves = []

        # Wheel over a page margin, outside the scrollable move log. Only
        # standard viewport geometry is read from the browser.
        width, height, sw, sh = page.evaluate(
            "() => [window.innerWidth, window.innerHeight, screen.availWidth, screen.availHeight]")
        turn = page.get_by_text("黑方回合", exact=True)
        turn.wait_for()
        self.history.wait_for()
        boxes = [element.bounding_box() for element in (self.canvas, turn, self.history)]
        print(f"Viewport {width}x{height}, work area {sw}x{sh}, canvas/turn/log bounds {boxes}", flush=True)
        top = min(b["y"] for b in boxes)
        bottom = max(b["y"] + b["height"] for b in boxes)
        if bottom - top > height:
            raise RuntimeError("the game and move history do not fit in the viewport")
        page.mouse.move(8, 8)
        page.mouse.wheel(0, round((top + bottom - height) / 2))
        expect(self.canvas).to_be_in_viewport(ratio=1)
        self.verify()
        box = self.canvas.bounding_box()
        print(f"Viewport {width}x{height}, visible canvas {box['width']}x{box['height']}", flush=True)

    def verify(self, added=None):
        if self.page.url != URL or len(self.page.context.pages) != 1:
            raise RuntimeError("the browser left the single approved page")
        if added:
            self.moves.append(added)
        expect(self.mode).to_have_value("local")
        expect(self.size).to_have_value("15")
        turn = "白方回合" if len(self.moves) % 2 else "黑方回合"
        expect(self.page.get_by_text(turn, exact=True)).to_be_in_viewport(ratio=1)
        expect(self.canvas).to_be_in_viewport(ratio=1)
        expect(self.history).to_be_in_viewport(ratio=1)
        # Match the complete visible log, including row numbers and colors.
        rows = [f"{i}. {cell} ({'Black' if i % 2 else 'White'})"
                for i, cell in enumerate(self.moves, 1)]
        expected = "落子记录 " + (" ".join(rows) if rows else "—")
        actual = " ".join(self.history.inner_text().split())
        if actual != expected:
            raise RuntimeError(f"move log mismatch after {len(self.moves)} expected stones")
        print(f"Verified {len(self.moves)} stones, last {self.moves[-1] if self.moves else 'none'}", flush=True)

    def snapshot(self, output):
        # Only the web viewport, never a screenshot of the operating system.
        output.mkdir(parents=True, exist_ok=True)
        self.page.screenshot(path=output / f"history-{len(self.moves):02}.png")


def probe(board, moves):
    # Independent site check only. No driver process or product coordinates.
    print("SITE PROBE ONLY / Playwright mouse, no Groundfly actions", flush=True)
    for cell in moves:
        box = board.canvas.bounding_box()
        span = int(board.size.input_value()) + 1
        board.page.mouse.click(box["x"] + box["width"] * (ord(cell[0]) - ord("A") + 1) / span,
                               box["y"] + box["height"] * int(cell[1:]) / span)
        board.verify(cell)


def has_five(moves):
    points = {(ord(cell[0]), int(cell[1:])) for cell in moves}
    return any(all((x + k * dx, y + k * dy) in points for k in range(5))
               for x, y in points for dx, dy in ((1, 0), (0, 1), (1, -1), (1, 1)))


def exercise(board, args, moves, model_settings):
    replies = queue.Queue()

    def read_output(stream):
        for line in stream:
            if line.startswith(b"GF:"):
                replies.put(line.rstrip(b"\r\n"))
            else:
                sys.stderr.buffer.write(line)
                sys.stderr.buffer.flush()
        replies.put(None)

    def exchange(request, expected=None):
        if request:
            process.stdin.write((request + "\n").encode("ascii"))
            process.stdin.flush()
        try:
            answer = replies.get(timeout=TIMEOUT)
        except queue.Empty as exc:
            raise RuntimeError(f"driver timed out during {request or 'startup'}") from exc
        if answer != ("GF:" + (expected or request)).encode("ascii"):
            raise RuntimeError(f"unexpected driver response during {request or 'startup'}")
        print(answer.decode("ascii"), flush=True)

    board.page.bring_to_front()
    mode = "--browser" + ("-match" if args.packaged else "-handoff" if args.handoff else "-conversation" if args.conversation else "") + ("-qwen" if args.qwen else "")
    driver_env = child_environment() | model_settings
    if args.handoff or args.packaged:
        for name in ("GITHUB_REPOSITORY", "GITHUB_REF"):
            if name in os.environ:
                driver_env[name] = os.environ[name]
    if args.handoff and "GROUNDFLY_RECORD_HANDOFF" in os.environ:
        driver_env["GROUNDFLY_RECORD_HANDOFF"] = os.environ["GROUNDFLY_RECORD_HANDOFF"]
    if args.packaged:
        driver_env["GROUNDFLY_PACKAGED_TEST"] = str(Path("artifacts/app/Groundfly.exe").resolve(strict=True))
    with subprocess.Popen(["dotnet", str(args.driver.resolve()), mode],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, env=driver_env,
                          creationflags=subprocess.CREATE_NO_WINDOW) as process:
        reader = threading.Thread(target=read_output, args=(process.stdout,), daemon=True)
        reader.start()
        try:
            if args.packaged:
                # No browser input after setup. The app must stay idle for
                # both an invitation without a key and an unconfirmed preview.
                exchange(None, "PACKAGE EMPTY")
                board.verify()
                exchange("PREVIEW H8")
                board.verify()
                exchange("CONFIRM H8", "PLAYED H8")
                board.verify("H8")
                board.snapshot(args.artifacts)
            else:
                exchange(None, "READY")
                hints = ("POINT H8",) if args.qwen or args.conversation else (
                    "POINT A1", "POINT O8", "POINT G7", "POINT H8", "REVISE G7", "WRONG H8")
                for request in hints:
                    exchange(request)
                    board.verify()
                for cell in moves:
                    exchange(f"PLAY {cell}", f"PLAYED {cell}")
                    board.verify(cell)
                    if cell == moves[0] and not args.conversation:
                        exchange(f"REFUSE {cell}", f"REFUSED {cell}")
                        board.verify()
                    if cell in (moves[0], moves[-1]):
                        board.snapshot(args.artifacts)
                if args.handoff:
                    exchange("SWITCH", "NOTED")
                    board.verify()
            exchange("QUIT", "DONE")
            process.stdin.close()
            if process.wait(timeout=TIMEOUT):
                raise RuntimeError("driver exited unsuccessfully")
            reader.join(timeout=2)
            if reader.is_alive() or replies.get_nowait() is not None:
                raise RuntimeError("driver protocol continued after DONE")
            board.verify()
            if args.packaged:
                print("PASS / portable app, empty board until approval, only H8 after Escape and exit", flush=True)
        finally:
            if process.poll() is None:
                process.kill()


def main():
    args = options()
    # Remove the key before starting Playwright, including its Node transport.
    # The optional real model process receives just one explicitly selected credential.
    model_settings = {name: os.environ.pop(name) for name in (
        "DASHSCOPE_API_KEY", "DASHSCOPE_BASE_URL", "GROUNDFLY_REGION", "GROUNDFLY_MODEL"
    ) if name in os.environ} if args.qwen else {}
    # Do not pass a developer's shell credentials to the probe's Playwright process.
    for key in list(os.environ):
        if SECRET.search(key):
            del os.environ[key]
    moves = MOVES[:1] if args.short or args.qwen or args.conversation else MOVES
    headless = args.probe and sys.platform == "linux" and not os.getenv("DISPLAY")
    launch = {"channel": args.channel}
    if args.probe and args.channel == "chromium" and sys.platform == "linux" and shutil.which("chromium"):
        launch = {"executable_path": shutil.which("chromium")}
    with sync_playwright() as pw:
        browser = pw.chromium.launch(**launch, headless=headless, env=child_environment(),
                                     args=["--start-maximized", "--force-renderer-accessibility",
                                           "--lang=zh-CN", "--disable-features=msEdgeTranslate,Translate"])
        try:
            viewport = {"viewport": {"width": 1024, "height": 620}} if headless else {"no_viewport": True}
            context = browser.new_context(**viewport, locale="zh-CN", service_workers="block")
            context.route("**/*", lambda route: route.continue_() if route.request.url.startswith(
                "https://playgomokuonline.com/") else route.abort())
            board = Board(context.new_page())
            if args.probe:
                probe(board, moves)
            else:
                exercise(board, args, moves, model_settings)
            print("PASS / site probe only" if args.probe else "PASS / Groundfly browser driver", flush=True)
        finally:
            browser.close()


if __name__ == "__main__":
    main()
