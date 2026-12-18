"""Isolated black-side participant and read-only site scorekeeper for a Windows recording.

Run beside gomoku.py and collaboration.py.  The controller creates an empty
directory and writes a fresh, empty wait-N marker after each observed user
handoff. No click is issued for White or without the site's Black turn.
Only ready, finished, failed and the Edge HWND are for the controller.
events.jsonl is a separate after-the-fact audit, never input to the assistant.
"""
import argparse
from contextlib import redirect_stdout
from io import StringIO
import json
import os
from pathlib import Path
import re
import stat
import sys
import time

from collaboration import history
from gomoku import DEFAULT_CHANNEL, child_environment, open_board


# Deterministic synthetic user, independent of provider output. Skip occupied
# intersections. The site alone supplies White's moves and the match outcome.
OPENING = "H8 G8 I8 F8 J8 H7 H9 H6 H10 G7 G9 F6 F10 I7 I9 J6 J10".split()
ALL = [f"{col}{row}" for row in range(1, 16) for col in "ABCDEFGHIJKLMNO"]
BLACK = OPENING + [cell for cell in ALL if cell not in OPENING]
RESULTS = {"黑方获胜！": "black", "白方获胜！": "white", "平局！": "draw", "平局": "draw"}


def require(condition, reason):
    if not condition:
        raise RuntimeError(reason)


def marker(path):
    try:
        data = path.lstat()
    except FileNotFoundError:
        return False
    require(stat.S_ISREG(data.st_mode) and data.st_size == 0, "invalid handoff marker")
    return True


def permitted(home, number):
    # Markers persist. Do not consume a second request while waiting for White.
    for flag in home.glob("wait-*"):
        match = re.fullmatch(r"wait-([1-9][0-9]{0,2})", flag.name)
        require(match and int(match[1]) <= number <= 113 and marker(flag),
                "out-of-sequence or invalid wait marker")
    return marker(home / f"wait-{number}")


def foreground(expected_pid, *, opening=False):
    """Verify the top-level browser before publishing its HWND or clicking."""
    if sys.platform != "win32":
        return 0  # local headless harness only
    import ctypes as c
    from ctypes import wintypes as w
    user, kernel = c.WinDLL("user32"), c.WinDLL("kernel32")
    user.GetForegroundWindow.restype = w.HWND
    user.GetClassNameW.argtypes = [w.HWND, w.LPWSTR, c.c_int]
    user.GetWindowTextW.argtypes = [w.HWND, w.LPWSTR, c.c_int]
    user.GetWindowThreadProcessId.argtypes = [w.HWND, c.POINTER(w.DWORD)]
    kernel.OpenProcess.argtypes = [w.DWORD, w.BOOL, w.DWORD]
    kernel.OpenProcess.restype = w.HANDLE
    kernel.QueryFullProcessImageNameW.argtypes = [w.HANDLE, w.DWORD, w.LPWSTR, c.POINTER(w.DWORD)]
    kernel.CloseHandle.argtypes = [w.HANDLE]
    hwnd = user.GetForegroundWindow()
    pid = w.DWORD()
    name = c.create_unicode_buffer(32768)
    if opening:
        candidates,diagnostics = [],[0]*6
        enum = c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
        user.IsWindowVisible.argtypes = [w.HWND]
        user.GetWindowRect.argtypes=[w.HWND,c.POINTER(w.RECT)]
        user.ShowWindow.argtypes=[w.HWND,c.c_int]
        @enum
        def scan(window, data):
            owner,rect = w.DWORD(),w.RECT()
            diagnostics[0]+=1
            if not user.GetWindowThreadProcessId(window, c.byref(owner)):
                return True
            chrome = user.GetClassNameW(window, name, 256) and name.value == "Chrome_WidgetWin_1"
            diagnostics[1]+=int(bool(chrome))
            if owner.value != expected_pid:
                return True
            diagnostics[2]+=1
            if not chrome:
                return True
            diagnostics[3]+=1
            if not user.GetWindowRect(window, c.byref(rect)) or rect.right-rect.left < 720 or rect.bottom-rect.top < 480:
                return True
            diagnostics[4]+=1
            if user.IsWindowVisible(window):
                diagnostics[5]+=1
            candidates.append(window)
            return True
        user.EnumWindows.argtypes = [enum, w.LPARAM]
        user.EnumWindows(scan, 0)
        require(len(candidates) == 1, f"Edge HWND inventory {diagnostics}")
        if not user.IsWindowVisible(candidates[0]):
            user.ShowWindow(candidates[0],3)
            raise RuntimeError("waiting for window visibility")
        hwnd = candidates[0]
    require(hwnd and user.GetClassNameW(hwnd, name, 256) and
            name.value == "Chrome_WidgetWin_1", "browser not foreground")
    require(user.GetWindowTextW(hwnd, name, 2048),
            "browser title changed")
    require(user.GetWindowThreadProcessId(hwnd, c.byref(pid)) and pid.value == expected_pid, "unknown foreground owner")
    handle = kernel.OpenProcess(0x1000, False, pid.value)
    require(handle, "unknown foreground process")
    try:
        size = w.DWORD(len(name))
        require(kernel.QueryFullProcessImageNameW(handle, 0, name, c.byref(size))
                and Path(name.value).name.lower() == "msedge.exe", "wrong foreground process")
    finally:
        kernel.CloseHandle(handle)
    return hwnd


