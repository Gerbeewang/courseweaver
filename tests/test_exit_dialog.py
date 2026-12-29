# -*- coding: utf-8 -*-
import base64, ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u32 = ctypes.windll.user32
ptr_test = os.path.join(os.path.dirname(EXE), "cw_data_dir.txt")
ptr_bak = open(ptr_test, "rb").read() if os.path.exists(ptr_test) else None
open(ptr_test, "w", encoding="utf-8").write("NONE")
out_dir = os.path.join(tempfile.gettempdir(), "cw_exit_final_" + str(int(time.time())))
os.makedirs(out_dir, exist_ok=True)
passed, failed = [], []
def _find_hwnd_by_pid(pid):
    found = []
    WNDENUM = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
    def cb(h, l):
        pidv = ctypes.c_ulong(); u32.GetWindowThreadProcessId(ctypes.c_void_p(h), ctypes.byref(pidv))
        if pidv.value == pid and u32.IsWindowVisible(ctypes.c_void_p(h)):
            buf = ctypes.create_unicode_buffer(64); u32.GetClassNameW(ctypes.c_void_p(h), buf, 64)
            if buf.value.startswith("WindowsForms10"): found.append(h)
        return True
    u32.EnumWindows(WNDENUM(cb), 0)
    return found[0] if found else 0


def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:300]), flush=True)

