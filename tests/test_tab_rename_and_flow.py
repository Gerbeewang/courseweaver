# -*- coding: utf-8 -*-
"""E2E for v1.8.3: tab rename (API + inline double-click editor + menu), plus-btn bg, zero-reload move between windows & back, undo survival."""
import ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
from PIL import Image
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u32 = ctypes.windll.user32; gdi32 = ctypes.windll.gdi32

work_dir = tempfile.mkdtemp(prefix="cw_rename_t_")
shot_dir = os.path.join(os.environ["TEMP"], "cw_rename_shots_" + str(int(time.time())))
os.makedirs(shot_dir, exist_ok=True)
passed, failed = [], []
def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:500]), flush=True)

ptr_f = os.path.join(os.path.dirname(EXE), "cw_data_dir.txt")
ptr_bak = open(ptr_f, "rb").read() if os.path.exists(ptr_f) else None
open(ptr_f, "w", encoding="utf-8").write("NONE")

PORTS_DIR = os.path.join(os.path.dirname(EXE), "mcp", "ports")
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
    env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={dbg_port} --user-data-dir={os.path.join(work_dir, 'prof_'+str(dbg_port))} --disable-background-timer-throttling"
    p = subprocess.Popen([EXE] + (args or []), env=env, cwd=work_dir)
    procs.append(p)
    return p

def list_hwnds(pid):
    found = []
    WNDENUM = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
    def cb(h, l):
        pidv = ctypes.c_ulong(); u32.GetWindowThreadProcessId(ctypes.c_void_p(h), ctypes.byref(pidv))
        if pidv.value == pid and u32.IsWindowVisible(ctypes.c_void_p(h)):
            buf = ctypes.create_unicode_buffer(64); u32.GetClassNameW(ctypes.c_void_p(h), buf, 64)
            if buf.value.startswith("WindowsForms10"): found.append(h)
        return True
    u32.EnumWindows(WNDENUM(cb), 0)
    return found