def prepare(board):
    from playwright.sync_api import expect
    page = board.page
    page.bring_to_front()
    page.wait_for_timeout(260)
    height = page.evaluate("window.innerHeight")
    box = board.canvas.bounding_box()
    require(box and box["width"] >= 320, "board missing or too small")
    # Keep the title and upper-center voice bar clear of the board. This
    # uses the browser's normal scroll, never alters page styling or content.
    desired = min(height - box["height"] - 58, 133)
    if desired > box["y"] + 2:
        page.mouse.move(8, 8)
        page.mouse.wheel(0, round(box["y"] - desired))
        page.wait_for_timeout(260)
    for item in (board.canvas, board.history, page.get_by_text("黑方回合", exact=True)):
        expect(item).to_be_in_viewport(ratio=1)
    page.set_default_timeout(1800)
    require(history(board.history.inner_text()) == [], "not a fresh match")
    board.check_session()
    if sys.platform == "win32":
        # Read the disposable browser PID only. Page role, moves, bounds and
        # coordinates never enter the product or the planner.
        control = page.context.browser.new_browser_cdp_session()
        try:
            [board.process] = [p["id"] for p in control.send("SystemInfo.getProcessInfo")["processInfo"] if p["type"] == "browser"]
        finally:
            control.detach()
    else:
        board.process = None
    # A fresh Edge profile can update its native title shortly after load.
    for _ in range(12):
        try:
            return foreground(board.process, opening=True)
        except RuntimeError:
            page.wait_for_timeout(100)
    return foreground(board.process, opening=True)


def terminal(page):
    if page.get_by_role("button", name="再玩一局", exact=True).is_visible():
        for title, winner in RESULTS.items():
            status = page.get_by_text(title, exact=True)
            if status.count() == 2 and status.first.is_visible() and status.last.is_visible():
                return winner
        raise RuntimeError("unverified result dialog")
    return None


def accept(before, after):
    # One new move at a time, no reset, rewrite, silent extra click, or Black
    # move not explained by this recorder's single pending user action.
    require(after[:len(before)] == before, "site rewrote the match history")
    if len(after) > len(before):
        require(len(before) % 2 and len(after) == len(before) + 1,
                "unexpected move in public log")
        return after[-1].split()[1]
    return None


def verify_result(rows, winner):
    n = len(rows)
    require((winner == "black" and n >= 9 and n % 2 == 1)
            or (winner == "white" and n >= 10 and n % 2 == 0)
            or (winner == "draw" and n == 225), "result inconsistent with public log")