def launch(port):
    prof = tempfile.mkdtemp(prefix="cw_exit_f_")
    env = os.environ.copy()
    env["CW_ALLOW_MULTI_INSTANCE"] = "1"
    env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={port} --user-data-dir={prof} --disable-background-timer-throttling"
    proc = subprocess.Popen([EXE], env=env)
    ws_url = None
    for _ in range(70):
        time.sleep(0.3)
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=1) as r:
                pages = [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
            if pages: ws_url = pages[0]["webSocketDebuggerUrl"]; break
        except Exception: pass
    ws = websocket.create_connection(ws_url, timeout=20, suppress_origin=True)
    state = {"seq": 0}
    exc = []
    def rpc(m, pa=None):
        state["seq"] += 1; mid = state["seq"]
        ws.send(json.dumps({"id": mid, "method": m, "params": pa or {}}))
        deadline = time.time() + 15
        while time.time() < deadline:
            ws.settimeout(max(0.1, deadline - time.time()))
            try: m2 = json.loads(ws.recv())
            except Exception: continue
            if m2.get("method") == "Runtime.exceptionThrown":
                exc.append(str(m2.get("params"))[:250])
            if m2.get("id") == mid: return m2
        return {}
    def ev(e):
        r = rpc("Runtime.evaluate", {"expression": e, "returnByValue": True}).get("result", {})
        if "exceptionDetails" in r: return {"EXC": str(r["exceptionDetails"])[:200]}
        return r.get("result", {}).get("value")
    def shot(name):
        s = rpc("Page.captureScreenshot", {"format": "png"})
        if "result" in s:
            open(os.path.join(out_dir, name + ".png"), "wb").write(base64.b64decode(s["result"]["data"]))
    def key(k, code, vk):
        rpc("Input.dispatchKeyEvent", {"type": "keyDown", "key": k, "code": code, "windowsVirtualKeyCode": vk})
        rpc("Input.dispatchKeyEvent", {"type": "keyUp", "key": k, "code": code, "windowsVirtualKeyCode": vk})
    rpc("Runtime.enable"); rpc("Page.enable")
    rpc("Emulation.setDeviceMetricsOverride", {"width": 1200, "height": 800, "deviceScaleFactor": 1, "mobile": False})
    hwnd = 0
    for _ in range(40):
        hwnd = _find_hwnd_by_pid(proc.pid) if hwnd == 0 else hwnd
        if hwnd: break
        time.sleep(0.2)
    u32.SetWindowPos(ctypes.c_void_p(hwnd), 0, -2400, 40, 1500, 950, 0x0040)
    time.sleep(0.5)
    return proc, prof, ws, hwnd, rpc, ev, shot, key, exc

def kill(proc, prof):
    subprocess.run(["taskkill", "/PID", str(proc.pid), "/T", "/F"], capture_output=True)
    time.sleep(0.3)
    shutil.rmtree(prof, ignore_errors=True)

def native_exit_msgboxes(pid):
    wins = []
    WNDENUM = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
    def cb(h, l):
        if u32.IsWindowVisible(ctypes.c_void_p(h)):
            pidv = ctypes.c_ulong()
            u32.GetWindowThreadProcessId(ctypes.c_void_p(h), ctypes.byref(pidv))
            if pidv.value == pid:
                buf = ctypes.create_unicode_buffer(128); u32.GetWindowTextW(ctypes.c_void_p(h), buf, 128)
                cls = ctypes.create_unicode_buffer(64); u32.GetClassNameW(ctypes.c_void_p(h), cls, 64)
                if cls.value == "#32770": wins.append(buf.value)
        return True
    u32.EnumWindows(WNDENUM(cb), 0)
    return wins

HTML = '<!doctype html><html><body><section class="slide" style="width:1280px;height:720px;padding:60px"><h1>测试标题</h1></section><section class="slide" style="width:1280px;height:720px">第二页</section></body></html>'

# Instance 1
p1, prof1, ws1, hwnd1, rpc1, ev1, shot1, key1, exc1 = launch("19941")
try:
    time.sleep(3)
    ev1(f"window.__desktopOpenContent({json.dumps(HTML)}, 'report_fixture.html', false)")
    time.sleep(2.5)
    # Clean close -> direct exit
    u32.PostMessageW(ctypes.c_void_p(hwnd1), 0x10, 0, 0)
    time.sleep(2.0)
    check("1. 未修改的文件点 X：直接退出，零弹窗", p1.poll() is not None)
    ws1.close()
finally:
    kill(p1, prof1)

p1, prof1, ws1, hwnd1, rpc1, ev1, shot1, key1, exc1 = launch("19942")
try:
    time.sleep(3)
    ev1(f"window.__desktopOpenContent({json.dumps(HTML)}, 'report_fixture.html', false)")
    time.sleep(2.5)
    ev1("window.__markupApi.addMarkAtRel('pin',{x:0.2,y:0.2,w:0,h:0},'m');")
    time.sleep(0.8)

    u32.PostMessageW(ctypes.c_void_p(hwnd1), 0x10, 0, 0)
    time.sleep(1.2)
    st = ev1("({open:!!document.getElementById('cwExitOverlay')&&document.getElementById('cwExitOverlay').open, focus:document.activeElement?document.activeElement.id:'', title:(document.getElementById('cwExitTitle')||{}).textContent})")
    check("2. 未保存修改点 X：弹出统一风格弹窗，默认聚焦「保存并退出」，无任何系统 #32770 弹窗", st and st.get("open") and st.get("focus") == "cwExitSaveBtn" and not native_exit_msgboxes(p1.pid), {"st": st, "sys": native_exit_msgboxes(p1.pid)})
    shot1("exit_dialog_ui_v157")

    key1("Escape", "Escape", 27)
    time.sleep(0.7)
    check("3. 按 Esc：取消退出，弹窗关闭且软件仍在运行", ev1("!document.getElementById('cwExitOverlay')") is True and p1.poll() is None)

    # Double X rapid -> still 1 dialog
    u32.PostMessageW(ctypes.c_void_p(hwnd1), 0x10, 0, 0)
    time.sleep(0.05)
    u32.PostMessageW(ctypes.c_void_p(hwnd1), 0x10, 0, 0)
    time.sleep(1.0)
    check("4. 快速连点两次 X：只保留 1 个弹窗", ev1("document.querySelectorAll('#cwExitOverlay').length") == 1, ev1("document.querySelectorAll('#cwExitOverlay').length"))

    # Click X button inside dialog -> cancels
    ev1("document.getElementById('cwExitX').click()")
    time.sleep(0.5)
    check("5. 点击弹窗右上角 ×：取消退出", ev1("!document.getElementById('cwExitOverlay')") is True and p1.poll() is None)

    # Discard exit
    u32.PostMessageW(ctypes.c_void_p(hwnd1), 0x10, 0, 0)
    time.sleep(0.8)
    ev1("document.getElementById('cwExitDiscardBtn').click()")
    time.sleep(2.0)
    check("6. 点击「不保存退出」：立即彻底关闭，不二次弹窗", p1.poll() is not None)
    check("全程无未捕获 JS 运行时异常", not exc1, exc1[:3])
    ws1.close()
finally:
    kill(p1, prof1)

# Instance 2: Save & exit cancel + success
p2, prof2, ws2, hwnd2, rpc2, ev2, shot2, key2, exc2 = launch("19943")
try:
    time.sleep(3)
    ev2(f"window.__desktopOpenContent({json.dumps(HTML)}, 'saveme.html', false)")
    time.sleep(2.5)
    ev2("window.__markupApi.addMarkAtRel('pin',{x:0.2,y:0.2,w:0,h:0},'m2');")
    time.sleep(0.6)
    ev2("""(()=>{
      const orig=window.chrome.webview.postMessage.bind(window.chrome.webview);
      window.__testSaveMode='cancel';
      window.chrome.webview.postMessage=function(m){
        if(m&&m.type==='saveReq'){
          setTimeout(()=>window.chrome.webview.dispatchEvent(new MessageEvent('message',{data:JSON.stringify({__cwReply:m.reqId,payload:window.__testSaveMode==='cancel'?{ok:false,cancelled:true}:{ok:true,path:'D:/mock/s.html',name:'s.html'}})})),60);
          return;
        }
        return orig(m);
      };
      return true;
    })()""")
    u32.PostMessageW(ctypes.c_void_p(hwnd2), 0x10, 0, 0)
    time.sleep(1.0)
    ev2("document.getElementById('cwExitSaveBtn').click()")
    time.sleep(1.2)
    st2 = ev2("({open:!!document.getElementById('cwExitOverlay')&&document.getElementById('cwExitOverlay').open, warn:document.getElementById('cwExWarn').textContent, warnDisp:document.getElementById('cwExWarn').style.display, enabled:!document.getElementById('cwExitSaveBtn').disabled})")
    check("7. 「保存并退出」取消保存：留在原界面、弹窗不关闭、行内提示清晰", p2.poll() is None and st2 and st2.get("open") and st2.get("warnDisp") == "block" and st2.get("enabled"), st2)
    shot2("exit_dialog_cancel_save_hint")

    ev2("window.__testSaveMode='ok'")
    ev2("document.getElementById('cwExitSaveBtn').click()")
    time.sleep(2.0)
    check("8. 「保存并退出」保存成功：自动彻底退出", p2.poll() is not None, p2.poll())
    ws2.close()
finally:
    kill(p2, prof2)

try:
    if os.path.exists(ptr_test): os.remove(ptr_test)
    if ptr_bak is not None: open(ptr_test, "wb").write(ptr_bak)
except Exception: pass
print("SHOT_DIR=" + out_dir)
print(f"\nEXIT FINAL SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