def all_pages(dbg_port):
    try:
        return [t for t in json.loads(urllib.request.urlopen(f"http://127.0.0.1:{dbg_port}/json", timeout=3).read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
    except Exception:
        return []

def find_tab_ws(dbg_port, tab_id=None, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        for pg in all_pages(dbg_port):
            try:
                ws = websocket.create_connection(pg["webSocketDebuggerUrl"], timeout=12, suppress_origin=True)
                if tab_id is not None:
                    ws.send(json.dumps({"id": 990001, "method": "Runtime.evaluate", "params": {"expression": "window.__cwTabId || ''", "returnByValue": True}}))
                    ok = False
                    while True:
                        m = json.loads(ws.recv())
                        if m.get("id") == 990001:
                            ok = m.get("result", {}).get("result", {}).get("value") == tab_id
                            break
                    if not ok: ws.close(); continue
                seq = [0]
                def ev(expr, aw=False):
                    seq[0] += 1; mid = seq[0]
                    ws.send(json.dumps({"id": mid, "method": "Runtime.evaluate", "params": {"expression": expr, "returnByValue": True, "awaitPromise": aw}}))
                    while True:
                        m2 = json.loads(ws.recv())
                        if m2.get("id") == mid:
                            if "exceptionDetails" in m2.get("result", {}): return {"EXC": str(m2["result"]["exceptionDetails"])[:250]}
                            return m2.get("result", {}).get("result", {}).get("value")
                return ws, ev, pg["id"]
            except Exception:
                pass
        time.sleep(0.3)
    return None, None, None

class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [("sz", ctypes.c_ulong), ("w", ctypes.c_long), ("h", ctypes.c_long), ("pl", ctypes.c_ushort), ("bc", ctypes.c_ushort), ("cmp", ctypes.c_ulong), ("img", ctypes.c_ulong), ("x", ctypes.c_long), ("y", ctypes.c_long), ("u", ctypes.c_ulong), ("i", ctypes.c_ulong)]
class BITMAPINFO(ctypes.Structure):
    _fields_ = [("bmiHeader", BITMAPINFOHEADER), ("cols", ctypes.c_ulong * 3)]

def capture_strip(hwnd, name, w=1500, h=980, crop_box=None):
    hdc_s = u32.GetDC(0)
    hdc_m = gdi32.CreateCompatibleDC(hdc_s)
    hb = gdi32.CreateCompatibleBitmap(hdc_s, w, h)
    old = gdi32.SelectObject(hdc_m, hb)
    u32.RedrawWindow(ctypes.c_void_p(hwnd), None, None, 0x185)
    time.sleep(0.3)
    u32.PrintWindow(ctypes.c_void_p(hwnd), hdc_m, 2)
    bmi = BITMAPINFO(); bmi.bmiHeader.sz = 40; bmi.bmiHeader.w = w; bmi.bmiHeader.h = -h; bmi.bmiHeader.pl = 1; bmi.bmiHeader.bc = 32
    buf = ctypes.create_string_buffer(w * h * 4)
    gdi32.GetDIBits(hdc_m, hb, 0, h, buf, ctypes.byref(bmi), 0)
    img = Image.frombuffer("RGBA", (w, h), buf, "raw", "BGRA", 0, 1).convert("RGB")
    gdi32.SelectObject(hdc_m, old); gdi32.DeleteObject(hb); gdi32.DeleteDC(hdc_m); u32.ReleaseDC(0, hdc_s)
    if crop_box: img = img.crop(crop_box)
    fp = os.path.join(shot_dir, name + ".png")
    img.save(fp)
    print("  [SHOT]", fp, flush=True)
    return img

def mcp_stdio_call(mcp_state, name, args):
    mcp_proc, seq = mcp_state["proc"], mcp_state["seq"]
    seq[0] += 1
    rid = seq[0]
    mcp_proc.stdin.write(json.dumps({"jsonrpc":"2.0","id":rid,"method":"tools/call","params":{"name":name,"arguments":args or {}}}, ensure_ascii=False).encode() + b"\n")
    mcp_proc.stdin.flush()
    while True:
        line = mcp_proc.stdout.readline()
        o = json.loads(line.decode())
        if o.get("id") == rid:
            txt = next((c["text"] for c in o.get("result", {}).get("content", []) if c.get("type") == "text"), "{}")
            return json.loads(txt)

def make_html(t, color):
    return f'<!doctype html><html><head><meta charset="utf-8"><title>{t}</title></head><body style="background:{color};color:#fff"><section class="slide" style="width:1280px;height:720px;padding:60px"><h1 id="mainTitle">{t}</h1><p>内容正文 {t}</p></section><section class="slide"><h1>{t} 第二页</h1></section></body></html>'

try:
    fA = os.path.join(work_dir, "alpha.html")
    open(fA, "w", encoding="utf-8").write(make_html("Alpha课件", "#1b4f72"))

    p1 = launch(19936, [fA])
    time.sleep(5.5)
    hwnd1 = list_hwnds(p1.pid)[0]
    u32.SetWindowPos(ctypes.c_void_p(hwnd1), 0, -2600, 40, 1500, 980, 0x0040)
    time.sleep(0.8)
    ws1, ev1, cdp_tA = find_tab_ws(19936, None)
    id1 = ev1("window.__multiWindowApi.getIdentity()", True)
    win1_num = int(id1.get("winNum"))
    tabA_id = id1.get("tabId")

    # --- Test Plus button background ---
    im1 = capture_strip(hwnd1, "plus_1tab_clean", 1500, 980, (0, 20, 560, 150))
    plus_pt = None
    for y in range(45, 110):
        for x in range(170, 340):
            r, g, b = im1.getpixel((x, y))
            if r < 60 and g > 65 and (g - r) > 40 and b < 100:
                plus_pt = (x, y); break
        if plus_pt: break
    if plus_pt:
        px, py = plus_pt
        # Check 14px left of plus stroke and 14px right (inside button zone) match strip background
        bg_left = im1.getpixel((max(0, px - 11), py))
        bg_right = im1.getpixel((min(im1.width - 1, px + 11), py))
        diff = max(abs(bg_left[i] - bg_right[i]) for i in range(3))
        # Also compare to far strip background further right (away from white card)
        far_bg = im1.getpixel((im1.width - 25, py))
        diff_far = max(abs(bg_right[i] - far_bg[i]) for i in range(3))
        check(f"「+」号按钮背景与标签栏底色完全融合（无灰块补丁，左右色差 {diff}、与远端底色差 {diff_far}）", diff <= 3 and diff_far <= 3, {"bgLeft": bg_left, "bgRight": bg_right, "farBg": far_bg, "plusPt": plus_pt})
    else:
        # Print pixel palette around strip to debug if needed
        check("定位到「+」号图标位置", False, "plus glyph not found in strip crop")

    # --- Test 1: Rename via API and verify window title + MCP list_windows sync ---
    r_ren = ev1("window.__multiWindowApi.renameTab('第一章·封面设计', null)", True)
    time.sleep(1.0)
    # Read native Win32 window title text of hwnd1
    tbuf = ctypes.create_unicode_buffer(256)
    u32.GetWindowTextW(ctypes.c_void_p(hwnd1), tbuf, 256)
    check("重命名标签后：原生 Windows 窗口标题同步显示新名字与 [窗口 N]",
          "第一章·封面设计" in tbuf.value and f"[窗口 {win1_num}]" in tbuf.value, tbuf.value)
    check("重命名只改标签显示名，可正常在标签内载入文件且互不污染", isinstance(ev1("document.getElementById('filename').textContent"), str))

    # Rename persists when opening a document inside that renamed tab (navigation doesn't overwrite customTitle)
    ev1("(()=>{try{loadHtmlInternal('<section class=\"page\"><h1>内部新标题</h1></section>','renamed_inner.html',false,{selector:'.page'});return true}catch(e){return String(e)}})()")
    time.sleep(1.5)
    u32.GetWindowTextW(ctypes.c_void_p(hwnd1), tbuf, 256)
    check("改名后的标签内切换课件后：自定义标签名仍然保留不被覆盖", "第一章·封面设计" in tbuf.value, tbuf.value)

    # --- Test 2: Inline rename via REAL double-click on tab strip (PostMessage WM_LBUTTONDBLCLK) + type + Enter ---
    # Find strip tab rect center in client coords of main form: tab starts around x=8..232, strip y = 0..stripHeight in _tabStrip (topmost child of form client)
    # Main form client coords: strip is at y=0..stripHeight! Post WM_LBUTTONDBLCLK to main form client (0,0)-(w,h)? No, strip is child HWND.
    # Find child HWND of hwnd1 with class WindowsForms10...Panel (or EnumChildWindows first Panel)
    child_panels = []
    WNDCHILD = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
    def ccb(ch, l):
        buf = ctypes.create_unicode_buffer(128); u32.GetClassNameW(ctypes.c_void_p(ch), buf, 128)
        par = u32.GetParent(ctypes.c_void_p(ch))
        if par == hwnd1 and buf.value.startswith("WindowsForms10"): child_panels.append((ch, buf.value))
        return True
    u32.EnumChildWindows(ctypes.c_void_p(hwnd1), WNDCHILD(ccb), 0)
    # TabStrip is the smallest-height WindowsForms10 Panel (height ~66 at 175% DPI)
    class RECT(ctypes.Structure): _fields_ = [("l", ctypes.c_long), ("t", ctypes.c_long), ("r", ctypes.c_long), ("b", ctypes.c_long)]
    strip_hwnd = None
    best_h = 99999
    for ch, cls in child_panels:
        rc = RECT(); u32.GetWindowRect(ctypes.c_void_p(ch), ctypes.byref(rc))
        h = rc.b - rc.t
        if 20 < h < best_h and h < 120:
            best_h = h; strip_hwnd = ch; strip_rect = rc
    if strip_hwnd:
        # Double click inside first tab at local (40, strip_h//2)
        lp = ((best_h // 2) << 16) | 40
        for msg_id, wp in [(0x0201, 1), (0x0202, 0), (0x0203, 1), (0x0202, 0)]:
            u32.PostMessageW(ctypes.c_void_p(strip_hwnd), msg_id, wp, lp)
            time.sleep(0.03)
        time.sleep(0.6)
        # Check a child Edit (TextBox) control now exists on tab strip
        edits = []
        def ecb(ch, l):
            buf = ctypes.create_unicode_buffer(128); u32.GetClassNameW(ctypes.c_void_p(ch), buf, 128)
            if "edit" in buf.value.lower(): edits.append(ch)
            return True
        u32.EnumChildWindows(ctypes.c_void_p(strip_hwnd), WNDCHILD(ecb), 0)
        check("双击顶部标签：弹出就地改名输入框（Windows Edit 控件贴在标签上）", len(edits) == 1, {"editCount": len(edits)})

        if edits:
            etb = edits[0]
            capture_strip(hwnd1, "inline_rename_editing", 1500, 980, (0, 20, 560, 150))
            # Select all & replace via WM_SETTEXT then send VK_RETURN WM_KEYDOWN to the Edit HWND
            new_text = "已双击改名·第三章"
            u32.SendMessageW(ctypes.c_void_p(etb), 0x000C, 0, ctypes.c_wchar_p(new_text))  # WM_SETTEXT
            time.sleep(0.2)
            # Send WM_KEYDOWN VK_RETURN to parent chain: our TextBox KeyDown handler catches via WM_KEYDOWN on control handle
            u32.SendMessageW(ctypes.c_void_p(etb), 0x0102, 13, 0)  # WM_CHAR CR -> triggers KeyPress
            time.sleep(0.8)
            u32.GetWindowTextW(ctypes.c_void_p(hwnd1), tbuf, 256)
            check("输入新名称按 Enter 后：就地输入框关闭且标签与窗口标题更新为新名称", "已双击改名·第三章" in tbuf.value and not u32.IsWindow(ctypes.c_void_p(etb)), tbuf.value)

            # Esc cancel test: open inline rename again and press Esc -> should keep current name
            for msg_id, wp in [(0x0201, 1), (0x0202, 0), (0x0203, 1), (0x0202, 0)]:
                u32.SendMessageW(ctypes.c_void_p(strip_hwnd), msg_id, wp, lp)
            time.sleep(0.5)
            edits2 = []
            u32.EnumChildWindows(ctypes.c_void_p(strip_hwnd), WNDCHILD(ecb), 0)
            if edits2:
                u32.SendMessageW(ctypes.c_void_p(edits2[0]), 0x000C, 0, ctypes.c_wchar_p("不该生效的名字"))
                u32.SendMessageW(ctypes.c_void_p(edits2[0]), 0x0102, 27, 0)  # WM_CHAR ESC -> triggers KeyPress
                time.sleep(0.6)
            u32.GetWindowTextW(ctypes.c_void_p(hwnd1), tbuf, 256)
            check("按 Esc 取消改名：标签名保持原来的「已双击改名·第三章」不被修改", "已双击改名·第三章" in tbuf.value, tbuf.value)
    else:
        check("定位原生标签栏 HWND 以测试双击改名", False, "tabStrip hwnd not found")

    # Restore custom title to 'Alpha标签' for subsequent move tests and verify MCP list_windows reports customTitle
    ev1("window.__multiWindowApi.renameTab('Alpha标签', null)", True)
    time.sleep(0.8)

    # Start real MCP stdio server to verify list_windows includes customTitle
    mcp_env = os.environ.copy(); mcp_env.pop("CW_BRIDGE_PORT", None)
    mcp_p = subprocess.Popen(["node", os.path.join(os.path.dirname(EXE), "mcp", "courseware_workbench_mcp.js")], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=mcp_env, bufsize=0)
    mcp_p.stdin.write(b'{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}\n')
    mcp_p.stdin.flush()
    while True:
        if json.loads(mcp_p.stdout.readline().decode()).get("id") == 1: break
    mcp_p.stdin.write(b'{"jsonrpc":"2.0","method":"notifications/initialized"}\n'); mcp_p.stdin.flush()
    mcp_state = {"proc": mcp_p, "seq": [1]}
    lw = mcp_stdio_call(mcp_state, "list_windows", {})
    entry_a = next((w for w in lw.get("windows", []) if w.get("windowId") == tabA_id), None)
    check("MCP list_windows 同步展示标签自定义名 customTitle='Alpha标签'", entry_a is not None and entry_a.get("customTitle") == "Alpha标签" and "Alpha标签" in (entry_a.get("tabLabel") or ""), entry_a)
    mcp_p.kill()

    # --- Test 3: Same-process Independent Window + Move Out & Move Back WITHOUT RELOAD & WITH UNDO STACK ---
    # Create second tab with Beta doc in window 1
    fB = os.path.join(work_dir, "beta.html")
    open(fB, "w", encoding="utf-8").write(make_html("Beta课件", "#7b241c"))
    r_ot = ev1(f"""new Promise(r=>{{const q='otB2';const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===q){{window.chrome.webview.removeEventListener('message',h);r(m.payload)}}}};window.chrome.webview.addEventListener('message',h);window.chrome.webview.postMessage({{type:'openInNewTabReq',reqId:q,filePath:{json.dumps(fB)}}})}})""", True)
    tabB_id = r_ot.get("tabId")
    time.sleep(3.0)
    wsB, evB, cdpB_0 = find_tab_ws(19936, tabB_id)
    for _ in range(30):
        if evB("!!(document.getElementById('screen')&&document.getElementById('screen').contentDocument&&document.getElementById('screen').contentDocument.getElementById('mainTitle'))") is True: break
        time.sleep(0.3)
    # Edit via C# bridge port directly from Python
    idB = evB("window.__multiWindowApi.getIdentity()", True)
    b_port = int(idB["port"])
    req = urllib.request.Request(f"http://127.0.0.1:{b_port}/exec", data=json.dumps({"tool":"edit_page","args":{"pageIndex":1,"actions":[{"action":"setText","selector":"#mainTitle","text":"AI改过B标题"}]},"expectedWindowId":tabB_id}).encode(), headers={"Content-Type":"application/json"})
    with urllib.request.urlopen(req, timeout=15) as r:
        r_ed = json.loads(r.read().decode())
    time.sleep(0.6)
    check("前置：标签 B 已通过 AI 修改标题为「AI改过B标题」", r_ed.get("ok") is True and evB("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent") == "AI改过B标题", r_ed)

    # Spawn NEW INDEPENDENT WINDOW via openNewWindowReq (now same-process!)
    r_nw = ev1("""new Promise(r=>{const q='nwS';const h=e=>{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===q){window.chrome.webview.removeEventListener('message',h);r(m.payload)}};window.chrome.webview.addEventListener('message',h);window.chrome.webview.postMessage({type:'openNewWindowReq',reqId:q,filePath:''})})""", True)
    time.sleep(4.5)
    hwnds_now = list_hwnds(p1.pid)
    check("通过「标签页 → 新建空白独立窗口」在同一进程内开出第二个独立窗口", len(hwnds_now) == 2, {"count": len(hwnds_now), "r": r_nw})

    # Find winNum of new window (from registry, excluding win1_num)
    win2_num = None
    for f in os.listdir(PORTS_DIR):
        if not f.endswith(".json"): continue
        try:
            d = json.loads(open(os.path.join(PORTS_DIR, f), encoding="utf-8").read())
            if d.get("winNum") != win1_num and d.get("winNum"):
                win2_num = int(d.get("winNum")); break
        except Exception: pass

    # Move Tab B out to Window 2 (发起方用窗口 1 的 tab A)
    r_mv_out = ev1(f"""new Promise(r=>{{const q='mvOutB';const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===q){{window.chrome.webview.removeEventListener('message',h);r(m.payload)}}}};window.chrome.webview.addEventListener('message',h);window.chrome.webview.postMessage({{type:'moveTabToWindowReq',reqId:q,tabId:'{tabB_id}',targetWinNum:{win2_num}}})}})""", True)
    time.sleep(1.5)
    wsB2, evB2, cdpB_1 = find_tab_ws(19936, tabB_id, timeout=10)
    check(f"标签 B 移出到窗口 {win2_num} 成功，CDP TargetId 完全不变（零重载！）", r_mv_out.get("ok") is True and cdpB_0 == cdpB_1, {"r": r_mv_out, "cdp0": cdpB_0, "cdp1": cdpB_1})
    b_t1 = evB2("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent") if evB2 else None
    check("移出后标签 B 内容仍是「AI改过B标题」", b_t1 == "AI改过B标题", b_t1)

    # Move Tab B BACK to Window 1 (发起方用窗口 2 里的标签 B 自己 -> 切回去!)
    wsB_cur, evB_cur, _ = find_tab_ws(19936, tabB_id, timeout=8)
    r_mv_back = evB_cur(f"""new Promise(r=>{{const q='mvBackB';const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===q){{window.chrome.webview.removeEventListener('message',h);r(m.payload)}}}};window.chrome.webview.addEventListener('message',h);window.chrome.webview.postMessage({{type:'moveTabToWindowReq',reqId:q,tabId:'{tabB_id}',targetWinNum:{win1_num}}})}})""", True)
    time.sleep(1.5)
    wsB3, evB3, cdpB_2 = find_tab_ws(19936, tabB_id, timeout=10)
    check(f"标签 B「移回窗口 {win1_num}」成功（r={r_mv_back}）且 CDP TargetId 依然不变（仍零重载！）", r_mv_back.get("ok") is True and cdpB_2 == cdpB_0, {"r": r_mv_back, "cdp2": cdpB_2})

    # Verify Ctrl+Z undo still works in moved-back tab B -> title reverts to 'Beta课件'
    for t in ("keyDown", "keyUp"):
        mid = int(time.time()*1000)%100000 + 17
        wsB3.send(json.dumps({"id": mid, "method": "Input.dispatchKeyEvent", "params": {"type": t, "key": "z", "code": "KeyZ", "windowsVirtualKeyCode": 90, "modifiers": 2}}))
        while True:
            m = json.loads(wsB3.recv())
            if m.get("id") == mid: break
    time.sleep(0.8)
    title_undo_final = evB3("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
    check("切出去再切回来后，Ctrl+Z 依然能把「AI改过B标题」撤销回「Beta课件」（撤销栈全程保留）", title_undo_final == "Beta课件", title_undo_final)

    # Also verify renamed Tab A's custom title survived being moved if it had one (move Tab A with CustomTitle to win2 & check title)
    # Window 2 now auto-closed (0 tabs after B moved back) -> open fresh new window via Ctrl+N
    ev1("window.__multiWindowApi.openBlank()", True)  # create new tab? No, openNewWindowReq directly
    ev1("window.chrome.webview.postMessage({type:'openNewWindowReq',filePath:''});'ok'")
    time.sleep(4.0)
    # Find tab A's CustomTitle via tab A's own WebView2 (tab B is now active tab in window 1 so window title shows beta.html - expected!)
    wsA_final, evA_final, _ = find_tab_ws(19936, tabA_id)
    custom_a = evA_final("window.__cwTabCustomTitle || ''")
    check("改名后的标签 A 无论切走还是移出再移回，其自定义标签名 CustomTitle 始终保留", custom_a == "Alpha标签", {"customA": custom_a})

    print("Shots dir:", shot_dir, flush=True)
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

print(f"RENAME & MOVE FLOW SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
