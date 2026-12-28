# -*- coding: utf-8 -*-
"""Multi-window isolation & MCP safe routing E2E test: 3 real EXE processes running concurrently."""
import ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket

EXE = r"E:\workspace\03_项目\01_project\HTML编辑工作台\release\课件工作台.exe"
MCP_SCRIPT = os.path.join(os.path.dirname(EXE), "mcp", "courseware_workbench_mcp.js")
if not os.path.exists(MCP_SCRIPT):
    MCP_SCRIPT = r"E:\workspace\03_项目\01_project\HTML编辑工作台\release\mcp\courseware_workbench_mcp.js"
PORTS_DIR = os.path.join(os.path.dirname(EXE), "mcp", "ports")

ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
work_dir = tempfile.mkdtemp(prefix="cw_mw_e2e_")
out_shots = os.path.join(tempfile.gettempdir(), "cw_mw_shots_" + str(int(time.time())))
os.makedirs(out_shots, exist_ok=True)

passed, failed = [], []
def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:350]), flush=True)

# Create 3 distinct HTML files on disk
files = {}
for tag, title, color in [("A", "项目Alpha封面", "#1a5276"), ("B", "项目Beta封面", "#7b241c"), ("C", "项目Gamma封面", "#196f3d")]:
    fp = os.path.join(work_dir, f"project_{tag}.html")
    html = f'<!doctype html><html><head><meta charset="utf-8"><title>{title}</title><style>.slide{{width:1280px;height:720px;background:{color};color:#fff;padding:60px;box-sizing:border-box}}</style></head><body><section class="slide"><h1 id="mainTitle">{title}</h1><p class="desc">{tag} 原始内容未改动</p></section><section class="slide"><h1>{tag} 第二页</h1></section></body></html>'
    open(fp, "w", encoding="utf-8").write(html)
    files[tag] = (fp, html)

# Clean stale port registry files in ports dir from prior runs
if os.path.isdir(PORTS_DIR):
    for f in os.listdir(PORTS_DIR):
        if f.endswith(".json"):
            try: os.remove(os.path.join(PORTS_DIR, f))
            except Exception: pass

env = os.environ.copy()
env["CW_ALLOW_MULTI_INSTANCE"] = "1"
# Remove CW_BRIDGE_PORT so each MCP server resolves via port registry files
env.pop("CW_BRIDGE_PORT", None)

procs = {}
cdp_ws = {}
mcp_proc = None

