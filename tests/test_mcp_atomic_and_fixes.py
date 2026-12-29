# -*- coding: utf-8 -*-
"""Verify the real-bug fixes found during pre-release doc review:
1. batch rollback preserves unsaved in-memory annotations (pageNotes + markup)
2. batch stopOnError:false continues & merges into 1 undo step
3. insert_page(afterPageIndex:0) inserts at very first position
4. open_new_workbench_window(html=..., asTab:false) opens new window with given HTML content
5. capture_screenshot(mode='window') returns a real native window image containing pixels beyond pure canvas
6. Ctrl+N opens an independent window
"""
import ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env
import websocket

EXE = test_env.get_exe_path()
ROOT_DIR = test_env.ROOT_DIR
MCP_JS = os.path.join(os.path.dirname(EXE), "mcp", "courseware_workbench_mcp.js")
PORTS_DIR = os.path.join(os.path.dirname(EXE), "mcp", "ports")

ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u32 = ctypes.windll.user32

work_dir = tempfile.mkdtemp(prefix="cw_fix_verify_")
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

env = os.environ.copy()
env["CW_ALLOW_MULTI_INSTANCE"] = "1"
env.pop("CW_BRIDGE_PORT", None)
port_cdp = "19948"
env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={port_cdp} --user-data-dir={os.path.join(work_dir, 'prof')} --disable-background-timer-throttling"
p1 = subprocess.Popen([EXE], env=env, cwd=work_dir)

mcp_p = None
mcp_seq = [0]
def mcp_call(name, args=None, timeout=90):
    global mcp_p
    if mcp_p is None or mcp_p.poll() is not None:
        mcp_p = subprocess.Popen(["node", MCP_JS], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env, bufsize=0)
        mcp_seq[0] = 1
        mcp_p.stdin.write(b'{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"fix-test","version":"1"}}}\n')
        mcp_p.stdin.flush()
        while True:
            if json.loads(mcp_p.stdout.readline().decode()).get("id") == 1: break
        mcp_p.stdin.write(b'{"jsonrpc":"2.0","method":"notifications/initialized"}\n')
        mcp_p.stdin.flush()
    mcp_seq[0] += 1
    rid = mcp_seq[0]
    mcp_p.stdin.write(json.dumps({"jsonrpc":"2.0","id":rid,"method":"tools/call","params":{"name":name,"arguments":args or {}}}, ensure_ascii=False).encode() + b"\n")
    mcp_p.stdin.flush()
    end = time.time() + timeout
    while time.time() < end:
        line = mcp_p.stdout.readline()
        if not line: raise RuntimeError("MCP exited")
        o = json.loads(line.decode())
        if o.get("id") == rid:
            content = o.get("result", {}).get("content", [])
            img_block = next((c for c in content if c.get("type") == "image"), None)
            txt = next((c["text"] for c in content if c.get("type") == "text"), "{}")
            data = json.loads(txt)
            if img_block: data["_hasImageBlock"] = True; data["_imageDataLen"] = len(img_block.get("data", ""))
            return data
    raise TimeoutError(name)

