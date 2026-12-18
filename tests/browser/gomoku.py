"""Site-only smoke test of a public local two-player page.

This probe clicks a fixed sequence to check the website, independently of
Groundfly. For externally played games use collaboration.py --observe.
"""
import argparse
from contextlib import contextmanager
import os
import shutil
import sys
from unittest.mock import patch


URL = "https://playgomokuonline.com/zh-hans/play/"
MOVES = "H8 I8 G7 I9 I7 H7 J6 G9 H6 G6".split()
DEFAULT_CHANNEL = "msedge" if sys.platform == "win32" else "chromium"


def child_environment():
    allowed = {
        "CI", "GITHUB_ACTIONS", "GITHUB_WORKFLOW", "RUNNER_ENVIRONMENT", "RUNNER_OS",
        "PATH", "PATHEXT", "COMSPEC", "SYSTEMROOT", "WINDIR", "PROGRAMFILES", "PROGRAMFILES(X86)",
        "PROGRAMW6432", "PROGRAMDATA", "TEMP", "TMP", "TMPDIR", "HOME", "HOMEDRIVE", "HOMEPATH",
        "USERPROFILE", "APPDATA", "LOCALAPPDATA", "PLAYWRIGHT_BROWSERS_PATH",
        "LANG", "LC_ALL", "DISPLAY", "XAUTHORITY", "XDG_RUNTIME_DIR",
    }
    return {k: v for k, v in os.environ.items() if k.upper() in allowed}


class Board:
    def __init__(self, page):
        from playwright.sync_api import expect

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
        self.renju = page.get_by_role("checkbox", name="禁手规则（连珠）", exact=True)
        expect(self.renju).not_to_be_checked()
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

    def check_session(self):
        if self.page.url != URL or self.page.context.pages != [self.page]:
            raise RuntimeError("the browser left the single approved page")
        if self.mode.input_value() != "local" or self.size.input_value() != "15" or self.renju.is_checked():
            raise RuntimeError("the public page configuration changed")

    def verify(self, added=None):
        from playwright.sync_api import expect

        self.check_session()
        if added:
            self.moves.append(added)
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


def probe(board, moves):
    # Independent site check only. No driver process or product coordinates.
    print("SITE PROBE ONLY / Playwright mouse, no Groundfly actions", flush=True)
    for cell in moves:
        board.check_session()
        box = board.canvas.bounding_box()
        span = int(board.size.input_value()) + 1
        board.page.mouse.click(box["x"] + box["width"] * (ord(cell[0]) - ord("A") + 1) / span,
                               box["y"] + box["height"] * int(cell[1:]) / span)
        board.verify(cell)


@contextmanager
def open_board(channel, *, headless=False):
    from playwright.sync_api import sync_playwright

    launch = {"channel": channel}
    if channel == "chromium" and sys.platform == "linux" and shutil.which("chromium"):
        launch = {"executable_path": shutil.which("chromium")}
    env = child_environment()
    # Keep both browser and Playwright helper independent of provider keys.
    with patch.dict(os.environ, env, clear=True), sync_playwright() as pw:
        browser = pw.chromium.launch(**launch, headless=headless, env=env,
                                     args=["--start-maximized", "--force-renderer-accessibility",
                                           "--lang=zh-CN", "--disable-features=msEdgeTranslate,Translate"])
        try:
            viewport = {"viewport": {"width": 1024, "height": 620}} if headless else {"no_viewport": True}
            context = browser.new_context(**viewport, locale="zh-CN", service_workers="block")
            context.route("**/*", lambda route: route.continue_() if route.request.url.startswith(
                "https://playgomokuonline.com/") else route.abort())
            yield Board(context.new_page())
        finally:
            browser.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--probe", action="store_true", required=True, help="contact the public site and click test moves")
    parser.add_argument("--channel", choices=("msedge", "chromium"), default=DEFAULT_CHANNEL)
    parser.add_argument("--short", action="store_true", help="stop after verifying the first move")
    args = parser.parse_args()
    headless = sys.platform == "linux" and not os.getenv("DISPLAY")
    with open_board(args.channel, headless=headless) as board:
        probe(board, MOVES[:1] if args.short else MOVES)
        print("PASS / site probe only", flush=True)


if __name__ == "__main__":
    main()