def choose(rows):
    used = {row.split()[1] for row in rows}
    return next(cell for cell in BLACK if cell not in used)


def windows_black(board, hwnd, rows, home, log, cell, x, y):
    """One physical-pointer turn, scoped to this Playwright browser and its current canvas."""
    import ctypes as c
    from ctypes import wintypes as w

    class Mouse(c.Structure):
        _fields_ = [("x", w.LONG), ("y", w.LONG), ("data", w.DWORD),
                    ("flags", w.DWORD), ("time", w.DWORD), ("extra", c.c_size_t)]

    class Input(c.Structure):
        # MOUSEINPUT is the largest member of the INPUT union.
        _fields_ = [("kind", w.DWORD), ("mouse", Mouse)]

    class Last(c.Structure):
        _fields_ = [("size", w.UINT), ("time", w.DWORD)]

    user = c.WinDLL("user32")
    user.SendInput.argtypes = [w.UINT, c.POINTER(Input), c.c_int]
    user.SendInput.restype = w.UINT
    user.GetLastInputInfo.argtypes = [c.POINTER(Last)]
    user.GetCursorPos.argtypes = [w.LPPOINT]
    for fn in [user.IsWindowVisible, user.IsWindowEnabled, user.IsIconic, user.GetDpiForWindow]:
        fn.argtypes = [w.HWND]
    user.GetWindowRect.argtypes = user.GetClientRect.argtypes = [w.HWND, w.LPRECT]
    user.ClientToScreen.argtypes = [w.HWND, w.LPPOINT]
    user.WindowFromPoint.argtypes = [w.POINT]
    user.WindowFromPoint.restype = w.HWND
    user.GetAncestor.argtypes = [w.HWND, w.UINT]
    user.GetAncestor.restype = w.HWND
    user.GetWindowThreadProcessId.argtypes = [w.HWND, c.POINTER(w.DWORD)]
    user.SetThreadDpiAwarenessContext.argtypes = [w.HANDLE]
    user.SetThreadDpiAwarenessContext.restype = w.HANDLE

    def tick():
        value = Last(c.sizeof(Last), 0)
        require(user.GetLastInputInfo(c.byref(value)), "missing Windows input timestamp")
        return value.time

    def cursor():
        p = w.POINT()
        require(user.GetCursorPos(c.byref(p)), "cannot confirm physical pointer")
        return p.x, p.y

    def geometry():
        root, client, p = w.RECT(), w.RECT(), w.POINT()
        require(foreground(board.process) == hwnd and user.IsWindowVisible(hwnd)
                and user.IsWindowEnabled(hwnd) and not user.IsIconic(hwnd)
                and user.GetWindowRect(hwnd, c.byref(root)) and user.GetClientRect(hwnd, c.byref(client))
                and user.ClientToScreen(hwnd, c.byref(p)), "browser client unavailable")
        require(user.GetSystemMetrics(80) == 1, "expected one isolated display")
        return ((root.left, root.top, root.right, root.bottom), p.x, p.y, client.right, client.bottom,
                user.GetDpiForWindow(hwnd), user.GetSystemMetrics(0), user.GetSystemMetrics(1))

    def hit(point):
        child = user.WindowFromPoint(w.POINT(*point))
        pid = w.DWORD()
        return (0 <= point[0] < sw and 0 <= point[1] < sh and child
                and user.GetAncestor(child, 2) == hwnd and user.GetWindowThreadProcessId(child, c.byref(pid))
                and pid.value == board.process)

    def guard(*points):
        require(geometry() == expected and all(hit(point) for point in points),
                "another window covers the browser input")
        require(all(not (user.GetAsyncKeyState(k) & 0x8000) for k in (1, 2, 4, 5, 6, 16, 17, 18, 91, 92)),
                "held mouse button or modifier")
        require(not marker(home / "stop") and permitted(home, len(rows) // 2 + 1), "user turn withdrawn")

    def motion(point):
        # Absolute input on the one verified display, aimed at the pixel center.
        return Input(0, Mouse((point[0]*65536 + 32768)//sw, (point[1]*65536 + 32768)//sh,
                              0, 0x8001, 0, 0))

    def hover(point):
        guard(point)
        probe.evaluate("p => p.reset()")
        event = motion(point)
        require(user.SendInput(1, c.byref(event), c.sizeof(Input)) == 1, "mouse move rejected")
        for _ in range(8):
            board.page.wait_for_timeout(18)
            sample = probe.evaluate("p => p.read()")
            if sample and cursor() == point:
                return sample
        raise RuntimeError("page did not receive the intended physical movement")

    def check_page():
        board.check_session()
        require(history(board.history.inner_text()) == rows and not terminal(board.page)
                and board.page.get_by_text("黑方回合", exact=True).is_visible(),
                "black turn changed before native input")
        # No DOM edits. Only the game surface or document may have focus.
        return board.canvas.evaluate("""(c,[x,y]) => {
            const r = c.getBoundingClientRect(), v = visualViewport;
            if (!document.hasFocus() || document.visibilityState !== 'visible' ||
                ![document.body, document.documentElement, c].includes(document.activeElement) ||
                document.elementFromPoint(x,y) !== c || !v || v.scale !== 1 ||
                v.offsetLeft || v.offsetTop || r.width < 320 || r.left < 0 || r.top < 0 ||
                r.right > innerWidth || r.bottom > innerHeight) return null;
            const safe = (a,b) => {
                const el = document.elementFromPoint(a,b);
                return el && !el.closest('a,button,select,input,textarea,iframe,canvas,video,[role=button],[contenteditable]') &&
                    getComputedStyle(el).cursor !== 'pointer';
            };
            for (const a of [24,innerWidth-36]) for (const b of [0.65,0.45,0.75].map(n=>Math.round(innerHeight*n))) {
                if ((a < r.left-12 || a > r.right+12) &&
                    [a-8,a,a+8].every(i=>[b-8,b,b+8].every(j=>safe(i,j))))
                    return [innerWidth, innerHeight, devicePixelRatio, a,b, r.left,r.top,r.width,r.height,
                            scrollX,scrollY,c.width,c.height];
            }
            return null;
        }""", [x, y])

    old = user.SetThreadDpiAwarenessContext(-4)
    require(old, "cannot check physical display units")
    probe = None
    try:
        view = check_page()
        require(view, "focus, canvas or safe page margin unavailable")
        width, height, scale, a, b, left, top, size_x, size_y, *_ = view
        require(abs(left + size_x * (ord(cell[0])-64)/16 - x) < 0.5
                and abs(top + size_y * int(cell[1:])/16 - y) < 0.5,
                "board moved before native input")
        expected = geometry()
        _, ox, oy, cw, ch, dpi, sw, sh = expected
        inset = (cw - width*scale)/2
        require(0 < dpi <= 384 and abs(dpi/96 - scale) < 0.01 and -1 <= inset <= 24*scale
                and 0 <= ch - height*scale <= 280*scale, "browser geometry or zoom mismatch")
        before = tick()
        park = round(ox + inset + a*scale), round(oy + ch - inset - (height-b)*scale)
        if cursor() == park:
            park = park[0], park[1] + round(4*scale)
        # A passive trusted mousemove sample measures the actual content
        # origin. No guessed browser-toolbar height can authorize a click.
        probe = board.canvas.evaluate_handle("""c => {
            let sample = null;
            const watch = e => {
                if (e.isTrusted) sample = [e.clientX, e.clientY, e.target === c, e.buttons];
            };
            window.addEventListener('mousemove', watch, {capture:true, passive:true});
            return { read:()=>sample, reset:()=>{sample=null;},
                     close:()=>window.removeEventListener('mousemove',watch,true) };
        }""")
        px, py, over, buttons = hover(park)
        require(not over and not buttons and abs(px-a) <= 8 and abs(py-b) <= 8,
                "could not confirm the clear page margin")
        target = round(park[0] + (x-px)*scale), round(park[1] + (y-py)*scale)
        tx, ty, over, buttons = hover(target)
        aimed = tick()
        require(over and not buttons and abs(tx-x) <= 2 and abs(ty-y) <= 2,
                "system pointer did not hit the selected black intersection")
        require(check_page() == view, "page changed during pointer movement")
        log("black_input", cell=cell, source="SendInput", before_tick=before, hover_tick=aimed)
        # One native down/up. Dwell briefly as a participant would, then
        # move into the verified margin without issuing another click.
        # Never send a second click, even if the site's response is uncertain.
        events = (Input * 2)(Input(0, Mouse(0, 0, 0, 2, 0, 0)),
                             Input(0, Mouse(0, 0, 0, 4, 0, 0)))
        guard(target, park)
        require(cursor() == target and tick() == aimed, "pointer changed before black input")
        sent = user.SendInput(2, events, c.sizeof(Input))
        if sent == 1:
            user.SendInput(1, c.byref(events[1]), c.sizeof(Input))  # release only
        require(sent == 2, "incomplete native mouse input")
        log("black_released", cell=cell, tick=tick())
        board.page.wait_for_timeout(175)
        guard(target, park)
        require(cursor() == target, "cursor displaced before parking")
        event = motion(park)
        require(user.SendInput(1, c.byref(event), c.sizeof(Input)) == 1, "native pointer park failed")
        for _ in range(8):
            board.page.wait_for_timeout(16)
            if cursor() == park and tick() != before:
                break
        require(cursor() == park and tick() != before, "native input not observed or pointer displaced")
        log("black_parked", cell=cell, tick=tick())
    finally:
        user.SetThreadDpiAwarenessContext(old)
        if probe is not None:
            try:
                probe.evaluate("p => p.close()")
            finally:
                probe.dispose()


def place_black(board, hwnd, rows, home, log):
    from playwright.sync_api import expect
    page = board.page
    board.check_session()
    require(len(rows) % 2 == 0 and len(rows) < 225 and not terminal(page),
            "not an active black turn")
    expect(board.canvas).to_be_in_viewport(ratio=1)
    expect(board.history).to_be_in_viewport(ratio=1)
    expect(page.get_by_text("黑方回合", exact=True)).to_be_in_viewport(ratio=1)
    cell = choose(rows)
    box = board.canvas.bounding_box()
    x = box["x"] + box["width"] * (ord(cell[0]) - 64) / 16
    y = box["y"] + box["height"] * int(cell[1:]) / 16
    require(board.canvas.evaluate("(c,[x,y]) => document.elementFromPoint(x,y) === c", [x, y]),
            "another element covers the intersection")
    require(foreground(board.process) == hwnd and history(board.history.inner_text()) == rows
            and page.get_by_text("黑方回合", exact=True).is_visible(), "turn changed before click")
    if marker(home / "stop"):
        return None
    if sys.platform == "win32":
        windows_black(board, hwnd, rows, home, log, cell, x, y)
    else:
        log("black_input", cell=cell)
        page.mouse.click(x, y)
        page.mouse.move(8, 8)
    expected = rows + [f"{len(rows) + 1}. {cell} (Black)"]
    for _ in range(12):
        current = history(board.history.inner_text())
        if current == expected:
            log("black_confirmed", cell=cell, index=len(current))
            return current
        require(current == rows, "black move did not match the intended site entry")
        page.wait_for_timeout(50)
    raise RuntimeError("black click missing in site history")


def play(board, hwnd, args, log, end):
    from playwright.sync_api import expect
    home, page = args.sync, board.page
    rows = []
    due = None
    while time.monotonic() < end:
        if marker(home / "stop"):
            return False
        board.check_session()
        latest = history(board.history.inner_text())
        white = accept(rows, latest)
        if white:
            rows = latest
            log("white_observed", cell=white, index=len(rows))
        result = terminal(page)
        # The website displays both a dialog and a status for a terminal move.
        if result:
            if history(board.history.inner_text()) != rows:
                continue  # White moved between reading the log and checking the dialog.
            verify_result(rows, result)
            board.check_session()
            log("site_result", winner=result, moves=len(rows))
            return rows
        if args.rounds and len(rows) == args.rounds * 2:
            expect(page.get_by_text("黑方回合", exact=True)).to_be_in_viewport(ratio=1)
            require(history(board.history.inner_text()) == rows, "unexpected move after target")
            log("sample_complete", rounds=args.rounds)
            return rows
        if len(rows) % 2 == 0:
            number = len(rows)//2 + 1
            if permitted(home, number):
                now = time.monotonic()
                if due is None:
                    log("handoff", number=number)
                    due = now + (0.22 if number == 2 else args.delay_ms / 1000)
                if now >= due:
                    rows = place_black(board, hwnd, rows, home, log)
                    if rows is None:
                        return False
                    due = None
            elif due is not None:
                raise RuntimeError("handoff withdrawn")
        page.wait_for_timeout(95)
    raise RuntimeError("observation expired without the requested result")


def run(args):
    home = args.sync
    home.mkdir(exist_ok=True, parents=True)
    require(not any(home.iterdir()), "use a new, empty sync directory")
    start = time.monotonic()
    with (home / "events.jsonl").open("x", encoding="utf-8") as audit:
        def record(event, **fields):
            data = dict(event=event, utc_ms=time.time_ns() // 1_000_000,
                        elapsed_ms=round((time.monotonic() - start) * 1000), **fields)
            print(json.dumps(data, separators=(",", ":")), file=audit, flush=True)

        def announce(name):
            (home / name).touch(exist_ok=False)

        try:
            # Suppress the shared probe's geometry diagnostics; not an IPC
            # channel. Never send model credentials to Playwright or Edge.
            with redirect_stdout(StringIO()), open_board(DEFAULT_CHANNEL, headless=sys.platform != "win32") as board:
                hwnd = prepare(board)
                if marker(home / "stop"):
                    return 0
                require(not list(home.glob("wait-*")), "handoff before browser readiness")
                (home / "hwnd").write_text(str(hwnd), encoding="ascii")
                record("ready")
                announce("ready")
                end = time.monotonic() + args.seconds
                try:
                    final = play(board, hwnd, args, record, end)
                    if final:
                        announce("finished")
                        while not marker(home / "stop") and time.monotonic() < end + 5:
                            board.check_session()
                            require(history(board.history.inner_text()) == final, "move after completion")
                            board.page.wait_for_timeout(120)
                except Exception:
                    announce("failed")
                    until = time.monotonic() + 5
                    while not marker(home / "stop") and time.monotonic() < until:
                        time.sleep(0.08)
                    raise
                record("closed")
                return 0
        except Exception as error:
            reason = str(error) if type(error) is RuntimeError else type(error).__name__
            record("failure", reason=reason)
            if not (home / "failed").exists():
                announce("failed")
            print(f"Match observer failed: {reason}", file=sys.stderr, flush=True)
            return 1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sync", type=Path, required=True, help="new, empty handshake directory")
    parser.add_argument("--seconds", type=int, default=150)
    parser.add_argument("--rounds", type=int, default=3, help="0 = until the public site declares a result")
    parser.add_argument("--delay-ms", type=int, default=2400)
    args = parser.parse_args()
    if not (0 <= args.rounds <= 112 and 10 <= args.seconds <= 1800 and 250 <= args.delay_ms <= 30000):
        parser.error("invalid time or round budget")
    args.sync = args.sync.resolve()
    env = child_environment()
    os.environ.clear()
    os.environ.update(env)
    return run(args)


if __name__ == "__main__":
    sys.exit(main())
