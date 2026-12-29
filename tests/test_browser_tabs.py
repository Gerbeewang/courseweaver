# -*- coding: utf-8 -*-
"""E2E verification of browser-style tabs + independent windows + unique window numbers + per-tab MCP isolation."""
import base64, ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
MCP_SCRIPT = os.path.join(os.path.dirname(EXE), "mcp", "courseware_workbench_mcp.js")
PORTS_DIR = os.path.join(os.path.dirname(EXE), "mcp", "ports")
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u32 = ctypes.windll.user32

work_dir = tempfile.mkdtemp(prefix="cw_tabs_test_")
out_dir = os.path.join(tempfile.gettempdir(), "cw_tabs_shots_" + str(int(time.time())))
os.makedirs(out_dir, exist_ok=True)
passed, failed = [], []

def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:500]), flush=True)

ptr_f = os.path.join(os.path.dirname(EXE), "cw_data_dir.txt")
ptr_bak = open(ptr_f, "rb").read() if os.path.exists(ptr_f) else None
open(ptr_f, "w", encoding="utf-8").write("NONE")

def clean_ports():
    if os.path.isdir(PORTS_DIR):
        for f in os.listdir(PORTS_DIR):
            if f.endswith(".json"):
                try: os.remove(os.path.join(PORTS_DIR, f))
                except Exception: pass

clean_ports()
procs = []

def make_html(title, body_txt, bg="#ffffff"):
    return f'<!doctype html><html><head><meta charset="utf-8"><title>{title}</title><style>.slide{{width:1280px;height:720px;padding:60px;box-sizing:border-box;background:{bg};color:#fff}}</style></head><body><section class="slide"><h1 id="mainTitle">{title}</h1><p>{body_txt}</p></section><section class="slide"><h1>{title} 第2页</h1></section></body></html>'

def launch(html_path=None, extra_args=None, dbg_port=19910, isolate=False, cwd_env=None):
    env = os.environ.copy()
    if isolate:
        env["CW_ALLOW_MULTI_INSTANCE"] = "1"
    env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={dbg_port} --disable-background-timer-throttling"
    args = [EXE]
    if extra_args: args += extra_args
    if html_path: args.append(html_path)
    p = subprocess.Popen(args, env=env, cwd=work_dir)
    procs.append(p)
    return p

def find_hwnd(pid):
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

def park(hwnd, w=1600, h=1000):
    # Windows DWM tracks window thumbnails for child HWNDs; WebView2 in C# is child HWND.
    u32.SetWindowPos(ctypes.c_void_p(hwnd), 0, -2600, 40, w, h, 0x0040)