def launch_win(tag, html_path, dbg_port):
    prof = tempfile.mkdtemp(prefix=f"cw_mw_prof_{tag}_")
    e = env.copy()
    e["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={dbg_port} --user-data-dir={prof} --disable-background-timer-throttling"
    p = subprocess.Popen([EXE, html_path], env=e)
    # Connect CDP to this exact window
    ws_url = None
    for _ in range(80):
        time.sleep(0.3)
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{dbg_port}/json", timeout=1) as r:
                pages = [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
            if pages: ws_url = pages[0]["webSocketDebuggerUrl"]; break
        except Exception: pass
    ws = websocket.create_connection(ws_url, timeout=30, suppress_origin=True)
    seq = [0]
    def ev(expr, aw=False):
        seq[0] += 1; mid = seq[0]
        ws.send(json.dumps({"id": mid, "method": "Runtime.evaluate", "params": {"expression": expr, "returnByValue": True, "awaitPromise": aw}}))
        while True:
            m = json.loads(ws.recv())
            if m.get("id") == mid: return m.get("result", {}).get("result", {}).get("value")
    # disable first-run modal via pointer? Point cw_data_dir.txt? Instead close first-run dialog if it pops up
    return p, prof, ws, ev

def close_win_ev(ev):
    # Close any open dialogs (like first-run storage prompt) via DOM so tests aren't blocked
    ev("document.querySelectorAll('dialog[open]').forEach(d=>{try{d.close()}catch(_){}; d.remove()})")
    time.sleep(0.2)

mcp_seq = 0
def mcp_call(name, args=None, timeout=60):
    global mcp_seq, mcp_proc
    if mcp_proc is None or mcp_proc.poll() is not None:
        mcp_proc = subprocess.Popen(["node", MCP_SCRIPT], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env, bufsize=0)
        mcp_seq = 0
        mcp_seq += 1
        mcp_proc.stdin.write(json.dumps({"jsonrpc":"2.0","id":mcp_seq,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"mw-test","version":"1"}}}).encode("utf-8") + b"\n")
        mcp_proc.stdin.flush()
        while True:
            line = mcp_proc.stdout.readline()
            if not line: raise RuntimeError("MCP server died")
            o = json.loads(line.decode("utf-8"))
            if o.get("id") == mcp_seq: break
        mcp_seq += 1
        mcp_proc.stdin.write(b'{"jsonrpc":"2.0","method":"notifications/initialized"}\n')
        mcp_proc.stdin.flush()
    mcp_seq += 1
    rid = mcp_seq
    mcp_proc.stdin.write(json.dumps({"jsonrpc":"2.0","id":rid,"method":"tools/call","params":{"name":name,"arguments":args or {}}}, ensure_ascii=False).encode("utf-8") + b"\n")
    mcp_proc.stdin.flush()
    deadline = time.time() + timeout
    while time.time() < deadline:
        line = mcp_proc.stdout.readline()
        if not line:
            if mcp_proc.poll() is not None: raise RuntimeError("MCP exited")
            continue
        o = json.loads(line.decode("utf-8"))
        if o.get("id") == rid:
            content = o.get("result", {}).get("content", [])
            txt = next((c["text"] for c in content if c.get("type") == "text"), "{}")
            try: return json.loads(txt)
            except Exception: return {"raw": txt}
    raise TimeoutError(name)

