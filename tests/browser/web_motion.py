"""Read only temporary Edge desktop clients. No real user data, clicks, or model API."""
import os
from pathlib import Path
import subprocess
from unittest.mock import patch
from playwright.sync_api import sync_playwright
from gomoku import child_environment


def test(pw, mode):
    browser=pw.chromium.launch(channel="msedge", headless=False, args=["--start-maximized",
        "--disable-features=msEdgeTranslate,Translate"], env=child_environment())
    html="""<!doctype html><meta charset="utf-8">
    <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
    <title>Passive text fixture</title>
    <style>body {margin:70px;} canvas {display:block;background:#b7c8d0;margin-top:15px} #text {font:18px monospace;}</style>
    <span id="text">WX-100</span>
    <canvas width="400" height="320" id="drawing"></canvas>
    <script>
    let el=document.querySelector('#text'),n=100
    setInterval(()=>el.textContent="WX-"+(++n),1000)
    </script>"""
    try:
        context=browser.new_context(no_viewport=True,locale="zh-CN",service_workers="block")
        if mode=="live":
            url="https://wuziqi.xuecan.net/"
            context.route("**/*",lambda r:r.continue_() if r.request.url.startswith(
                (url,"https://cdn.tailwindcss.com/","https://cdnjs.cloudflare.com/ajax/libs/font-awesome/")) else r.abort())
        else:
            if mode=="negative": html=html.replace("span","button")
            if mode=="mixed":
                # Each update leaves a new patch. A 2-state blink could
                # return to the source image between successive samples.
                html=html.replace('()=>el.textContent="WX-"+(++n)','''()=>{
                    el.textContent="WX-"+(++n)
                    const ctx = document.querySelector('canvas').getContext('2d')
                    ctx.fillStyle='#000'
                    ctx.fillRect(140+(n-100)*10,144,10,20)
                }''')
            url="https://groundfly-motion.invalid/"
            context.route("**/*",lambda r:r.fulfill(status=200,content_type="text/html",body=html))
        page=context.new_page()
        response=page.goto(url,timeout=38000,wait_until="load")
        if not response or not response.ok or page.url!=url:
            raise RuntimeError("Page not available")
        page.bring_to_front()
        page.wait_for_timeout(950)
        if mode=="live":
            print("Public geometry",page.locator("#black-time").bounding_box(),page.locator("#board").bounding_box(),flush=True)
        control=browser.new_browser_cdp_session()
        try:
            [pid]=[p["id"] for p in control.send("SystemInfo.getProcessInfo")["processInfo"] if p["type"]=="browser"]
        finally:
            control.detach()
        driver=Path("tests/Groundfly.Windows.Tests/bin/Release/net10.0-windows/Groundfly.Windows.Tests.exe").resolve()
        result=subprocess.run([driver,"--web-motion",str(pid),mode],env=child_environment(),timeout=35,
            creationflags=subprocess.CREATE_NO_WINDOW,capture_output=True)
        print(result.stdout.decode("utf-8","replace"),flush=True)
        print(result.stderr.decode("utf-8","replace"),flush=True)
        print(f"Read-only probe {mode} result: {result.returncode}",flush=True)
        return result.returncode==0
    finally:
        browser.close()


if __name__=="__main__":
    with patch.dict(os.environ,child_environment(),clear=True),sync_playwright() as pw:
        checks=[test(pw,m) for m in ("passive","negative","mixed","live")]
    if not all(checks):
        raise SystemExit("Read-only passive text probe did not confirm its expected state")
