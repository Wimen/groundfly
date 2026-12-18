"""Synthetic participant for a public website selected from a live Edge search.
Only while the voice task is paused, click a matching search result and
use the site's local two-player UI. Then play Black using the native mouse.
All White moves must appear independently. No history, URL, suggestion or
coordinates are supplied to the model or desktop assistant.
"""
import argparse, json, os, re, stat, sys, time
from pathlib import Path
from urllib.parse import urlparse, parse_qs
from collaboration import history
from gomoku import URL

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


def foreground(expected_pid):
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
    require(page.evaluate("document.hasFocus()"), "participant page lost focus")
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
    return foreground(board.process)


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
            if args.rounds == 0:
                require(len(rows) >= 9, "shorter game than expected")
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
                    delay = 0.52 if number in (2, 4) else args.delay_ms / 1000
                    due = now + delay
                if now >= due:
                    rows = place_black(board, hwnd, rows, home, log)
                    if rows is None:
                        return False
                    due = None
            elif due is not None:
                raise RuntimeError("handoff withdrawn")
        page.wait_for_timeout(95)
    raise RuntimeError("observation expired without the requested result")


ORIGIN = "https://playgomokuonline.com/zh-hans/"


def native_focus(page):
    # Playwright enables focus emulation for every CDP target when attaching.
    # Turn it off even for background tabs before checking foreground state.
    session=page.context.new_cdp_session(page)
    try:
        session.send("Emulation.setFocusEmulationEnabled",{"enabled":False})
    finally:
        session.detach()


def active(ctx):
    visible = [p for p in ctx.pages if not p.is_closed() and
               p.evaluate("document.visibilityState === 'visible' && document.hasFocus()")]
    require(len(visible) == 1, "ambiguous foreground tab")
    return visible[0]


def guard_page(page, pid, hwnd):
    require(foreground(pid) == hwnd and active(page.context) == page, "participant tab not active")
    require(not re.search(r'just a moment|security check|verify you are human|安全验证|验证您|人机验证|请稍候|captcha',
                          page.title(), re.I), "verification required")


def choice(ctx, args, log):
    """No direct navigation. Require a visible, exact HTTPS heading in live search."""
    p = active(ctx)
    guard_page(p, args.pid, args.hwnd)
    a = urlparse(p.url)
    phrase = parse_qs(a.query).get("q")
    require(a.scheme == "https" and a.hostname in ("www.bing.com", "cn.bing.com", "bing.com") and
            a.path.rstrip('/') == "/search" and phrase in (["五子棋"], ["五子棋网站"]), "search result unavailable")
    p.set_default_timeout(5500)
    log("search_document_verified")
    row = p.locator("h2 a, h3 a").filter(has_text=re.compile("五子棋"))
    target = None
    for scroll in range(6):
        guard_page(p, args.pid, args.hwnd)
        candidates = [r for r in row.all() if r.is_visible() and
                      r.evaluate("""(el, u) => {
                          const r=el.getBoundingClientRect()
                          return (el.href===u || el.href===u.slice(0,-1)) &&
                            r.width > 24 && r.height>4 && r.top>=0 && r.bottom<=innerHeight &&
                            el.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2))
                      }""", ORIGIN)]
        require(len(candidates)<=1, "ambiguous participant choice")
        log("search_read",scroll=scroll,eligible=len(candidates),headings=row.count(),
            same_host=sum(r.evaluate("el=>el.hostname==='playgomokuonline.com'") for r in row.all()))
        if candidates:
            target=candidates[0]
            break
        if scroll < 5:
            p.mouse.move(12,220)
            p.mouse.wheel(0,370)
            p.wait_for_timeout(480)
    require(target is not None, "reviewed site not offered")
    guard_page(p,args.pid,args.hwnd)
    require(target.evaluate("el => el.href") in (ORIGIN, ORIGIN[:-1]), "result changed")
    log("participant_clicks_visible_heading", scrolls=scroll)
    target.click(timeout=2800)
    for _ in range(42):
        p.wait_for_timeout(200)
        match=[tab for tab in ctx.pages if tab.url==ORIGIN and tab.evaluate("document.visibilityState==='visible'")]
        if len(match)==1:
            break
    require(len(match)==1,"reviewed homepage not reached")
    p=match[0]
    native_focus(p)
    p.set_default_timeout(7500)
    p.wait_for_load_state("domcontentloaded")
    guard_page(p,args.pid,args.hwnd)
    link=p.get_by_role("link",name=re.compile("与朋友对战"))
    link.first.wait_for()
    require(link.count()==1 and link.evaluate("el => el.href") in (URL,URL[:-1]),"local play link unavailable")
    link.scroll_into_view_if_needed()
    p.wait_for_timeout(600)
    guard_page(p,args.pid,args.hwnd)
    log("participant_opens_local_play")
    link.click()
    p.wait_for_url(URL,wait_until="domcontentloaded",timeout=9000)
    guard_page(p,args.pid,args.hwnd)
    return p


