"""Offline CDP reference for Chromium's accessibility tree, independent of Windows UIA.

Run `python tests/browser/accessibility.py` with Playwright and Chromium installed.
Only a temporary Playwright browser and the inline test page are used.
"""
import os
import shutil
import sys
from tempfile import TemporaryDirectory
from unittest.mock import patch

from playwright.sync_api import sync_playwright


FIXTURE = """<!doctype html>
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'nonce-Z3JvdW5kZmx5'">
<title>Groundfly accessibility fixture</title>
<main id="controls">
  <label for="title">Draft title</label><input id="title" autocomplete="off">
  <label><input type="checkbox" id="agenda">Show agenda</label>
  <button id="save" disabled>Save draft</button>
  <button hidden>Hidden action</button>
</main>
<!-- The password editor is deliberately outside both queried subtrees. -->
<input type="password" autocomplete="off">
<!-- An id keeps the canvas in Chromium's AX tree without naming it. -->
<canvas id="drawing" hidden width="140" height="40"></canvas>
<script nonce="Z3JvdW5kZmx5">
  const agenda = document.querySelector('#agenda');
  agenda.onchange = () => document.querySelector('#save').disabled = !agenda.checked;
  const canvas = document.querySelector('canvas');
  const paint = canvas.getContext('2d');
  paint.fillStyle = '#184fc8';
  paint.fillRect(0, 0, canvas.width, canvas.height);
  paint.fillStyle = 'white';
  paint.font = '16px sans-serif';
  paint.fillText('Save draft', 24, 26);
  canvas.hidden = false;
</script>"""


def require(condition, check):
    if not condition:
        raise SystemExit("FAIL / CDP AX: " + check)


def check_page(context):
    requests = []
    context.route("**/*", lambda route: route.abort())
    context.on("request", lambda _: requests.append(True))
    page = context.new_page()
    page.set_default_timeout(3000)
    page.set_content(FIXTURE)
    cdp = context.new_cdp_session(page)
    flags = cdp.send("Browser.getBrowserCommandLine")["arguments"]
    require("--remote-debugging-pipe" in flags and
            not any(flag.startswith("--remote-debugging-port") for flag in flags), "pipe isolation")
    cdp.send("Accessibility.enable")
    document = cdp.send("DOM.getDocument", {"depth": 0})["root"]["nodeId"]

    def scope(selector):
        return cdp.send("DOM.querySelector", {"nodeId": document, "selector": selector})["nodeId"]

    form = scope("#controls")

    def state(role, label):
        # Ask only for controls of this role inside the local form. Never
        # inspect editable values, static text nodes or the password editor.
        nodes = cdp.send("Accessibility.queryAXTree", {"nodeId": form, "role": role})["nodes"]
        visible = [node for node in nodes if not node["ignored"]]
        require(len(visible) == 1, "visible " + role + " count")
        node = visible[0]
        require(node["role"]["value"] == role and node["name"]["value"] == label, role + " label")
        return {p["name"]: p["value"]["value"] for p in node["properties"]
                if p["name"] in ("focused", "disabled", "checked")}

    def check_controls(checked):
        title = state("textbox", "Draft title")
        box = state("checkbox", "Show agenda")
        save = state("button", "Save draft")
        require((title.get("focused", False), box.get("focused", False)) == (not checked, checked),
                "focus transfer")
        require(box.get("checked") == ("true" if checked else "false"), "checkbox state")
        require(save.get("disabled", False) == (not checked), "button availability")

    require(page.locator("label[for=title]").is_visible(), "visible textbox label")
    page.locator("#title").focus()
    check_controls(False)
    page.locator("#agenda").click()
    check_controls(True)
    page.locator("#agenda").click()
    page.locator("#title").focus()
    check_controls(False)

    # Same visible caption as the HTML button, but only pixels on a canvas.
    require(page.locator("canvas").is_visible(), "canvas rendered")
    nodes = cdp.send("Accessibility.queryAXTree", {"nodeId": scope("canvas")})["nodes"]
    require(len(nodes) == 1 and nodes[0]["role"]["value"] == "Canvas" and
            not nodes[0]["name"]["value"] and not nodes[0].get("childIds"), "unlabelled canvas")
    cdp.detach()
    require(page.url == "about:blank" and len(context.pages) == 1 and not requests, "offline page")


def main():
    require(len(sys.argv) == 1, "no URLs or browser endpoints accepted")
    # Give the driver and browser no model credentials or existing profile.
    allowed = {"PATH", "HOME", "LANG", "LC_ALL", "SYSTEMROOT", "WINDIR", "COMSPEC", "PATHEXT",
               "PROGRAMFILES", "PROGRAMFILES(X86)", "USERPROFILE", "LOCALAPPDATA", "PLAYWRIGHT_BROWSERS_PATH"}
    env = {k: v for k, v in os.environ.items() if k.upper() in allowed}
    with TemporaryDirectory(prefix="groundfly-ax-") as temp:
        env.update(TMP=temp, TEMP=temp, TMPDIR=temp)
        with patch.dict(os.environ, env, clear=True), sync_playwright() as pw:
            browser = pw.chromium.launch(
                executable_path=shutil.which("chromium") if sys.platform == "linux" else None,
                headless=True, args=["--enable-automation", "--disable-background-networking",
                                     "--host-resolver-rules=MAP * ~NOTFOUND"],
                env=dict(env, HOME=temp, USERPROFILE=temp, LOCALAPPDATA=temp))
            try:
                with browser.new_context(offline=True, service_workers="block", permissions=[],
                                         accept_downloads=False) as context:
                    check_page(context)
            finally:
                browser.close()
    print("PASS / CDP AX: label, focus, disabled and checked transitions, hidden action excluded, "
          "unlabelled canvas has no child controls, private pipe, zero page requests")


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        # Browser exceptions can contain command lines and page snapshots.
        sys.exit("FAIL / CDP AX: " + type(error).__name__)
