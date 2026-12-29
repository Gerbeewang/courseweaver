# -*- coding: utf-8 -*-
"""Verify smooth switching + same-process zero-reload moves + cross-process moves (v1.8.4)."""
import ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env
import websocket

EXE = test_env.get_exe_path()
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u32 = ctypes.windll.user32
u32.GetForegroundWindow.restype = ctypes.c_void_p
u32.GetAncestor.argtypes = [ctypes.c_void_p, ctypes.c_uint]
u32.GetAncestor.restype = ctypes.c_void_p

work_dir = tempfile.mkdtemp(prefix="cw_smooth_clean_")
PORTS_DIR = os.path.join(os.path.dirname(EXE), "mcp", "ports")
passed, failed = [], []
def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:400]), flush=True)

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
def launch(dbg_port, args=None):
    env = os.environ.copy()
    env["CW_ALLOW_MULTI_INSTANCE"] = "1"
    prof = os.path.join(work_dir, "prof_" + str(dbg_port))
    env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={dbg_port} --user-data-dir={prof} --disable-background-timer-throttling"
    p = subprocess.Popen([EXE] + (args or []), env=env, cwd=work_dir)
    procs.append(p)
    return p

def connect_by_tid(port, tid=None, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        try:
            pages = [t for t in json.loads(urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=2).read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
        except Exception:
            pages = []
        for pg in pages:
            ws = websocket.create_connection(pg["webSocketDebuggerUrl"], timeout=10, suppress_origin=True)
            if tid is not None:
                ws.send(json.dumps({"id": 999, "method": "Runtime.evaluate", "params": {"expression": "window.__cwTabId||''", "returnByValue": True}}))
                ok = False
                try:
                    while True:
                        m = json.loads(ws.recv())
                        if m.get("id") == 999:
                            ok = m.get("result", {}).get("result", {}).get("value") == tid
                            break
                except Exception:
                    pass
                if not ok: ws.close(); continue
            seq = [5000]
            def ev(expr, aw=False):
                seq[0] += 1; mid = seq[0]
                ws.send(json.dumps({"id": mid, "method": "Runtime.evaluate", "params": {"expression": expr, "returnByValue": True, "awaitPromise": aw}}))
                while True:
                    m2 = json.loads(ws.recv())
                    if m2.get("id") == mid: return m2.get("result", {}).get("result", {}).get("value")
            return ws, ev
        time.sleep(0.3)
    raise RuntimeError(f"tab {tid} not found on port {port}")

def bridge_post(port, tool, args, wid):
    req = urllib.request.Request(f"http://127.0.0.1:{port}/exec", data=json.dumps({"tool": tool, "args": args, "expectedWindowId": wid}).encode(), headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=30) as r:
        return json.loads(r.read().decode())

def list_bridge_targets():
    res = []
    if not os.path.isdir(PORTS_DIR): return res
    for f in os.listdir(PORTS_DIR):
        if not f.endswith(".json"): continue
        try:
            d = json.loads(open(os.path.join(PORTS_DIR, f), encoding="utf-8").read())
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{d['port']}/health", timeout=2) as r:
                    h = json.loads(r.read().decode())
                    if h.get("windowId") == d.get("windowId"): res.append(d)
            except Exception: pass
        except Exception: pass
    return res

def make_html(title, color):
    return f'<!doctype html><html><body style="background:{color}"><section class="slide" style="width:1280px;height:720px;padding:40px"><h1 id="mainTitle">{title}</h1></section><section class="slide"><h1>{title} P2</h1></section></body></html>'

try:
    fA = os.path.join(work_dir, "a.html"); open(fA, "w", encoding="utf-8").write(make_html("Alpha", "#1b4f72"))
    p1 = launch(19951, [fA]); time.sleep(5.5)
    p2 = launch(19952, ["--new-window"]); time.sleep(5.5)

    ws1, ev1 = connect_by_tid(19951)
    id1 = ev1("window.__multiWindowApi.getIdentity()", True)
    win1 = int(id1["winNum"]); tabA = id1["tabId"]
    ws2, ev2 = connect_by_tid(19952)
    id2 = ev2("window.__multiWindowApi.getIdentity()", True)
    win2 = int(id2["winNum"])

    for i in range(2):
        ev1(f"""new Promise(r=>{{const q='c{i}';const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===q){{window.chrome.webview.removeEventListener('message',h);r(1)}}}};window.chrome.webview.addEventListener('message',h);window.chrome.webview.postMessage({{type:'createTabReq',reqId:q}})}})""", True)
        time.sleep(2.2)

    targets_w1 = [t for t in list_bridge_targets() if t.get("winNum") == win1]
    tids_w1 = [t["tabId"] for t in targets_w1]
    check("窗口 1 拥有 3 个独立标签目标", len(tids_w1) == 3, tids_w1)

    lats = []
    ws_map = {}
    for t in targets_w1:
        ws_t, ev_t = connect_by_tid(19951, t["tabId"])
        ws_map[t["tabId"]] = ev_t
    for i in range(9):
        src = tids_w1[i % 3]; dst = tids_w1[(i + 1) % 3]
        ms = ws_map[src](f"""(async()=>{{const t0=performance.now();await new Promise(r=>{{const q='s{i}';const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===q){{window.chrome.webview.removeEventListener('message',h);r()}}}};window.chrome.webview.addEventListener('message',h);window.chrome.webview.postMessage({{type:'switchTabReq',reqId:q,tabId:'{dst}'}})}});return performance.now()-t0}})()""", True)
        lats.append(round(ms, 1))
    med = sorted(lats)[len(lats)//2]
    check(f"标签切换中位延迟 < 35ms（实测 {med}ms）", med < 35, lats)

    # --- Test A: SAME-PROCESS move (open another window in W1's process via openNewWindowReq) ---
    b1 = next(t for t in targets_w1 if t["tabId"] == tids_w1[0])
    bridge_post(b1["port"], "activate_window", {}, b1["tabId"])
    time.sleep(0.8)
    ev1_ws, ev1_f = connect_by_tid(19951, tids_w1[0])
    ev1_f("window.chrome.webview.postMessage({type:'openNewWindowReq',filePath:''}); true")
    time.sleep(4.5)
    new_same_win = None
    for t in list_bridge_targets():
        if t.get("pid") == p1.pid and t.get("winNum") != win1:
            new_same_win = int(t["winNum"]); break
    check("openNewWindowReq 在同一进程开出新独立窗口", new_same_win is not None, new_same_win)

    bridge_post(next(t["port"] for t in list_bridge_targets() if t["tabId"] == tabA), "edit_page", {"pageIndex": 1, "actions": [{"action": "setText", "selector": "#mainTitle", "text": "Alpha同进程改"}]}, tabA)
    any_w1_tab = next(t for t in list_bridge_targets() if t.get("winNum") == win1 and t["tabId"] != tabA)
    bridge_post(any_w1_tab["port"], "activate_window", {}, any_w1_tab["tabId"])
    time.sleep(0.8)
    _, ev_sender = connect_by_tid(19951, any_w1_tab["tabId"])
    ev_sender(f"window.chrome.webview.postMessage({{type:'moveTabToWindowReq',reqId:'sp1',tabId:'{tabA}',targetWinNum:{new_same_win}}}); true")
    time.sleep(2.5)
    wsA_same, evA_same = connect_by_tid(19951, tabA)
    idA_sp = evA_same("window.__multiWindowApi.getIdentity()", True)
    bridge_post(int(idA_sp["port"]), "undo", {}, tabA)
    time.sleep(0.5)
    t_undo = evA_same("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
    check("同进程零重载搬移后：撤销栈原样保留（undo 恢复「Alpha」原标题）", t_undo == "Alpha", t_undo)

    # --- Test B: CROSS-PROCESS move from tabA's current process to W2 (19952) and back ---
    bridge_post(int(idA_sp["port"]), "edit_page", {"pageIndex": 1, "actions": [{"action": "setText", "selector": "#mainTitle", "text": "Alpha跨进程前"}]}, tabA)
    time.sleep(0.5)
    regA = next(t for t in list_bridge_targets() if t["tabId"] == tabA)
    src_win = int(regA["winNum"])
    # Send via bridge HTTP __cwTransferExport? Use host message via another tab or direct HTTP post? We can call host message via bridge /exec with tool 'switchTabReq'? Better: send via CDP on src_win tab on 19951
    sibs = [t for t in list_bridge_targets() if t.get("winNum") == src_win and t["tabId"] != tabA]
    if sibs:
        bridge_post(sibs[0]["port"], "activate_window", {}, sibs[0]["tabId"])
        time.sleep(0.6)
        _, ev_sib = connect_by_tid(19951, sibs[0]["tabId"])
    else:
        _, ev_sib = connect_by_tid(19951, tabA)
    ev_sib(f"window.chrome.webview.postMessage({{type:'moveTabToWindowReq',reqId:'cp1',tabId:'{tabA}',targetWinNum:{win2}}}); true")
    time.sleep(5.0)
    wsA_cp, evA_cp = connect_by_tid(19952, tabA, timeout=20)
    t_cp = evA_cp("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
    check(f"跨进程移动标签到窗口 {win2}：tabId 保持不变且内容完整载入", t_cp == "Alpha跨进程前", t_cp)

    # Cross-process back to win1 via direct host post from any live tab in W2 process (send via W2's own WS so sender survives)
    _, evW2 = connect_by_tid(19952)
    evW2(f"window.chrome.webview.postMessage({{type:'moveTabToWindowReq',reqId:'cp2',tabId:'{tabA}',targetWinNum:{win1}}}); true")
    time.sleep(5.0)
    wsA_back, evA_back = connect_by_tid(19951, tabA, timeout=20)
    idA_back = evA_back("window.__multiWindowApi.getIdentity()", True)
    bridge_post(int(idA_back["port"]), "edit_page", {"pageIndex": 1, "actions": [{"action": "setText", "selector": "#mainTitle", "text": "移回后新改"}]}, tabA)
    time.sleep(0.5)
    bridge_post(int(idA_back["port"]), "undo", {}, tabA)
    time.sleep(0.5)
    t_back_undo = evA_back("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
    check("跨进程移回窗口 1 后：tabId 不变、编辑与撤销正常", t_back_undo == "Alpha跨进程前", t_back_undo)

finally:
    for p in procs:
        try: subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
        except Exception: pass
    time.sleep(0.5)
    clean_ports()
    shutil.rmtree(work_dir, ignore_errors=True)
    try:
        if os.path.exists(ptr_f): os.remove(ptr_f)
        if ptr_bak is not None: open(ptr_f, "wb").write(ptr_bak)
    except Exception: pass

print(f"SMOOTH TABS CLEAN SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
