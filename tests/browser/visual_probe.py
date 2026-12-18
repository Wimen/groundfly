"""Temporary isolated Edge probe. Never make a move, deliver input or contact an inference service."""
import os
from pathlib import Path
import subprocess
from unittest.mock import patch
from playwright.sync_api import sync_playwright, expect
from gomoku import URL, child_environment


def inspect(pw, forced):
    flags = ["--start-maximized", "--lang=zh-CN", "--disable-features=msEdgeTranslate,Translate"]
    if forced:
        flags.append("--force-renderer-accessibility")
    browser = pw.chromium.launch(channel="msedge", headless=False, args=flags, env=child_environment())
    try:
        context = browser.new_context(no_viewport=True, locale="zh-CN", service_workers="block")
        context.route("**/*", lambda route: route.continue_() if route.request.url.startswith(
            "https://playgomokuonline.com/") else route.abort())
        page = context.new_page()
        response = page.goto(URL, wait_until="load", timeout=40000)
        if not response or not response.ok or page.url != URL:
            raise RuntimeError("public canvas not available")
        canvas = page.locator("canvas")
        canvas.wait_for()
        page.bring_to_front()
        canvas.evaluate("el => el.scrollIntoView({block:'center',behavior:'instant'})")
        page.wait_for_timeout(700)
        expect(canvas).to_be_in_viewport(ratio=1)
        box = canvas.bounding_box()
        geom = page.evaluate("() => [screenX,screenY,outerWidth,outerHeight,innerWidth,innerHeight,devicePixelRatio]")
        sx,sy,ow,oh,iw,ih,dpi = geom
        x = round((sx+(ow-iw)/2+box['x']+box['width']/2)*dpi)
        y = round((sy+oh-ih+box['y']+box['height']/2)*dpi)
        print(f"Edge warmup flag={forced}, layout={geom}, element={box}, test pixel=({x},{y})",flush=True)
        control = browser.new_browser_cdp_session()
        try:
            [pid] = [p['id'] for p in control.send("SystemInfo.getProcessInfo")['processInfo'] if p['type']=='browser']
        finally:
            control.detach()
        driver = Path("tests/Groundfly.Windows.Tests/bin/Release/net10.0-windows/Groundfly.Windows.Tests.exe").resolve()
        result = subprocess.run([driver, "--canvas-read",str(pid),str(x),str(y)], env=child_environment(),
            timeout=35,creationflags=subprocess.CREATE_NO_WINDOW,capture_output=True)
        print(result.stdout.decode("utf-8","replace"),flush=True)
        print(result.stderr.decode("utf-8","replace"),flush=True)
        print(f"Read-only probe returned {result.returncode}", flush=True)
        return result.returncode == 0
    finally:
        browser.close()



def grid(pw):
    browser = pw.chromium.launch(channel="msedge", headless=False, args=["--start-maximized"], env=child_environment())
    html = """<!doctype html><meta charset="utf-8"><style>
    body { margin: 32px; display: grid; grid-template-columns: repeat(3,220px); grid-auto-rows: 220px; }
    img,canvas { display: block; width: 180px; height: 180px; background: #c92; }
    .clip { overflow: hidden; height: 144px; }
    .wrapper { position: relative; width: 180px; height: 180px; }
    .cover { position: absolute; top: 0; right: 0; width: 80px; height: 80px; background: #abc; }
    </style>
    <canvas id="primary"></canvas>
    <img alt="Not a canvas" src="data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='180' height='180'%3E%3C/svg%3E">
    <a href="#other"><canvas id="linked"></canvas></a>
    <div role="button" tabindex="0"><canvas id="button"></canvas></div>
    <div class="clip"><canvas id="clipped"></canvas></div>
    <div class="wrapper"><canvas id="covered"></canvas><button class="cover">Overlay</button></div>
    <script>for (const el of document.querySelectorAll('canvas')) {
      el.addEventListener('click', ()=>document.title='unintended interaction');
      el.getContext('2d').fillRect(0,0,130,80);
    }</script>"""
    try:
        context = browser.new_context(no_viewport=True, service_workers="block")
        context.route("**/*",lambda r:r.fulfill(status=200,content_type="text/html",body=html))
        page=context.new_page()
        page.goto("https://visual-probe.invalid/")
        page.bring_to_front()
        page.wait_for_timeout(600)
        sx,sy,ow,oh,iw,ih,dpi=page.evaluate("() => [screenX,screenY,outerWidth,outerHeight,innerWidth,innerHeight,devicePixelRatio]")
        x=round((sx+(ow-iw)/2+122)*dpi)
        y=round((sy+oh-ih+122)*dpi)
        control=browser.new_browser_cdp_session()
        try:
            [pid]=[p["id"] for p in control.send("SystemInfo.getProcessInfo")["processInfo"] if p["type"]=="browser"]
        finally:
            control.detach()
        driver=Path("tests/Groundfly.Windows.Tests/bin/Release/net10.0-windows/Groundfly.Windows.Tests.exe").resolve()
        result=subprocess.run([driver,"--canvas-grid",str(pid),str(x),str(y),str(round(220*dpi))],env=child_environment(),
            timeout=35,creationflags=subprocess.CREATE_NO_WINDOW,capture_output=True)
        print(result.stdout.decode("utf-8","replace"),flush=True)
        print(result.stderr.decode("utf-8","replace"),flush=True)
        return result.returncode==0 and page.title()==""
    finally:
        browser.close()


if __name__ == "__main__":
    with patch.dict(os.environ, child_environment(), clear=True), sync_playwright() as pw:
        samples=[inspect(pw,forced) for forced in (True,False,False)]
        samples.append(grid(pw))
    if not all(samples):
        raise SystemExit("A canvas binding could not be verified")