class Board:
    def __init__(self, page, args, log):
        from playwright.sync_api import expect
        self.page, self.process=page, args.pid
        self.canvas=page.locator("canvas")
        self.mode=page.locator('select:has(option[value="local"])')
        self.size=page.locator('select:has(option[value="15"])')
        self.renju=page.get_by_role("checkbox",name="禁手规则（连珠）",exact=True)
        self.history=page.get_by_role("heading",name="落子记录",exact=True).locator("..")
        self.canvas.wait_for()
        guard_page(page,self.process,args.hwnd)
        require(self.mode.count()==1 and self.mode.is_visible() and
                self.mode.locator('option[value="local"]').inner_text()=="与朋友对战","missing local play")
        page.wait_for_timeout(630)
        log("participant_sets_two_players")
        self.mode.select_option(label="与朋友对战")
        expect(page.get_by_text("执子颜色",exact=True)).to_have_count(0)
        if self.size.input_value()!="15":
            self.size.select_option(label="15×15")
        expect(self.renju).not_to_be_checked()
        expect(page.get_by_text("黑方回合",exact=True)).to_be_visible()
        self.history.wait_for()
        self.check_session()
        page.wait_for_timeout(450)
        # A harmless click on a non-interactive margin moves focus off the select.
        spot=page.evaluate("""() => {
            for (let x of [8,20,innerWidth-34,innerWidth-40]) for (let y of [205,286,351,389]) {
              const n=document.elementFromPoint(x,y)
              if(n && ['BODY','DIV','MAIN','SECTION'].includes(n.tagName) &&
                !n.closest('a,button,select,input,textarea,iframe,canvas,video,[role=button],[contenteditable]') &&
                !n.onclick && getComputedStyle(n).cursor!=='pointer') return [x,y]
            }
        }""")
        require(spot,"no clear margin")
        guard_page(page,self.process,args.hwnd)
        page.mouse.click(*spot)
        box=self.canvas.bounding_box()
        require(box,"missing surface")
        height=page.evaluate("innerHeight")
        page.mouse.wheel(0,round(box["y"]-(height-box["height"])/2))
        page.wait_for_timeout(600)
        self.check_session()
        require(self.page.evaluate("document.activeElement===document.body || document.activeElement===document.documentElement"),
                "control retained focus")

    def check_session(self):
        require(self.page.url==URL and self.mode.input_value()=="local" and self.size.input_value()=="15" and
                not self.renju.is_checked() and self.page.evaluate("document.hasFocus()"),"participant page changed")


def main():
    from playwright.sync_api import sync_playwright
    parser=argparse.ArgumentParser()
    parser.add_argument("port",type=int)
    parser.add_argument("pid",type=int)
    parser.add_argument("hwnd",type=int)
    a=parser.parse_args()
    require(sys.platform=="win32" and os.environ.get("GITHUB_ACTIONS")=="true" and
            os.environ.get("RUNNER_ENVIRONMENT")=="github-hosted" and
            os.environ.get("GROUNDFLY_WEB_APPROVED")=="1" and
            all(k not in os.environ for k in ("DASHSCOPE_API_KEY","MOSS_API_KEY","DASHSCOPE_BASE_URL")) and
            1024<=a.port<=65535 and a.pid>0 and a.hwnd>0, "only an isolated Windows test")
    a.rounds=0
    a.delay_ms=1900
    a.sync=Path("handoff")
    a.sync.mkdir(exist_ok=False)
    with (a.sync/"events.jsonl").open("x",encoding="utf-8") as audit:
        def log(event,**fields):
            print(json.dumps(dict(event=event,utc_ms=time.time_ns()//1_000_000,**fields),separators=(',',':')),
                  file=audit,flush=True)

        try:
            require(foreground(a.pid)==a.hwnd,"wrong Edge owner")
            with sync_playwright() as pw:
                browser=pw.chromium.connect_over_cdp(f"http://127.0.0.1:{a.port}",timeout=6000)
                require(len(browser.contexts)==1,"unexpected profile count")
                session=browser.new_browser_cdp_session()
                try:
                    require([p["id"] for p in session.send("SystemInfo.getProcessInfo")["processInfo"]
                             if p["type"]=="browser"]==[a.pid],"unexpected test process")
                finally:
                    session.detach()
                ctx=browser.contexts[0]
                def count():
                    return sum(p.evaluate("document.hasFocus() && !document.hidden") for p in ctx.pages)
                log("connected",pages=len(ctx.pages),active=count())
                for page in ctx.pages:
                    native_focus(page)
                ctx.pages[0].wait_for_timeout(420)
                log("native_visibility",active=count())
                page=choice(ctx,a,log)
                surface=Board(page,a,log)
                require(prepare(surface)==a.hwnd,"window changed")
                log("participant_ready")
                (a.sync/"ready").touch(exist_ok=False)
                end=time.monotonic()+165
                rows=play(surface,a.hwnd,a,log,end)
                if rows:
                    (a.sync/"finished").touch(exist_ok=False)
                    while time.monotonic()<end+8 and not marker(a.sync/"stop"):
                        surface.check_session()
                        require(history(surface.history.inner_text())==rows,"late input detected")
                        surface.page.wait_for_timeout(95)
                log("closed")
        except Exception as err:
            log("failed",category=type(err).__name__,line=next((t.lineno for t in reversed(
                __import__('traceback').extract_tb(err.__traceback__)) if t.filename.endswith('user_handoff.py') and t.name!='require'),0))
            (a.sync/"failed").touch(exist_ok=True)
            return 1
    return 0


if __name__=="__main__":
    sys.exit(main())
