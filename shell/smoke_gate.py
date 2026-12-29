# -*- coding: utf-8 -*-
"""
Post-build smoke gate for courseweaver.exe:
Launches the compiled exe on a temporary 3-page HTML file and verifies via CDP that:
1. Main inline script completed without runtime exceptions (no boot aborts).
2. #screen iframe has non-empty content loaded from the model (NOT an empty body).
3. Clicking left page card #3 updates the center canvas to page 3's content.
4. #markupBar (annotation tool bar) is permanently visible and #mkToggleBarBtn does NOT exist.
"""
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.request

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import mini_ws as websocket  # stdlib-only WebSocket client (no pip install needed)


def main():
    exe = sys.argv[1]
    if not os.path.exists(exe):
        raise SystemExit("Smoke gate failed: exe not found: " + exe)

    tmp = tempfile.mkdtemp(prefix="cw_smoke_gate_")
    sample = os.path.join(tmp, "gate_sample.html")
    open(sample, "w", encoding="utf-8").write("""<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><title>门禁测试课件</title></head><body>
<section class="slide" style="width:960px;height:540px;background:#ffffff;padding:40px"><h1>第 1 页独特标题 Alpha</h1></section>
<section class="slide" style="width:960px;height:540px;background:#ffffff;padding:40px"><h1>第 2 页独特标题 Beta</h1></section>
<section class="slide" style="width:960px;height:540px;background:#ffffff;padding:40px"><h1>第 3 页独特标题 Gamma</h1></section>
</body></html>""")

    port = "19550"
    env = os.environ.copy()
    env["CW_ALLOW_MULTI_INSTANCE"] = "1"
    env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={port} --user-data-dir={os.path.join(tmp, 'wv2')}"
    proc = subprocess.Popen([exe, sample], env=env)
    try:
        ws_url = None
        for _ in range(60):
            time.sleep(0.4)
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=1) as r:
                    pages = [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
                if pages:
                    ws_url = pages[0]["webSocketDebuggerUrl"]
                    break
            except Exception:
                pass
        if not ws_url:
            raise SystemExit("SMOKE GATE FAIL: WebView2 debug page not reachable")

        ws = websocket.create_connection(ws_url, timeout=10, suppress_origin=True)
        seq = 0
        exc_list = []

        def rpc(method, params=None):
            nonlocal seq
            seq += 1
            mid = seq
            ws.send(json.dumps({"id": mid, "method": method, "params": params or {}}))
            deadline = time.time() + 10
            while time.time() < deadline:
                ws.settimeout(max(0.1, deadline - time.time()))
                try:
                    m = json.loads(ws.recv())
                except Exception:
                    break
                if m.get("method") == "Runtime.exceptionThrown":
                    exc_list.append(m["params"]["exceptionDetails"].get("exception", {}).get("description", ""))
                if m.get("id") == mid:
                    return m
            return {}

        rpc("Runtime.enable")
        time.sleep(2.5)
        # Drain any startup exceptions
        ws.settimeout(0.3)
        try:
            while True:
                m = json.loads(ws.recv())
                if m.get("method") == "Runtime.exceptionThrown":
                    exc_list.append(m["params"]["exceptionDetails"].get("exception", {}).get("description", ""))
        except Exception:
            pass

        # Open sample via bridge to guarantee clean load
        sample_txt = open(sample, encoding="utf-8").read()
        rpc("Runtime.evaluate", {"expression": f"window.__desktopOpenContent({json.dumps(sample_txt, ensure_ascii=False)}, 'gate_sample.html', false)"})
        time.sleep(1.5)

        def ev(expr):
            r = rpc("Runtime.evaluate", {"expression": expr, "returnByValue": True})
            return r.get("result", {}).get("result", {}).get("value")

        st1 = ev("""(() => {
            const scr = document.getElementById('screen');
            const d = scr.contentDocument;
            return {
                srcdocLen: (scr.srcdoc || '').length,
                bodyKids: d.body.childElementCount,
                hasPage1: d.body.innerText.includes('第 1 页独特标题 Alpha'),
                hasMarkupBar: !!document.getElementById('markupBar'),
                markupBarDisplay: document.getElementById('markupBar') ? getComputedStyle(document.getElementById('markupBar')).display : 'missing',
                hasToggleBtn: !!document.getElementById('mkToggleBarBtn'),
            };
        })()""")
        print("Smoke gate state after load:", st1, flush=True)
        if not st1 or not st1.get("hasPage1"):
            raise SystemExit(f"SMOKE GATE FAIL: Page 1 content not rendered in canvas! state={st1}")
        if exc_list:
            raise SystemExit(f"SMOKE GATE FAIL: Startup JS exceptions occurred: {exc_list[:2]}")

        # Click left page card #3
        ev("document.querySelectorAll('.pageCard')[2].click()")
        time.sleep(0.8)
        st2 = ev("""(() => {
            const d = document.getElementById('screen').contentDocument;
            return {pos: document.getElementById('position').textContent, hasPage3: d.body.innerText.includes('第 3 页独特标题 Gamma'), hasPage1Visible: d.body.innerText.includes('第 1 页独特标题 Alpha')};
        })()""")
        print("Smoke gate state after clicking page card 3:", st2, flush=True)
        if not st2 or not st2.get("hasPage3") or not st2.get("pos", "").strip().startswith("3 /"):
            raise SystemExit(f"SMOKE GATE FAIL: Clicking card #3 did NOT switch center preview to page 3! state={st2}")

        if not st1.get("hasMarkupBar") or st1.get("markupBarDisplay") == "none" or st1.get("hasToggleBtn"):
            raise SystemExit(f"SMOKE GATE FAIL: Annotation bar not permanent or toggle button still present: {st1}")

        ws.close()
        print("SMOKE GATE PASSED: canvas renders page 1, clicking card 3 switches preview to page 3, markup bar is permanent.", flush=True)
    finally:
        subprocess.run(["taskkill", "/F", "/PID", str(proc.pid)], capture_output=True)
        subprocess.run(
            ["powershell", "-NoProfile", "-Command",
             f"Get-CimInstance Win32_Process -Filter \"Name = 'msedgewebview2.exe'\" | Where-Object {{ $_.CommandLine -like '*cw_smoke_gate_*' }} | ForEach-Object {{ Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }}"],
            capture_output=True,
        )
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()
