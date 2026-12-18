"""Only an inline Edge canvas, in clean hosted windows. No remote page, key or provider."""
import os
from pathlib import Path
import subprocess
from unittest.mock import patch
from playwright.sync_api import sync_playwright
from gomoku import child_environment


def test(pw, mode):
    browser=pw.chromium.launch(channel="msedge", headless=False, args=["--start-maximized",
        "--force-renderer-accessibility","--disable-features=msEdgeTranslate,Translate"], env=child_environment())
    html="""<!doctype html><meta charset="utf-8">
    <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
    <title>Local drawing fixture</title>
    <style>body {margin:96px;} canvas {display:block;background:#b7c8d0;cursor:crosshair}</style>
    <canvas width="400" height="320" id="drawing"></canvas>
    <script>
    let el=document.querySelector('canvas'),ctx=el.getContext('2d')
    window.fixture={clicks:0,hover:0}
    ctx.fillStyle='#b7c8d0'; ctx.fillRect(0,0,400,320)
    el.addEventListener('mousemove',e => {
        if(fixture.clicks)return
        fixture.hover++
        ctx.strokeStyle='#273348';ctx.lineWidth=1.4;ctx.beginPath()
        ctx.arc(e.offsetX,e.offsetY,13,0,Math.PI*2);ctx.stroke()
        ctx.fillStyle='rgba(255,255,255,.23)';ctx.fill()
    })
    el.addEventListener('click',e => {
        fixture.clicks++
        if(location.pathname=='/edit') {
            ctx.fillStyle='#112950';ctx.fillRect(e.offsetX-10,e.offsetY-7,20,14)
        }
    })
    </script>"""
    try:
        context=browser.new_context(no_viewport=True,service_workers="block")
        context.route("**/*",lambda r:r.fulfill(status=200,content_type="text/html",body=html))
        page=context.new_page()
        page.goto("https://groundfly-visual.invalid/"+mode)
        page.bring_to_front()
        page.wait_for_timeout(650)
        assert page.locator("canvas").count()==1
        control=browser.new_browser_cdp_session()
        try:
            [pid]=[p["id"] for p in control.send("SystemInfo.getProcessInfo")["processInfo"] if p["type"]=="browser"]
        finally:
            control.detach()
        env=child_environment()
        env["GROUNDFLY_OFFLINE_CANVAS"]="1"
        driver=Path("tests/Groundfly.Windows.Tests/bin/Release/net10.0-windows/Groundfly.Windows.Tests.exe").resolve()
        result=subprocess.run([driver,"--canvas-native",str(pid),mode],env=env,timeout=32,
            creationflags=subprocess.CREATE_NO_WINDOW,capture_output=True)
        print(result.stdout.decode("utf-8","replace"),flush=True)
        print(result.stderr.decode("utf-8","replace"),flush=True)
        state=page.evaluate("() => window.fixture")
        print(f"Independent fixture {mode} state: {state}, result: {result.returncode}",flush=True)
        return result.returncode==0 and state["clicks"]==1 and (mode=="edit" or state["hover"]>0)
    finally:
        browser.close()


if __name__=="__main__":
    with patch.dict(os.environ,child_environment(),clear=True),sync_playwright() as pw:
        checks=[test(pw,m) for m in ("hover","edit")]
    if not all(checks):
        raise SystemExit("Native drawing probe did not confirm its expected state")