try:
    # 1. Launch Window A normally via file arg (NO CW_ALLOW_MULTI_INSTANCE flag? We set CW_ALLOW_MULTI_INSTANCE=1 to allow our test harness; test real mutex separately below!)
    pA, profA, wsA, evA = launch_win("A", files["A"][0], 19980)
    time.sleep(4.5)
    close_win_ev(evA)
    time.sleep(1.5)
    titleA = evA("window.__multiWindowApi.getIdentity().then(r=>JSON.stringify(r))")
    tagA = evA("(document.getElementById('cwWinBadge')||{}).textContent||''")
    check("窗口 A 正常打开 project_A.html 并拥有独立窗口标识（窗口编号徽标可见）", bool(tagA) and "窗口" in tagA, {"id": titleA, "badge": tagA})

    # 2. Verify explicit --new-window spawns an independent OS window without requiring CW_ALLOW_MULTI_INSTANCE:
    eB = env.copy()
    eB.pop("CW_ALLOW_MULTI_INSTANCE", None)  # Verify --new-window alone is sufficient (no merge into A)
    profB = tempfile.mkdtemp(prefix="cw_mw_prof_B_")
    eB["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port=19981 --user-data-dir={profB} --disable-background-timer-throttling"
    pB = subprocess.Popen([EXE, "--new-window", files["B"][0]], env=eB)
    procs["B"] = (pB, profB)
    time.sleep(5.0)
    # Check B is still running (did not exit via mutex)
    b_alive = pB.poll() is None
    check("传 --new-window 且不设置多实例环境变量时：独立窗口 B 正常启动不被合并或退出", b_alive, pB.poll())

    wsB = websocket.create_connection([t for t in json.loads(urllib.request.urlopen("http://127.0.0.1:19981/json").read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")][0]["webSocketDebuggerUrl"], timeout=30, suppress_origin=True)
    seqB = [0]
    def evB(expr, aw=False):
        seqB[0] += 1; mid = seqB[0]
        wsB.send(json.dumps({"id": mid, "method": "Runtime.evaluate", "params": {"expression": expr, "returnByValue": True, "awaitPromise": aw}}))
        while True:
            m = json.loads(wsB.recv())
            if m.get("id") == mid: return m.get("result", {}).get("result", {}).get("value")
    evB("document.querySelectorAll('dialog[open]').forEach(d=>{try{d.close()}catch(_){};d.remove()})")
    time.sleep(2.0)

    # 3. From Window A's UI click 「新窗口」 -> 「新建空白项目（新窗口）」 to open a 3rd window C
    has_btn = evA("!!document.getElementById('btnNewWindow')")
    check("窗口 A 顶部栏显示常驻「新窗口」按钮", has_btn is True)
    # Click menu item via JS (triggers C# openNewWindowReq spawning C process)
    evA("document.getElementById('btnNewWindow').click()")
    time.sleep(0.3)
    evA("(document.getElementById('cwMwWinBtn')||document.getElementById('cwMwBlankBtn')) && (document.getElementById('cwMwWinBtn')||document.getElementById('cwMwBlankBtn')).click()")
    time.sleep(5.5)

    # Find C window via ports registry (3rd PID)
    port_files = [os.path.join(PORTS_DIR, f) for f in os.listdir(PORTS_DIR)] if os.path.isdir(PORTS_DIR) else []
    check("窗口注册表中出现多个窗口注册项（至少 3 个）", len(port_files) >= 3, [os.path.basename(x) for x in port_files])

    # 4. Start real MCP stdio server & list_windows
    init_info = mcp_call("list_windows", {})
    wins = (init_info or {}).get("windows", [])
    check("MCP list_windows 能发现全部 3 个窗口（A、B、C）", len(wins) >= 3, wins)

    # Identify window B's windowId by matching fileName or title
    b_entry = next((w for w in wins if w.get("fileName") == "project_B.html"), None)
    a_entry = next((w for w in wins if w.get("fileName") == "project_A.html"), None)
    check("list_windows 中准确识别出窗口 A（project_A.html）和窗口 B（project_B.html）的 windowId 和端口", bool(b_entry) and bool(a_entry) and b_entry.get("windowId") != a_entry.get("windowId"), wins)

    # 5. SAFETY TEST: Without binding target window when >1 windows exist, mutation MUST be refused
    beforeA_body = evA("document.getElementById('screen').contentDocument.body.innerHTML")
    _, = (),
    r_unbound = mcp_call("edit_page", {"pageIndex": 1, "actions": [{"action": "setText", "selector": "h1", "text": "AI 未绑定乱改"}]})
    check("多窗口未绑定时 AI 修改被拒绝（绝不猜窗口）", r_unbound and r_unbound.get("ok") is False and r_unbound.get("needTargetWindow") is True, r_unbound)
    afterA_unbound = evA("document.getElementById('screen').contentDocument.body.innerHTML")
    check("未绑定拒绝后窗口 A 内容一字未动", beforeA_body == afterA_unbound)

    # 6. Bind target window to B, then modify B only
    bind_res = mcp_call("set_target_window", {"windowId": b_entry["windowId"]})
    check("set_target_window 成功绑定到窗口 B", bind_res and bind_res.get("ok") and bind_res.get("boundWindow", {}).get("windowId") == b_entry["windowId"], bind_res)

    r_ed1 = mcp_call("edit_page", {"pageIndex": 1, "actions": [{"action": "setText", "selector": "#mainTitle", "text": "这是AI在窗口B改的标题"}]})
    r_ins1 = mcp_call("insert_page", {"afterPageIndex": 2, "html": '<section class="slide"><h1>AI在B新加的页</h1></section>'})
    time.sleep(1.0)
    check("绑定 B 后通过 MCP 修改与插页成功", r_ed1 and r_ed1.get("ok") and r_ins1 and r_ins1.get("ok"), {"ed": r_ed1, "ins": r_ins1})

    b_title_dom = evB("document.getElementById('screen').contentDocument.querySelector('h1') && document.getElementById('screen').contentDocument.querySelector('h1').textContent")
    b_cards = evB("document.querySelectorAll('#pages .pageCard').length")
    a_title_dom = evA("document.getElementById('screen').contentDocument.querySelector('h1') && document.getElementById('screen').contentDocument.querySelector('h1').textContent")
    a_cards = evA("document.querySelectorAll('#pages .pageCard').length")

    check("窗口 B 的标题与页数已按 AI 指令改变（页数 2->3）", b_title_dom == "这是AI在窗口B改的标题" and b_cards == 3, {"bTitle": b_title_dom, "bCards": b_cards})
    check("窗口 A 完全未被波及（标题保持「项目Alpha封面」、仍为 2 页）", a_title_dom == "项目Alpha封面" and a_cards == 2, {"aTitle": a_title_dom, "aCards": a_cards})

    # Save B via MCP and check only B's disk file changed while A's disk file is byte-identical to original!
    b_saved_path = os.path.join(work_dir, "project_B_saved.html")
    mcp_call("save_workbench", {"saveAsPath": b_saved_path})
    a_disk_after = open(files["A"][0], encoding="utf-8").read()
    check("窗口 B 另存文件包含 AI 修改，而磁盘上 A 的原文件内容完全不变", os.path.exists(b_saved_path) and "这是AI在窗口B改的标题" in open(b_saved_path, encoding="utf-8").read() and a_disk_after == files["A"][1])

    # 7. SAFETY TEST: Close Window B process -> subsequent AI calls MUST fail with targetWindowClosed and NOT touch A or C
    subprocess.run(["taskkill", "/PID", str(pB.pid), "/T", "/F"], capture_output=True)
    time.sleep(1.5)
    r_after_close = mcp_call("edit_page", {"pageIndex": 1, "actions": [{"action": "setText", "selector": "h1", "text": "窗口B已关却误改别人"}]})
    a_title_after_close = evA("document.getElementById('screen').contentDocument.querySelector('h1').textContent")
    check("绑定的窗口 B 被关闭后：AI 修改立即报错停下（targetWindowClosed），绝不误改窗口 A", r_after_close and r_after_close.get("ok") is False and (r_after_close.get("targetWindowClosed") or "关闭" in str(r_after_close.get("error", ""))) and a_title_after_close == "项目Alpha封面", r_after_close)

    # Cleanup remaining test processes C & A
    for f in os.listdir(PORTS_DIR):
        try:
            d = json.loads(open(os.path.join(PORTS_DIR, f), encoding="utf-8").read())
            if int(d.get("pid", 0)) != 0:
                subprocess.run(["taskkill", "/PID", str(d["pid"]), "/T", "/F"], capture_output=True)
        except Exception: pass
    subprocess.run(["taskkill", "/PID", str(pA.pid), "/T", "/F"], capture_output=True)
    time.sleep(0.5)

finally:
    if mcp_proc:
        try: mcp_proc.stdin.close(); mcp_proc.wait(timeout=4)
        except Exception:
            try: mcp_proc.kill()
            except Exception: pass
    for p, prof in procs.values():
        try: subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
        except Exception: pass
    subprocess.run(["powershell", "-NoProfile", "-Command", "Get-CimInstance Win32_Process -Filter \"Name='msedge.exe'\" | Where-Object { $_.CommandLine -like '*cw_mcp_headless_*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"], capture_output=True)
    time.sleep(0.5)
    # Clean all test profiles in TEMP
    for f in os.listdir(tempfile.gettempdir()):
        if f.startswith("cw_mw_prof_"):
            shutil.rmtree(os.path.join(tempfile.gettempdir(), f), ignore_errors=True)
    # Remove leftover registry json files from killed test processes
    if os.path.isdir(PORTS_DIR):
        for f in os.listdir(PORTS_DIR):
            try: os.remove(os.path.join(PORTS_DIR, f))
            except Exception: pass

print(f"\nMULTI-WINDOW ROUTING SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