def connect_tab(dbg_port, idx=0, timeout=30):
    deadline = time.time() + timeout
    while time.time() < deadline:
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{dbg_port}/json", timeout=2) as r:
                pages = [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
            if len(pages) > idx:
                ws = websocket.create_connection(pages[idx]["webSocketDebuggerUrl"], timeout=30, suppress_origin=True)
                seq = [0]
                def ev(expr, aw=False):
                    seq[0] += 1; mid = seq[0]
                    ws.send(json.dumps({"id": mid, "method": "Runtime.evaluate", "params": {"expression": expr, "returnByValue": True, "awaitPromise": aw}}))
                    while True:
                        m = json.loads(ws.recv())
                        if m.get("id") == mid:
                            res = m.get("result", {})
                            if "exceptionDetails" in res: return {"EXC": str(res["exceptionDetails"])[:250]}
                            return res.get("result", {}).get("value")
                def shot(name):
                    seq[0] += 1; mid = seq[0]
                    ws.send(json.dumps({"id": mid, "method": "Page.captureScreenshot", "params": {"format": "png"}}))
                    while True:
                        m = json.loads(ws.recv())
                        if m.get("id") == mid:
                            if "result" in m:
                                fp = os.path.join(out_dir, name + ".png")
                                open(fp, "wb").write(base64.b64decode(m["result"]["data"]))
                                print("  [SHOT]", fp, flush=True)
                            return
                return ws, ev, shot, pages[idx]
        except Exception:
            time.sleep(0.4)
    raise RuntimeError(f"No WebView2 page idx={idx} on debug port {dbg_port}")


def connect_by_tab_id(dbg_port, tab_id, timeout=25):
    deadline = time.time() + timeout
    while time.time() < deadline:
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{dbg_port}/json", timeout=2) as r:
                pages = [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
            for p in pages:
                ws = websocket.create_connection(p["webSocketDebuggerUrl"], timeout=5, suppress_origin=True)
                try:
                    ws.send(json.dumps({"id": 999001, "method": "Runtime.evaluate", "params": {"expression": "window.__cwTabId || ''", "returnByValue": True}}))
                    tid_val = None
                    t_end = time.time() + 3
                    while time.time() < t_end:
                        m = json.loads(ws.recv())
                        if m.get("id") == 999001:
                            tid_val = m.get("result", {}).get("result", {}).get("value")
                            break
                    if tid_val == tab_id:
                        seq = [100000]
                        def ev(expr, aw=False):
                            seq[0] += 1; mid = seq[0]
                            ws.send(json.dumps({"id": mid, "method": "Runtime.evaluate", "params": {"expression": expr, "returnByValue": True, "awaitPromise": aw}}))
                            while True:
                                m2 = json.loads(ws.recv())
                                if m2.get("id") == mid: return m2.get("result", {}).get("result", {}).get("value")
                        def shot(name):
                            seq[0] += 1; mid = seq[0]
                            ws.send(json.dumps({"id": mid, "method": "Page.captureScreenshot", "params": {"format": "png"}}))
                            while True:
                                m2 = json.loads(ws.recv())
                                if m2.get("id") == mid:
                                    if "result" in m2:
                                        fp = os.path.join(out_dir, name + ".png")
                                        open(fp, "wb").write(base64.b64decode(m2["result"]["data"]))
                                        print("  [SHOT]", fp, flush=True)
                                    return
                        return ws, ev, shot
                except Exception:
                    pass
                try: ws.close()
                except Exception: pass
            time.sleep(0.4)
        except Exception:
            time.sleep(0.4)
    raise RuntimeError(f"tab_id {tab_id} not found on debug port {dbg_port}")

def list_mcp_targets():
    # Query discovery via MCP stdio or read bridge /health? Easier: call MCP stdio server list_windows
    return mcp_call("list_windows", {})

mcp_proc = None
mcp_seq = 0
def mcp_call(name, args=None, timeout=60):
    global mcp_proc, mcp_seq
    if mcp_proc is None or mcp_proc.poll() is not None:
        env = os.environ.copy()
        env.pop("CW_BRIDGE_PORT", None)
        mcp_proc = subprocess.Popen(["node", MCP_SCRIPT], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env, bufsize=0)
        mcp_seq = 1
        mcp_proc.stdin.write(json.dumps({"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"tab-test","version":"1"}}}).encode() + b"\n")
        mcp_proc.stdin.flush()
        while True:
            o = json.loads(mcp_proc.stdout.readline().decode())
            if o.get("id") == 1: break
        mcp_proc.stdin.write(b'{"jsonrpc":"2.0","method":"notifications/initialized"}\n')
        mcp_proc.stdin.flush()
    mcp_seq += 1
    rid = mcp_seq
    mcp_proc.stdin.write(json.dumps({"jsonrpc":"2.0","id":rid,"method":"tools/call","params":{"name":name,"arguments":args or {}}}, ensure_ascii=False).encode() + b"\n")
    mcp_proc.stdin.flush()
    deadline = time.time() + timeout
    while time.time() < deadline:
        line = mcp_proc.stdout.readline()
        if not line: raise RuntimeError("MCP died")
        o = json.loads(line.decode("utf-8"))
        if o.get("id") == rid:
            txt = next((c["text"] for c in o.get("result", {}).get("content", []) if c.get("type") == "text"), "{}")
            return json.loads(txt)
    raise TimeoutError(name)

try:
    # === Scenario 1: Browser-like tab creation, switching, isolation of content & undo ===
    f1_path = os.path.join(work_dir, "alpha.html")
    open(f1_path, "w", encoding="utf-8").write(make_html("甲课件", "A原内容", "#1b4f72"))
    f2_path = os.path.join(work_dir, "beta.html")
    open(f2_path, "w", encoding="utf-8").write(make_html("乙课件", "B原内容", "#7b241c"))

    p1 = launch(f1_path, dbg_port=19910)
    time.sleep(5.5)
    hwnd1 = find_hwnd(p1.pid)
    park(hwnd1)
    time.sleep(0.5)
    ws1, ev1, shot1, page1_info = connect_tab(19910, 0)
    # Identify active tab (first app.html target)
    check("初始窗口打开，标签栏按钮存在", ev1("!!document.getElementById('btnNewWindow')") is True)

    id1 = ev1("window.__multiWindowApi.getIdentity()", True)
    print("  [INFO] tab1 identity:", json.dumps(id1, ensure_ascii=False), flush=True)
    check("初始窗口编号为「窗口 N」（非硬编码，带有效窗口编号）", isinstance(id1, dict) and int(id1.get("windowNum", 0)) >= 1, id1)

    # Create tab 2 via UI button -> 「新建空白标签页」
    ev1("document.getElementById('btnNewWindow').click()")
    time.sleep(0.3)
    ev1("document.getElementById('cwMwTabBtn').click()")
    time.sleep(4.0)

    targets = list_mcp_targets().get("windows", [])
    print("  [INFO] targets after new tab:", [(w.get("tabLabel"), w.get("fileName"), w.get("port")) for w in targets], flush=True)
    check("同一窗口里新建第 2 个标签页后，MCP 可发现 2 个独立标签目标", len(targets) == 2, targets)
    check("两个标签属于同一个窗口编号（winNum 相同）且 windowId 各不相同",
          len(targets) == 2 and targets[0].get("winNum") == targets[1].get("winNum") and targets[0].get("windowId") != targets[1].get("windowId"), targets)

    # Find tab2's CDP target (second page target on same debug port)
    def get_pages(port=19910):
        with urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=3) as r:
            return [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
    pages = get_pages()
    check("同一调试端口下存在 2 个独立 WebView2 页面实例", len(pages) == 2, len(pages))

    # Open tab2 target directly via its webSocketDebuggerUrl
    ws2, ev2, shot2, _ = connect_tab(19910, 1)
    # Modify tab1: change title text via DOM using evaluate (simulate user edit)
    ev1("(()=>{const h=document.getElementById('screen').contentDocument.getElementById('mainTitle');h.textContent='用户改了甲课件';try{record('改字',()=>{},{})}catch(e){};verNow=++verSeq;return h.textContent})()")
    # Open beta.html in new tab via C# openInNewTabReq from tab1
    r_ot = ev1(f"""new Promise(resolve=>{{
      const reqId='openBetaTab1';
      const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){{window.chrome.webview.removeEventListener('message',h);resolve(m.payload)}}}};
      window.chrome.webview.addEventListener('message',h);
      window.chrome.webview.postMessage({{type:'openInNewTabReq',reqId,filePath:{json.dumps(f2_path)}}});
    }})""", True)
    time.sleep(4.0)
    pages = get_pages()
    check("「打开 HTML 到新标签页」成功新增第 3 个标签", len(pages) == 3, len(pages))

    # Find beta tab by querying window.__cwTabId and matching registry fileName=='beta.html'
    beta_t_entry = next((w for w in mcp_call("list_windows", {}).get("windows", []) if w.get("fileName") == "beta.html"), None)
    check("新标签已加载 beta.html 并在桥接注册中可见", beta_t_entry is not None, beta_t_entry)
    ws3, ev3, shot3 = connect_by_tab_id(19910, beta_t_entry["windowId"])
    time.sleep(0.5)
    ev3("document.querySelectorAll('dialog[open]').forEach(d=>{try{d.close()}catch(_){};d.remove()})")
    b_title = ev3("document.getElementById('screen') && document.getElementById('screen').contentDocument.getElementById('mainTitle') && document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
    check("第 3 个标签正确载入了乙课件「乙课件」", b_title == "乙课件", b_title)

    # Tab 1 content remains what user edited (untouched by tab 3)
    a_title = ev1("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
    check("切到新标签编辑时，标签 1 的内容保持「用户改了甲课件」不串台", a_title == "用户改了甲课件", a_title)

    # Switch back to tab 1 via switchTabReq from C# host
    id_t1 = ev1("window.__cwTabId")
    ev1(f"""new Promise(resolve=>{{
      const reqId='swBack';
      const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){{window.chrome.webview.removeEventListener('message',h);resolve(m.payload)}}}};
      window.chrome.webview.addEventListener('message',h);
      window.chrome.webview.postMessage({{type:'switchTabReq',reqId,tabId:{json.dumps(id_t1)}}});
    }})""", True)
    time.sleep(1.0)
    check("切回标签 1 后内容与未撤销修改仍在", ev1("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent") == "用户改了甲课件")

    # MCP strict per-tab test: bind to Tab 3 (乙课件) and edit it via MCP while Tab 1 is active foreground tab!
    wlist = mcp_call("list_windows", {}).get("windows", [])
    check("MCP list_windows 现在能发现 3 个独立标签目标", len(wlist) == 3, wlist)
    t3_entry = next((w for w in wlist if w.get("fileName") == "beta.html"), None)
    t1_entry = next((w for w in wlist if w.get("fileName") == "alpha.html"), None)
    check("list_windows 返回每个标签的 winNum / tabLabel / tabId 信息",
          bool(t3_entry and t3_entry.get("tabLabel") and t3_entry.get("winNum") == id1.get("winNum")), wlist)

    # Unbound edit with 3 tabs open -> MUST be refused
    r_unb = mcp_call("edit_page", {"pageIndex": 1, "actions": [{"action": "setText", "selector": "#mainTitle", "text": "未绑定乱改"}]})
    check("同窗口有 3 个标签时，未绑定的 AI 修改被拒绝（绝不改错标签）", r_unb and r_unb.get("ok") is False and r_unb.get("needTargetWindow") is True, r_unb)

    # Bind Tab 3 -> modify -> Tab 1 & Tab 2 untouched, Tab 3 changed even though Tab 3 is in background!
    rb = mcp_call("set_target_window", {"windowId": t3_entry["windowId"]})
    check("set_target_window 绑定到标签 3 成功", rb and rb.get("ok") is True, rb)
    r_ed = mcp_call("edit_page", {"pageIndex": 1, "actions": [{"action": "setText", "selector": "#mainTitle", "text": "AI只改了标签3乙课件"}]})
    time.sleep(1.0)
    b_title_after = ev3("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
    a_title_after = ev1("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
    check("AI 只修改绑定的标签 3，同一窗口内正在显示的标签 1 完全未被改动",
          b_title_after == "AI只改了标签3乙课件" and a_title_after == "用户改了甲课件", {"b": b_title_after, "a": a_title_after})

    # Close Tab 3 via bridge internal? Close via detach or closeTabReq -> Tab 3 now has unsaved changes so prompt appears -> click discard in Tab 3
    mcp_call("edit_page", {"pageIndex": 1, "actions": [{"action": "setText", "selector": "#mainTitle", "text": "脏标签测试"}]})
    # Send closeTabReq to tab3 via its own bridge port directly
    import urllib.request as ur
    def exec_on_port(port, tool, args, expected_wid):
        req = ur.Request(f"http://127.0.0.1:{port}/exec", data=json.dumps({"tool": tool, "args": args, "expectedWindowId": expected_wid}).encode("utf-8"), headers={"Content-Type": "application/json"})
        with ur.urlopen(req, timeout=15) as r:
            return json.loads(r.read().decode())

    # First detach tab 2 (clean blank tab) to a NEW independent window!
    t2_entry = next((w for w in mcp_call("list_windows", {}).get("windows", []) if w.get("windowId") not in (t1_entry["windowId"], t3_entry["windowId"])), None)
    print("  [INFO] detaching tab2:", t2_entry, flush=True)
    # Use createTabReq + open beta to verify detach with dirty state preserved
    r_det = exec_on_port(t2_entry["port"], "activate_window", {}, t2_entry["windowId"])
    # Put content in tab 2 via MCP by binding? Use direct postMessage from tab2's WS
    t2_ws_target = [p for p in get_pages() if t2_entry["windowId"] != "" ]
    # Call detachTabReq from tab 2 via MCP eval? Use its HTTP bridge to run navigate? Easier: call its WS
    for p in get_pages():
        wtmp = websocket.create_connection(p["webSocketDebuggerUrl"], timeout=5, suppress_origin=True)
        wtmp.send(json.dumps({"id": 1, "method": "Runtime.evaluate", "params": {"expression": "window.__cwTabId", "returnByValue": True}}))
        while True:
            r = json.loads(wtmp.recv())
            if r.get("id") == 1:
                tid = r.get("result", {}).get("result", {}).get("value")
                if tid == t2_entry["windowId"]:
                    wtmp.send(json.dumps({"id": 2, "method": "Runtime.evaluate", "params": {"expression": "document.getElementById('blank') && document.getElementById('blank').click()"}}))
                    time.sleep(1.5)
                    wtmp.send(json.dumps({"id": 3, "method": "Runtime.evaluate", "params": {"expression": f"new Promise(resolve=>{{const reqId='detT2';const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){{window.chrome.webview.removeEventListener('message',h);resolve(m.payload)}}}};window.chrome.webview.addEventListener('message',h);window.chrome.webview.postMessage({{type:'detachTabReq',reqId,tabId:'{t2_entry['windowId']}'}});}})", "awaitPromise": True, "returnByValue": True}}))
                    while True:
                        r2 = json.loads(wtmp.recv())
                        if r2.get("id") == 3: break
                break
        wtmp.close()
    time.sleep(4.5)
    # Check new window number allocated globally: find all live windows in registry
    reg_wins = mcp_call("list_windows", {}).get("windows", [])
    win_nums = sorted(set(w.get("winNum") for w in reg_wins if w.get("winNum")))
    print("  [INFO] winNums after detach:", win_nums, [(w.get("winNum"), w.get("fileName"), w.get("tabLabel")) for w in reg_wins], flush=True)
    check("拆出标签为独立窗口后，新窗口拥有不同的窗口编号（不再都是窗口 1！）", len(win_nums) >= 2 and len(set(w["winNum"] for w in reg_wins)) == len(reg_wins) or len(win_nums) >= 2, {"winNums": win_nums, "count": len(reg_wins)})

    # Close tab 3 via C# closeTabReq on its own WS
    t3_ws_found = None
    for p in get_pages():
        if p["webSocketDebuggerUrl"] == ws3 or True:
            pass
    # Close dirty tab 3 -> expect unified exit dialog inside tab 3 only, then click discard -> tab 1 & tab2 detached window stay alive!
    r_close3 = ev3(f"""new Promise(resolve=>{{
      const reqId='closeT3';
      const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){{window.chrome.webview.removeEventListener('message',h);resolve(m.payload)}}}};
      window.chrome.webview.addEventListener('message',h);
      window.chrome.webview.postMessage({{type:'closeTabReq',reqId,tabId:window.__cwTabId}});
    }})""", True)
    time.sleep(1.5)
    ex_open = ev3("!!document.getElementById('cwExitOverlay') && document.getElementById('cwExitOverlay').open")
    ex_title = ev3("(document.getElementById('cwExitTitle')||{}).textContent||''")
    check("关闭有未保存修改的标签时，仅在该标签内弹出「关闭标签前保存修改？」确认框", ex_open is True and "标签" in ex_title, {"open": ex_open, "title": ex_title})
    # Click 不保存退出
    ev3("document.getElementById('cwExitDiscardBtn').click()")
    time.sleep(2.0)
    # Verify tab1 still alive, tab3 gone from discovery
    after_close_targets = mcp_call("list_windows", {}).get("windows", [])
    t3_still = any(w.get("windowId") == t3_entry["windowId"] for w in after_close_targets)
    a_alive = ev1("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
    check("确认「不保存退出」后只关闭标签 3，标签 1 与拆出的独立窗口完好无损", not t3_still and a_alive == "用户改了甲课件", {"t3Still": t3_still, "a": a_alive, "remaining": len(after_close_targets)})

    # === Scenario 2: Default EXE launch WITHOUT --new-window merges into existing window as a new tab & exits itself ===
    f3_path = os.path.join(work_dir, "gamma_open.html")
    open(f3_path, "w", encoding="utf-8").write(make_html("丙课件", "C内容", "#196f3d"))
    env_normal = os.environ.copy()
    env_normal.pop("CW_ALLOW_MULTI_INSTANCE", None)
    env_normal["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = "--remote-debugging-port=19999 --disable-background-timer-throttling"
    p_extra = subprocess.Popen([EXE, f3_path], env=env_normal, cwd=work_dir)
    # Expected: p_extra forwards openInHost via WM_COPYDATA and exits within 5s!
    try:
        ret_code = p_extra.wait(timeout=10)
        exited_cleanly = True
    except subprocess.TimeoutExpired:
        exited_cleanly = False
    time.sleep(4.0)
    after_merge_launch = mcp_call("list_windows", {}).get("windows", [])
    gamma_present = [w for w in after_merge_launch if w.get("fileName") == "gamma_open.html"]
    check("不设置多实例环境变量时双击/命令行打开 HTML：启动器进程转发后自行退出（不残留多余进程）", exited_cleanly, p_extra.poll())
    check("双击/命令行打开的 HTML 已作为新标签合并进已有窗口", len(gamma_present) >= 1, after_merge_launch)

    # Also test launching bare EXE (no file) without env -> merges a blank tab into existing window and exits
    p_bare = subprocess.Popen([EXE], env=env_normal, cwd=work_dir)
    try:
        p_bare.wait(timeout=10)
        bare_exited = True
    except subprocess.TimeoutExpired:
        bare_exited = False
    time.sleep(3.0)
    targets_after_bare = mcp_call("list_windows", {}).get("windows", [])
    max_tabs_in_any_win = max((w.get("tabCount") or 0) for w in targets_after_bare) if targets_after_bare else 0
    check("双击空 EXE（无文件参数）合并为一个新空白标签进已有窗口，启动器自行退出", bare_exited and max_tabs_in_any_win >= 2, {"exited": bare_exited, "maxTabs": max_tabs_in_any_win})

    # Bring tab 1 to front then screenshot its content
    ev1("window.__multiWindowApi && window.__multiWindowApi.getIdentity()")
    ev1(f"""new Promise(resolve=>{{
      const reqId='swFrontFinal';
      const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){{window.chrome.webview.removeEventListener('message',h);resolve(m.payload)}}}};
      window.chrome.webview.addEventListener('message',h);
      window.chrome.webview.postMessage({{type:'switchTabReq',reqId,tabId:{json.dumps(id1['tabId'])}}});
    }})""", True)
    time.sleep(1.2)
    ev1_ws, ev1_f, shot1b = connect_by_tab_id(19910, id1["tabId"])
    shot1b("tabs_content_overview")

    # === Scenario 3: Merge an independent window's tabs back into main window ===
    # Find detached window (winNum != main winNum)
    cur_targets = mcp_call("list_windows", {}).get("windows", [])
    other_win_nums = sorted(set(w.get("winNum") for w in cur_targets if w.get("winNum") != id1.get("winNum")))
    print("  [INFO] other window numbers to merge:", other_win_nums, flush=True)
    if other_win_nums:
        target_other = other_win_nums[0]
        r_merge = ev1_f(f"""new Promise(resolve=>{{
          const reqId='mergeOther1';
          const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){{window.chrome.webview.removeEventListener('message',h);resolve(m.payload)}}}};
          window.chrome.webview.addEventListener('message',h);
          window.chrome.webview.postMessage({{type:'mergeWindowIntoMeReq',reqId,fromWinNum:{target_other}}});
        }})""", True)
        print("  [INFO] mergeWindowIntoMeReq result:", json.dumps(r_merge, ensure_ascii=False), flush=True)
        time.sleep(4.0)
        after_merge = mcp_call("list_windows", {}).get("windows", [])
        other_remaining = [w for w in after_merge if w.get("winNum") == target_other]
        main_win_tabs = [w for w in after_merge if w.get("winNum") == id1.get("winNum")]
        print("  [INFO] after merge main_win_tabs:", len(main_win_tabs), "other_remaining:", len(other_remaining), flush=True)
        check("「合并独立窗口回标签栏」成功将对方标签并入当前窗口（对方独立窗口不再保留该标签）", len(other_remaining) == 0 and len(main_win_tabs) >= 2, {"merged": r_merge, "mainTabs": len(main_win_tabs), "otherLeft": len(other_remaining)})

    # === Scenario 4: Multiple independent windows get DISTINCT global window numbers ===
    p_sep1 = launch(f1_path, extra_args=["--new-window"], dbg_port=19951, isolate=True)
    time.sleep(5.5)
    p_sep2 = launch(f2_path, extra_args=["--new-window"], dbg_port=19952, isolate=True)
    time.sleep(5.5)
    reg_targets = mcp_call("list_windows", {}).get("windows", [])
    # Group by (pid, winNum): each distinct window HWND must have a unique winNum
    win_hwnd_map = {}
    # Check registry entries: group by (pid, title window num) -> distinct winNum across different root windows
    win_nums_list = [w.get("winNum") for w in reg_targets if w.get("winNum")]
    print("  [INFO] winNums across all targets:", sorted(win_nums_list), flush=True)
    # Count distinct processes (pids) vs distinct winNums: with 3+ separate windows (some having multiple tabs), each separate window has its own winNum.
    pids_to_winnums = {}
    for w in reg_targets:
        pids_to_winnums.setdefault(w.get("pid"), set()).add(w.get("winNum"))
    overlap_pairs = 0
    pkeys = list(pids_to_winnums.keys())
    for i in range(len(pkeys)):
        for j in range(i+1, len(pkeys)):
            if pids_to_winnums[pkeys[i]] & pids_to_winnums[pkeys[j]]: overlap_pairs += 1
    check("多个独立窗口/进程并存时，它们的窗口编号完全不重叠（彻底告别两个都是「窗口 1」）", len(pkeys) >= 2 and overlap_pairs == 0, {"pidsToWinNums": {str(k): list(v) for k, v in pids_to_winnums.items()}})

    print("Screenshots dir:", out_dir, flush=True)
finally:
    if mcp_proc:
        try: mcp_proc.kill()
        except Exception: pass
    for p in procs:
        try: subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
        except Exception: pass
    if os.path.isdir(PORTS_DIR):
        for f in os.listdir(PORTS_DIR):
            try:
                d = json.loads(open(os.path.join(PORTS_DIR, f), encoding="utf-8").read())
                pid = d.get("pid")
                if pid:
                    r = subprocess.run(["powershell", "-NoProfile", "-Command", f"(Get-CimInstance Win32_Process -Filter 'ProcessId={pid}').ExecutablePath"], capture_output=True, text=True)
                    if EXE.lower() in r.stdout.lower():
                        subprocess.run(["taskkill", "/PID", str(pid), "/T", "/F"], capture_output=True)
            except Exception: pass
    time.sleep(0.5)
    clean_ports()
    try:
        if os.path.exists(ptr_f): os.remove(ptr_f)
        if ptr_bak is not None: open(ptr_f, "wb").write(ptr_bak)
    except Exception: pass

print(f"BROWSER TABS SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
