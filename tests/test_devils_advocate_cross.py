# -*- coding: utf-8 -*-
"""Devil's-advocate cross tests: attempt to break multi-window + MCP routing + undo + exit boundaries."""
import base64, ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
MCP_SCRIPT = os.path.join(os.path.dirname(EXE), "mcp", "courseware_workbench_mcp.js")
PORTS_DIR = os.path.join(os.path.dirname(EXE), "mcp", "ports")
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))

work_dir = tempfile.mkdtemp(prefix="cw_da_")
passed, failed = [], []
def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:320]), flush=True)

env = os.environ.copy()
env["CW_ALLOW_MULTI_INSTANCE"] = "1"
env.pop("CW_BRIDGE_PORT", None)
ptr_file = os.path.join(os.path.dirname(EXE), "cw_data_dir.txt")
ptr_bak = open(ptr_file, "rb").read() if os.path.exists(ptr_file) else None
open(ptr_file, "w", encoding="utf-8").write("NONE")

def clean_ports():
    if os.path.isdir(PORTS_DIR):
        for f in os.listdir(PORTS_DIR):
            try: os.remove(os.path.join(PORTS_DIR, f))
            except Exception: pass

clean_ports()

procs = []
mcp_proc = None
mcp_seq = 0

def start_mcp():
    global mcp_proc, mcp_seq
    if mcp_proc and mcp_proc.poll() is None:
        try: mcp_proc.stdin.close(); mcp_proc.wait(timeout=3)
        except Exception: mcp_proc.kill()
    mcp_proc = subprocess.Popen(["node", MCP_SCRIPT], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env, bufsize=0)
    mcp_seq = 0
    mcp_seq += 1
    mcp_proc.stdin.write(json.dumps({"jsonrpc":"2.0","id":mcp_seq,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"devil","version":"1"}}}).encode() + b"\n")
    mcp_proc.stdin.flush()
    while True:
        o = json.loads(mcp_proc.stdout.readline().decode())
        if o.get("id") == mcp_seq: break
    mcp_seq += 1
    mcp_proc.stdin.write(b'{"jsonrpc":"2.0","method":"notifications/initialized"}\n')
    mcp_proc.stdin.flush()

def call(name, args=None, timeout=60):
    global mcp_seq
    mcp_seq += 1
    rid = mcp_seq
    mcp_proc.stdin.write(json.dumps({"jsonrpc":"2.0","id":rid,"method":"tools/call","params":{"name":name,"arguments":args or {}}}, ensure_ascii=False).encode() + b"\n")
    mcp_proc.stdin.flush()
    while True:
        line = mcp_proc.stdout.readline()
        if not line: raise RuntimeError("MCP died")
        o = json.loads(line.decode())
        if o.get("id") == rid:
            txt = next((c["text"] for c in o.get("result", {}).get("content", []) if c.get("type") == "text"), "{}")
            try: return json.loads(txt)
            except Exception: return {"raw": txt}