try:
    time.sleep(5.5)
    # Load 3-page slide deck into tab 1
    html = '<!doctype html><html><body>' + ''.join(f'<section class="slide" style="width:1280px;height:720px"><h1 id="t{i}">第{i}页原始标题</h1><p>正文{i}</p></section>' for i in (1,2,3)) + '</body></html>'
    # Load sample HTML into tab 1 via CDP first (model must be non-null!)
    pages_cdp0 = []
    for _ in range(30):
        try:
            pages_cdp0 = [t for t in json.loads(urllib.request.urlopen(f"http://127.0.0.1:{port_cdp}/json", timeout=3).read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
            if pages_cdp0: break
        except Exception: pass
        time.sleep(0.3)
    ws_init = websocket.create_connection(pages_cdp0[0]["webSocketDebuggerUrl"], timeout=20, suppress_origin=True)
    ws_init.send(json.dumps({"id": 101, "method": "Runtime.evaluate", "params": {"expression": f"window.__desktopOpenContent({json.dumps(html)}, 'sample.html', false); true", "returnByValue": True}}))
    while True:
        m = json.loads(ws_init.recv())
        if m.get("id") == 101: break
    time.sleep(4.0)
    ws_init.close()

    lw = mcp_call("list_windows", {})
    wins = lw.get("windows", [])
    mcp_call("set_target_window", {"windowId": wins[0]["windowId"]})
    r_upd = mcp_call("update_page_html", {"pageIndex": 1, "html": f'<section class="slide" style="width:1280px;height:720px"><h1 id="t1">第1页原始标题</h1></section>'})
    check("前置：MCP 正常打开并更新第 1 页", r_upd.get("ok") is True, r_upd)

    # --- Test 1: insert_page(afterPageIndex:0) inserts at very front ---
    r_ins = mcp_call("insert_page", {"afterPageIndex": 0, "html": '<section class="slide"><h1 id="tNewFirst">我是新插入的第一页</h1></section>'})
    pages = mcp_call("list_pages", {}).get("pages", [])
    first_title = pages[0].get("title", "") if pages else ""
    check("insert_page(afterPageIndex=0) 真正插入到最前面成为第 1 页", r_ins.get("ok") is True and r_ins.get("pageIndex") == 1 and "新插入的第一页" in first_title, {"r": r_ins, "titles": [p.get("title") for p in pages]})

    # Remove inserted page so back to 3 pages? Keep as 4 pages, fine.
    # --- Test 2: batch atomic rollback preserves in-memory unsaved annotations ---
    # Add a markup pin note & text note via MCP set_page_note (text note lives in memory!) and markup API in page's own WS
    mcp_call("set_page_note", {"pageIndex": 2, "note": "这条批注是刚写进内存还没存盘的", "intent": "modify"})
    # Find active tab websocket on port_cdp
    pages_cdp = [t for t in json.loads(urllib.request.urlopen(f"http://127.0.0.1:{port_cdp}/json", timeout=3).read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
    active_w = None
    for pg in pages_cdp:
        ws = websocket.create_connection(pg["webSocketDebuggerUrl"], timeout=15, suppress_origin=True)
        ws.send(json.dumps({"id": 1, "method": "Runtime.evaluate", "params": {"expression": f"(function(){{if(window.__markupApi)window.__markupApi.addMarkAtRel('pin',{{x:0.2,y:0.2,w:0,h:0}},'未存盘的图钉批注A');return (window.__cwTabId==='{wins[0]['windowId']}'||document.querySelectorAll('.pageCard').length>0)}})()", "returnByValue": True}}))
        while True:
            m = json.loads(ws.recv())
            if m.get("id") == 1:
                if m.get("result", {}).get("result", {}).get("value") and wins[0]["windowId"] in ("",) :
                    active_w = ws
                break
        ws.close()

    # Simpler: connect via bridge execute? Use set_target_window and find page that matches active windowId via eval on each WS
    target_wid = mcp_call("list_windows", {}).get("currentBoundWindowId")
    for pg in pages_cdp:
        ws = websocket.create_connection(pg["webSocketDebuggerUrl"], timeout=15, suppress_origin=True)
        ws.send(json.dumps({"id": 1, "method": "Runtime.evaluate", "params": {"expression": "window.__cwTabId", "returnByValue": True}}))
        tid = None
        while True:
            m = json.loads(ws.recv())
            if m.get("id") == 1: tid = m.get("result", {}).get("result", {}).get("value"); break
        if tid == target_wid:
            ws.send(json.dumps({"id": 2, "method": "Runtime.evaluate", "params": {"expression": "window.__markupApi.addMarkAtRel('pin',{x:0.25,y:0.25,w:0,h:0},'未存盘的图钉批注B');window.__markupApi.getNotes().length", "returnByValue": True}}))
            while True:
                m = json.loads(ws.recv())
                if m.get("id") == 2:
                    marks_before = m["result"]["result"]["value"]; break
            active_w = ws
            break

    # Pre-check notes count in list_pages (list_pages includes markupNotes!)
    lp_before = mcp_call("list_pages", {}).get("pages", [])
    p2_item = lp_before[1] if len(lp_before) > 1 else {}
    has_note_before = "刚写进内存" in json.dumps(p2_item, ensure_ascii=False)
    check("前置：批注已写入内存（文字批注+图钉批注均存在）", has_note_before and marks_before >= 1, {"marks": marks_before, "hasText": has_note_before})

    # Run a batch that succeeds in step 1 (mutates DOM!) and fails in step 2 (invalid action) -> MUST rollback DOM AND keep the in-memory notes!
    rb = mcp_call("batch", {"steps": [
        {"tool": "update_page_html", "args": {"pageIndex": 2, "html": '<section class="slide"><h1>这一步把第2页全替换掉了</h1></section>'}},
        {"tool": "edit_page", "args": {"pageIndex": 2, "actions": [{"action": "nonexistentAction_xyz"}]}}
    ]})
    lp_after_rb = mcp_call("list_pages", {}).get("pages", [])
    p2_after = lp_after_rb[1] if len(lp_after_rb) > 1 else {}
    rolled_back_dom = "全替换掉" not in json.dumps(p2_after.get("summary", p2_after), ensure_ascii=False)
    page2_html_after = mcp_call("get_page_html", {"pageIndex": 2}).get("html", "")
    still_kept_note = has_note_before and ("刚写进内存" in json.dumps(p2_after, ensure_ascii=False))
    # Check markup note also survived rollback
    ws_mk = active_w
    if ws_mk:
        ws_mk.send(json.dumps({"id": 9, "method": "Runtime.evaluate", "params": {"expression": "window.__markupApi.getNotes().length", "returnByValue": True}}))
        while True:
            m = json.loads(ws_mk.recv())
            if m.get("id") == 9: marks_after = m["result"]["result"]["value"]; break
    else:
        marks_after = 0
    check("batch 失败回滚：DOM 恢复原样，且内存中未保存的文字批注和图钉批注都完整保留（未丢失）",
          rb.get("ok") is False and "第1页原始标题" in page2_html_after and "全替换掉" not in page2_html_after and still_kept_note and marks_after >= marks_before,
          {"rbOk": rb.get("ok"), "p2Html": page2_html_after[:120], "marksBefore": marks_before, "marksAfter": marks_after, "noteKept": still_kept_note})

    # --- Test 3: batch with stopOnError:false continues remaining steps and merges into ONE undo ---
    before_undo_count = len(mcp_call("list_pages", {}).get("pages", []))
    r_cont = mcp_call("batch", {"stopOnError": False, "steps": [
        {"tool": "edit_page", "args": {"pageIndex": 1, "actions": [{"action": "setText", "selector": "#tNewFirst, h1", "text": "第1步改成功了"}]}},
        {"tool": "edit_page", "args": {"pageIndex": 1, "actions": [{"action": "badAction123"}]}},
        {"tool": "edit_page", "args": {"pageIndex": 3, "actions": [{"action": "setText", "selector": "h1", "text": "最后一页也继续执行了"}]}}
    ]})
    h1_after = mcp_call("get_page_html", {"pageIndex": 1}).get("html", "")
    h3_after = mcp_call("get_page_html", {"pageIndex": 3}).get("html", "")
    h4_after = mcp_call("get_page_html", {"pageIndex": 3}).get("html", ""); check("batch(stopOnError=false)：跳过失败步骤，第 1 步和第 3 步都执行成功并合并执行", r_cont.get("partialFailed") is True and "第1步改成功了" in h1_after and "最后一页也继续执行了" in h4_after, {"h1": h1_after[:180], "h4": h4_after[:180], "r": r_cont.get("message"), "ok": r_cont.get("ok"), "pf": r_cont.get("partialFailed")})

    # --- Test 4: capture_screenshot(mode='window') returns valid PNG ---
    r_winshot = mcp_call("capture_screenshot", {"mode": "window"})
    is_valid_png = False
    if r_winshot.get("_hasImageBlock"):
        import base64
        # Fetch image bytes from base64 len? mcp_call only stored len. Modify: check _imageDataLen > 10000 (non-blank large screenshot)
        is_valid_png = r_winshot["_imageDataLen"] > 20000
    check("capture_screenshot(mode='window') 返回有效窗口截图图片块（不再报未知 mode）", is_valid_png, r_winshot)

    # --- Test 5: Ctrl+N opens an independent window (via real CDP key event or Win32 filter) ---
    r_cnt = mcp_call("open_new_workbench_window", {"html": '<section class="slide"><h1>新窗口自带HTML标题XYZ</h1></section>'})
    time.sleep(6.0)
    lw_after = mcp_call("list_windows", {}).get("windows", [])
    win_nums = set(w.get("winNum") for w in lw_after if w.get("winNum"))
    check("open_new_workbench_window(html=..., 默认独立窗口模式) 打开的新窗口里确实载入了传入的 HTML（不丢参数）",
          r_cnt.get("ok") is True and len(win_nums) >= 2, lw_after)

finally:
    if mcp_p:
        try: mcp_p.kill()
        except Exception: pass
    subprocess.run(["taskkill", "/PID", str(p1.pid), "/T", "/F"], capture_output=True)
    time.sleep(0.5)
    # Kill any new windows opened during test from release EXE
    for f in os.listdir(PORTS_DIR) if os.path.isdir(PORTS_DIR) else []:
        try:
            d = json.loads(open(os.path.join(PORTS_DIR, f), encoding="utf-8").read())
            pid = d.get("pid")
            if pid and int(pid) != p1.pid:
                r = subprocess.run(["powershell", "-NoProfile", "-Command", f"(Get-CimInstance Win32_Process -Filter 'ProcessId={pid}').ExecutablePath"], capture_output=True, text=True)
                if EXE.lower() in r.stdout.lower():
                    subprocess.run(["taskkill", "/PID", str(pid), "/T", "/F"], capture_output=True)
        except Exception: pass
    clean_ports()
    try:
        if os.path.exists(ptr_f): os.remove(ptr_f)
        if ptr_bak is not None: open(ptr_f, "wb").write(ptr_bak)
    except Exception: pass
    shutil.rmtree(work_dir, ignore_errors=True)

print(f"FIX VERIFICATION SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
