# -*- coding: utf-8 -*-
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.request

import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
EXE = test_env.get_exe_path()
PORT = 19680


def main():
    tmp = tempfile.mkdtemp(prefix="ctx_wheel_test_")
    sample = os.path.join(tmp, "s.html")
    open(sample, "w", encoding="utf-8").write("""<!doctype html><html><head><meta charset="utf-8"><style>
.slide{width:960px;height:540px;padding:40px;background:#fff;position:relative}
h2{font-size:32px}
</style></head><body><section class="slide"><h2 id="h1">标题字体大小固定测试</h2></section></body></html>""")

    env = os.environ.copy()
    env["CW_ALLOW_MULTI_INSTANCE"] = "1"
    env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={PORT} --user-data-dir={os.path.join(tmp,'wv2data')}"
    p = subprocess.Popen([EXE, sample], env=env)
    results = []

    def check(name, cond, extra=""):
        results.append((name, bool(cond)))
        print(f"[{'PASS' if cond else 'FAIL'}] {name}" + (f" -> {extra}" if extra else ""), flush=True)

    try:
        ws_url = None
        for _ in range(50):
            time.sleep(0.3)
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{PORT}/json", timeout=1) as r:
                    pages = [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
                if pages:
                    ws_url = pages[0]["webSocketDebuggerUrl"]
                    break
            except Exception:
                pass
        ws = websocket.create_connection(ws_url, timeout=10, suppress_origin=True)
        seq = [0]

        def rpc(method, params=None):
            seq[0] += 1
            mid = seq[0]
            ws.send(json.dumps({"id": mid, "method": method, "params": params or {}}))
            while True:
                m = json.loads(ws.recv())
                if m.get("id") == mid:
                    return m

        def ev(expr):
            r = rpc("Runtime.evaluate", {"expression": expr, "returnByValue": True})
            return r.get("result", {}).get("result", {}).get("value")

        rpc("Page.enable"); rpc("Page.bringToFront")
        time.sleep(2.5)
        # Switch to cursor mode for clean page selection & deselection
        ev("window.__psToolsApi.setMode('cursor')")
        time.sleep(0.3)

        def pt(rx, ry):
            return ev(f"""(() => {{
                const scr = document.getElementById('screen');
                const sr = scr.getBoundingClientRect();
                const scale = new DOMMatrixReadOnly(getComputedStyle(scr).transform).a || 1;
                const r = scr.contentDocument.querySelector('.slide').getBoundingClientRect();
                return {{x: sr.left + (r.left + r.width*{rx})*scale, y: sr.top + (r.top + r.height*{ry})*scale}};
            }})()""")

        # ---- Case A: Click blank HTML area (bottom-right empty region) then Ctrl+wheel UP -> whole page scales UP, h2 inline font unchanged ----
        blank_pt = pt(0.85, 0.88)
        rpc("Input.dispatchMouseEvent", {"type": "mousePressed", "x": blank_pt["x"], "y": blank_pt["y"], "button": "left", "clickCount": 1})
        rpc("Input.dispatchMouseEvent", {"type": "mouseReleased", "x": blank_pt["x"], "y": blank_pt["y"], "button": "left", "clickCount": 1})
        time.sleep(0.4)

        tf_before_blank = ev("document.getElementById('screen').style.transform")
        # Send wheel with retry check (background offscreen WebView2 occasionally drops the first synthetic wheel event)
        tf_after_blank = ev("document.getElementById('screen').style.transform")
        for attempt in range(4):
            rpc("Input.dispatchMouseEvent", {"type": "mouseWheel", "x": blank_pt["x"], "y": blank_pt["y"], "deltaX": 0, "deltaY": -120, "modifiers": 2})
            rpc("Input.dispatchMouseEvent", {"type": "mouseWheel", "x": blank_pt["x"], "y": blank_pt["y"], "deltaX": 0, "deltaY": -120, "modifiers": 2})
            time.sleep(0.35)
            tf_after_blank = ev("document.getElementById('screen').style.transform")
            if tf_after_blank != tf_before_blank:
                break
        h2_style_after_blank = ev("window.__undoApi.getModelHtml().includes('font-size') && (() => { const el = new DOMParser().parseFromString(window.__undoApi.getModelHtml(),'text/html').getElementById('h1'); return el.getAttribute('style') || ''; })()")
        print(f"Blank area Ctrl+wheel -> canvas transform: {tf_before_blank} -> {tf_after_blank}, h2 inline style: {h2_style_after_blank}", flush=True)
        check("点在 HTML 页面空白处按 Ctrl+滚轮 → 放大/缩小【整个 HTML 页面画布】", tf_before_blank != tf_after_blank, f"{tf_before_blank} -> {tf_after_blank}")
        check("空白处 Ctrl+滚轮不会修改任何文字的字号属性", h2_style_after_blank == "" or "font-size" not in str(h2_style_after_blank), str(h2_style_after_blank))

        # Reset zoom to 100% by clicking #fit
        ev("document.getElementById('fit').click()")
        time.sleep(0.3)

        # ---- Case B: Click on the heading h2 text -> selected element -> Ctrl+wheel UP changes h2 font size, canvas scale stays unchanged ----
        h2_pt = ev("""(() => {
            const scr = document.getElementById('screen');
            const sr = scr.getBoundingClientRect();
            const scale = new DOMMatrixReadOnly(getComputedStyle(scr).transform).a || 1;
            const r = scr.contentDocument.getElementById('h1').getBoundingClientRect();
            return {x: sr.left + (r.left + 30)*scale, y: sr.top + (r.top + r.height/2)*scale};
        })()""")
        rpc("Input.dispatchMouseEvent", {"type": "mousePressed", "x": h2_pt["x"], "y": h2_pt["y"], "button": "left", "clickCount": 1})
        rpc("Input.dispatchMouseEvent", {"type": "mouseReleased", "x": h2_pt["x"], "y": h2_pt["y"], "button": "left", "clickCount": 1})
        time.sleep(0.4)

        tf_before_sel = ev("document.getElementById('screen').style.transform")
        for _ in range(3):
            rpc("Input.dispatchMouseEvent", {"type": "mouseWheel", "x": h2_pt["x"], "y": h2_pt["y"], "deltaX": 0, "deltaY": -120, "modifiers": 2})
            time.sleep(0.12)
        time.sleep(0.4)
        h2_style_after_sel = ev("new DOMParser().parseFromString(window.__undoApi.getModelHtml(),'text/html').getElementById('h1').getAttribute('style')||''")
        tf_after_sel = ev("document.getElementById('screen').style.transform")
        print(f"Selected h2 Ctrl+wheel -> h2 style: {h2_style_after_sel}, canvas transform: {tf_before_sel} vs {tf_after_sel}", flush=True)
        check("点中文字对象后按 Ctrl+滚轮 → 只缩放该文字的【字号与文本框大小】（字号内联样式已写入）", "font-size" in h2_style_after_sel, h2_style_after_sel)
        check("文字缩放时【整页 HTML 缩放比例保持不变】", tf_before_sel == tf_after_sel)

        ws.close()
    finally:
        subprocess.run(["taskkill", "/F", "/PID", str(p.pid)], capture_output=True)
        subprocess.run(["powershell", "-NoProfile", "-Command", "Get-CimInstance Win32_Process -Filter \"Name = 'msedgewebview2.exe'\" | Where-Object { $_.CommandLine -like '*ctx_wheel_test_*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"], capture_output=True)
        shutil.rmtree(tmp, ignore_errors=True)

    failed = [r for r in results if not r[1]]
    print(f"\nCONTEXT WHEEL E2E: {len(results)-len(failed)}/{len(results)} passed", flush=True)
    if failed:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