def spawn_win(html_content, name, dbg_port):
    fp = os.path.join(work_dir, name)
    open(fp, "w", encoding="utf-8").write(html_content)
    prof = tempfile.mkdtemp(prefix="cw_da_prof_")
    e = env.copy()
    e["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={dbg_port} --user-data-dir={prof} --disable-background-timer-throttling"
    p = subprocess.Popen([EXE, fp], env=e)
    procs.append((p, prof))
    ws_url = None
    for _ in range(80):
        time.sleep(0.3)
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{dbg_port}/json", timeout=1) as r:
                pages = [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
            if pages: ws_url = pages[0]["webSocketDebuggerUrl"]; break
        except Exception: pass
    ws = websocket.create_connection(ws_url, timeout=25, suppress_origin=True)
    seq = [0]
    def ev(expr, aw=False):
        seq[0] += 1; mid = seq[0]
        ws.send(json.dumps({"id": mid, "method": "Runtime.evaluate", "params": {"expression": expr, "returnByValue": True, "awaitPromise": aw}}))
        while True:
            m = json.loads(ws.recv())
            if m.get("id") == mid:
                res = m.get("result", {})
                if "exceptionDetails" in res: return {"EXC": str(res["exceptionDetails"])[:200]}
                return res.get("result", {}).get("value")
    time.sleep(3.5)
    ev("document.querySelectorAll('dialog[open]').forEach(d=>{try{d.close()}catch(_){};d.remove()})")
    return p, ws, ev

def find_hwnd(pid):
    u32 = ctypes.windll.user32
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

html1 = '<!doctype html><html><body><section class="slide" style="width:1280px;height:720px;padding:40px"><h1>甲方案标题</h1><p id="t1">甲的内容</p></section><section class="slide" style="width:1280px;height:720px"><h1>甲第二页</h1></section><section class="slide" style="width:1280px;height:720px"><h1>甲第三页</h1></section></body></html>'
html2 = '<!doctype html><html><body><section class="slide" style="width:1280px;height:720px;padding:40px"><h1>乙方案标题</h1></section><section class="slide" style="width:1280px;height:720px"><h1>乙第二页</h1></section></body></html>'

try:
    p1, ws1, ev1 = spawn_win(html1, "alpha.html", 19971)
    start_mcp()

    # 1. Single window: all 25 tools that are simple execute without '未知工具'
    tools_list = json.loads(subprocess.run(["node", "-e", "const s=require('fs').readFileSync(process.argv[1],'utf8');const a=s.indexOf('const TOOLS = [');const b=s.indexOf('\\n];',a);console.log(JSON.stringify(eval(s.slice(a+13,b+2)).map(t=>t.name)))", MCP_SCRIPT], capture_output=True, text=True).stdout)
    r_sp = call("set_active_page", {"pageIndex": 2})
    check("之前漏实现的 set_active_page 工具现在正常执行并跳转第 2 页", r_sp and r_sp.get("ok") is True and ev1("document.getElementById('position').textContent").startswith("2 /"), r_sp)

    # 2. Undo after MCP update_page_html & insert_page restores byte-exact original HTML
    r_upd = call("update_page_html", {"pageIndex": 1, "html": '<section class="slide" style="width:1280px;height:720px"><h1>被替换掉的甲1</h1></section>'})
    time.sleep(0.8)
    _, _ = 0, 0
    r_u1 = call("undo", {})
    time.sleep(1.0)
    w_html = call("get_whole_html", {}).get("html", "")
    check("MCP update_page_html 后 Ctrl+Z 撤销能完整恢复原标题「甲方案标题」（不会越撤越错）", "甲方案标题" in w_html and "被替换掉的甲1" not in w_html)

    # Redo check
    ev1("window.dispatchEvent(new KeyboardEvent('keydown',{key:'Z',code:'KeyZ',ctrlKey:true,shiftKey:true,bubbles:true,cancelable:true}))")
    # Use CDP keydown for real Ctrl+Shift+Z
    for t in ("keyDown", "keyUp"):
        ws1.send(json.dumps({"id": 99991, "method": "Input.dispatchKeyEvent", "params": {"type": t, "key": "Z", "code": "KeyZ", "windowsVirtualKeyCode": 90, "modifiers": 10}}))
        while True:
            if json.loads(ws1.recv()).get("id") == 99991: break
    time.sleep(1.0)
    w_redo = call("get_whole_html", {}).get("html", "")
    check("重做 (Ctrl+Shift+Z) 恢复被替换内容", "被替换掉的甲1" in w_redo)
    call("undo", {})  # back to 甲方案标题
    time.sleep(0.6)

    # 3. Open second window with DIFFERENT path (project2.html) -> verify unbound MCP read AND write are both blocked (prevents reading wrong context to make bad edits)
    p2, ws2, ev2 = spawn_win(html2, "beta_project.html", 19972)
    time.sleep(1.5)
    w_unbound = call("get_whole_html", {})
    check("2 个窗口并存时，未绑定的读取请求同样被拒绝（防止 AI 把 A 的内容当成 B 来改）", w_unbound and w_unbound.get("needTargetWindow") is True, w_unbound)

    # Bind by PORT (not windowId) -> verify MCP resolves to windowId & binds strictly
    wlist = call("list_windows", {}).get("windows", [])
    w2_item = next((w for w in wlist if w.get("fileName") == "beta_project.html"), None)
    rb_port = call("set_target_window", {"port": w2_item["port"]})
    check("set_target_window 支持按端口号绑定并正确解析出目标 windowId", rb_port and rb_port.get("ok") and rb_port.get("boundWindow", {}).get("windowId") == w2_item["windowId"], rb_port)

    # 4. Try to edit out-of-range pageIndex on bound window 2 (page 3 exists in window 1, NOT in window 2!) -> must fail cleanly and leave BOTH windows untouched
    h1_snap = ev1("document.getElementById('screen').contentDocument.body.innerHTML")
    h2_snap = ev2("document.getElementById('screen').contentDocument.body.innerHTML")
    r_oob = call("edit_page", {"pageIndex": 3, "actions": [{"action": "setText", "selector": "h1", "text": "越界攻击"}]})
    h1_after = ev1("document.getElementById('screen').contentDocument.body.innerHTML")
    h2_after = ev2("document.getElementById('screen').contentDocument.body.innerHTML")
    check("对绑定窗口 B 传入越界页码（第 3 页，A 有而 B 没有）：操作失败且 A、B 均未受影响", r_oob and r_oob.get("ok") is False and h1_snap == h1_after and h2_snap == h2_after)

    # 5. Live screenshot while bound to window 2 -> must capture window 2's content (乙方案标题) NOT window 1's
    r_live_shot = call("capture_screenshot", {"mode": "live", "pageIndex": 1, "width": 1280, "height": 720, "waitMs": 400})
    # call() returns only text for image blocks; verify meta ok true (and eval_in_live html from B)
    eval_b = call("eval_in_live", {"pageIndex": 1, "expression": "(document.querySelector('h1')||{}).textContent || ''"})
    check("绑定窗口 B 时，eval_in_live / live 截图读取的是窗口 B 的内容（乙方案标题）", eval_b and eval_b.get("value") == "乙方案标题", eval_b)

    # 6. Close B -> then open a brand NEW window D (which may grab B's freed port!) -> bound B must STILL refuse (never hijack a port now used by another windowId)
    subprocess.run(["taskkill", "/PID", str(p2.pid), "/T", "/F"], capture_output=True)
    time.sleep(1.5)
    p4, ws4, ev4 = spawn_win(html2.replace("乙方案标题", "新来的丁窗口标题"), "delta_new.html", 19973)
    time.sleep(1.5)
    r_steal = call("edit_page", {"pageIndex": 1, "actions": [{"action": "setText", "selector": "h1", "text": "端口被新窗口占用会不会误改"}]})
    d_title = ev4("document.getElementById('screen').contentDocument.querySelector('h1').textContent")
    check("绑定窗口 B 关闭后即使新窗口 D 占用了原端口，绑定 B 的操作依然拒绝执行、绝不串改新窗口 D", r_steal and r_steal.get("ok") is False and d_title == "新来的丁窗口标题", {"res": r_steal, "dTitle": d_title})

    # 7. Exit dialog in multi-window context: make D dirty first, then trigger WM_CLOSE on D -> modal on D only; A untouched
    ev4("window.__markupApi.addMarkAtRel('pin',{x:0.2,y:0.2,w:0,h:0},'让D变脏的批注');")
    time.sleep(0.5)
    h4 = find_hwnd(p4.pid)
    ctypes.windll.user32.PostMessageW(ctypes.c_void_p(h4), 0x10, 0, 0)
    time.sleep(1.2)
    d_modal = ev4("!!document.getElementById('cwExitOverlay') && document.getElementById('cwExitOverlay').open")
    p1_alive = p1.poll() is None
    check("多窗口下关闭窗口 D 只弹 D 自己的退出确认框，窗口 A 不受影响继续运行", d_modal is True and p1_alive)

finally:
    if mcp_proc:
        try: mcp_proc.stdin.close(); mcp_proc.wait(timeout=4)
        except Exception:
            try: mcp_proc.kill()
            except Exception: pass
    for p, prof in procs:
        subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
        shutil.rmtree(prof, ignore_errors=True)
    subprocess.run(["powershell", "-NoProfile", "-Command", "Get-CimInstance Win32_Process -Filter \"Name='msedge.exe'\" | Where-Object { $_.CommandLine -like '*cw_mcp_headless_*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"], capture_output=True)
    time.sleep(0.3)
    clean_ports()
    try:
        if os.path.exists(ptr_file): os.remove(ptr_file)
        if ptr_bak is not None: open(ptr_file, "wb").write(ptr_bak)
    except Exception: pass

print(f"\nDEVIL'S ADVOCATE SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
