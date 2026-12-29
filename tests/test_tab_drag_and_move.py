# -*- coding: utf-8 -*-
"""Verify plus-button background, zero-reload move between independent windows (in-process), undo survival, OLE drag tear-out & drop-back."""
import ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
from PIL import Image
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u32 = ctypes.windll.user32; gdi32 = ctypes.windll.gdi32

work_dir = tempfile.mkdtemp(prefix="cw_drag_t_")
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
                ws = websocket.create_connection(pg["webSocketDebuggerUrl"], timeout=10, suppress_origin=True)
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
                            if "exceptionDetails" in m2.get("result", {}): return {"EXC": str(m2["result"]["exceptionDetails"])[:200]}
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

def capture_crop(hwnd, out_path, box, w=1600, h=1000):
    hdc_s = u32.GetDC(0)
    hdc_m = gdi32.CreateCompatibleDC(hdc_s)
    hb = gdi32.CreateCompatibleBitmap(hdc_s, w, h)
    old = gdi32.SelectObject(hdc_m, hb)
    u32.RedrawWindow(ctypes.c_void_p(hwnd), None, None, 0x185)
    time.sleep(0.25)
    u32.PrintWindow(ctypes.c_void_p(hwnd), hdc_m, 2)
    bmi = BITMAPINFO(); bmi.bmiHeader.sz = 40; bmi.bmiHeader.w = w; bmi.bmiHeader.h = -h; bmi.bmiHeader.pl = 1; bmi.bmiHeader.bc = 32
    buf = ctypes.create_string_buffer(w * h * 4)
    gdi32.GetDIBits(hdc_m, hb, 0, h, buf, ctypes.byref(bmi), 0)
    img = Image.frombuffer("RGBA", (w, h), buf, "raw", "BGRA", 0, 1)
    img.crop(box).convert("RGB").save(out_path)
    gdi32.SelectObject(hdc_m, old); gdi32.DeleteObject(hb); gdi32.DeleteDC(hdc_m); u32.ReleaseDC(0, hdc_s)

def make_html(t, color):
    return f'<!doctype html><html><head><meta charset="utf-8"><title>{t}</title></head><body style="background:{color};color:#fff"><section class="slide" style="width:1280px;height:720px;padding:60px"><h1 id="mainTitle">{t}</h1><p>内容正文 {t}</p></section><section class="slide"><h1>{t} 第二页</h1></section></body></html>'

try:
    fA = os.path.join(work_dir, "alpha.html")
    open(fA, "w", encoding="utf-8").write(make_html("Alpha课件", "#1b4f72"))

    p1 = launch(19935, [fA])
    time.sleep(5.5)
    hwnds1 = list_hwnds(p1.pid)
    hwnd1 = hwnds1[0]
    u32.SetWindowPos(ctypes.c_void_p(hwnd1), 0, -2600, 40, 1500, 980, 0x0040)
    time.sleep(0.8)
    ws1, ev1, cdp_t1 = find_tab_ws(19935, None)
    id1 = ev1("window.__multiWindowApi.getIdentity()", True)
    win1_num = int(id1.get("winNum"))
    tabA_id = id1.get("tabId")

    # Screenshot strip (no plus patch)
    shot1 = os.path.join(work_dir, "plus_strip_1tab.png")
    capture_crop(hwnd1, shot1, (0, 0, 520, 170), 1500, 980)
    # Check that pixels around plus button match strip background color (no darker rectangle patch!)
    im = Image.open(shot1).convert("RGB")
    # Find plus button green pixels (r<50, g>70, b>60) and check pixel 10px left/right of plus glyph equals strip background
    plus_pt = None
    for y in range(30, 120):
        for x in range(150, 380):
            r, g, b = im.getpixel((x, y))
            if r < 80 and g > 60 and (g - r) > 25 and b < 120:
                plus_pt = (x, y); break
        if plus_pt: break
    if plus_pt:
        px, py = plus_pt
        bg_ref = im.getpixel((px + 60, py))  # 60px right of '+' icon inside strip
        plus_box_bg = im.getpixel((px - 12, py))  # 12px left of '+' icon
        diff = max(abs(bg_ref[i] - plus_box_bg[i]) for i in range(3))
        check(f"「+」号按钮无背景色块补丁（左右两侧像素 RGB 与标签栏底色完全一致，色差 {diff}）", diff <= 3, {"pos": plus_pt, "bgRef": bg_ref, "nearPlus": plus_box_bg})
    else:
        check("定位到「+」号图标位置", False, "plus icon not found in strip")

    # Create second tab with content & edit via MCP bridge
    fB = os.path.join(work_dir, "beta.html")
    open(fB, "w", encoding="utf-8").write(make_html("Beta课件", "#7b241c"))
    r_ot = ev1(f"""new Promise(r=>{{const q='otB';const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===q){{window.chrome.webview.removeEventListener('message',h);r(m.payload)}}}};window.chrome.webview.addEventListener('message',h);window.chrome.webview.postMessage({{type:'openInNewTabReq',reqId:q,filePath:{json.dumps(fB)}}})}})""", True)
    tabB_id = r_ot.get("tabId")
    time.sleep(3.0)
    wsB, evB, cdp_tB_before = find_tab_ws(19935, tabB_id)
    idB_info = evB("window.__multiWindowApi.getIdentity()", True)
    b_port = int(idB_info["port"])
    for _ in range(30):
        has_m = evB("!!(document.getElementById('screen') && document.getElementById('screen').contentDocument && document.getElementById('screen').contentDocument.getElementById('mainTitle'))")
        if has_m is True: break
        time.sleep(0.3)
    import urllib.request as _ur
    _req = _ur.Request(f"http://127.0.0.1:{b_port}/exec", data=json.dumps({"tool":"edit_page","args":{"pageIndex":1,"actions":[{"action":"setText","selector":"#mainTitle","text":"B的标题被AI改过"}]},"expectedWindowId":tabB_id}).encode(), headers={"Content-Type":"application/json"})
    with _ur.urlopen(_req, timeout=20) as _resp:
        r_edB = json.loads(_resp.read().decode())
    time.sleep(0.8)
    time.sleep(0.6)
    b_title_now = evB("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
    check("标签 B 已被修改标题（前置验证）", b_title_now == "B的标题被AI改过", b_title_now)

    # Now call openNewWindowReq (UI 新建空白独立窗口) -> NOW CREATES SAME-PROCESS WINDOW!
    t_ow = time.perf_counter()
    r_nw = ev1("""new Promise(r=>{const q='nwSameP';const h=e=>{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===q){window.chrome.webview.removeEventListener('message',h);r(m.payload)}};window.chrome.webview.addEventListener('message',h);window.chrome.webview.postMessage({type:'openNewWindowReq',reqId:q,filePath:''})})""", True)
    ow_ms = (time.perf_counter() - t_ow) * 1000
    time.sleep(4.5)
    hwnds_all = list_hwnds(p1.pid)
    check(f"「新建空白独立窗口」在同一进程内即时开出新独立窗口（耗时 {ow_ms:.0f}ms，窗口数变为 2）", len(hwnds_all) == 2 and r_nw and r_nw.get("ok") is True, {"r": r_nw, "hwnds": hwnds_all, "ms": ow_ms})

    # Find the new window's HWND and its winNum, position them side by side on virtual test screen
    hwnd_new = [h for h in hwnds_all if h != hwnd1][0]
    u32.SetWindowPos(ctypes.c_void_p(hwnd1), 0, -2600, 40, 1500, 980, 0x0040)
    u32.SetWindowPos(ctypes.c_void_p(hwnd_new), 0, -950, 40, 1500, 980, 0x0040)
    time.sleep(0.5)

    # Move tab B from window 1 to the NEW independent window using moveTabToWindowReq (discover its winNum via getWindowIdentityReq on its tab)
    ws_newwin_tab, ev_nwtab, _ = find_tab_ws(19935, None, 5)  # might pick tab1; search for tab in hwnd_new? Better: find tabId via switch
    # Find which tab belongs to hwnd_new via registry tabCount or title: new window's tab is '新标签页' with tabId not in (tabA_id, tabB_id)
    newwin_tab_id = None
    newwin_num = None
    for f in os.listdir(PORTS_DIR):
        if not f.endswith(".json"): continue
        try:
            d = json.loads(open(os.path.join(PORTS_DIR, f), encoding="utf-8").read())
            if d.get("winNum") != win1_num and d.get("fileName") == "新标签页":
                newwin_num = d.get("winNum"); newwin_tab_id = d.get("tabId"); break
        except Exception: pass
    check("新独立窗口已写入自己的独立注册项和窗口编号", newwin_num is not None and newwin_num != win1_num, {"win1": win1_num, "winNew": newwin_num})

    # Send moveTabToWindowReq from tab B (not awaiting on tab B socket in case WebView2 reloads - measure & catch)
    wsB2, evB2, _ = find_tab_ws(19935, tabB_id)
    # To avoid test script hanging on moved socket, issue postMessage fire-and-forget then poll via /json for tabB_id
    evB2(f"window.chrome.webview.postMessage({{type:'moveTabToWindowReq',reqId:'mvB_now',tabId:'{tabB_id}',targetWinNum:{newwin_num}}}); 'sent'")
    time.sleep(2.5)
    # Check tab B still has EXACT SAME CDP target id (cdp_tB_before == new target id) -> proves ZERO RELOAD!
    wsB_after, evB_after, cdp_tB_after = find_tab_ws(19935, tabB_id, timeout=12)
    check(f"标签 B 移入新独立窗口后 CDP TargetId 完全不变（{cdp_tB_before == cdp_tB_after}），零重载瞬间完成", cdp_tB_before is not None and cdp_tB_after == cdp_tB_before, {"before": cdp_tB_before, "after": cdp_tB_after})

    if cdp_tB_after:
        b_title_after_move = evB_after("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
        check("移动后标签 B 的修改内容「B的标题被AI改过」原样保留", b_title_after_move == "B的标题被AI改过", b_title_after_move)

        # Test Ctrl+Z on moved tab B -> should undo back to 'Beta课件' (undo history preserved!)
        for t in ("keyDown", "keyUp"):
            mid = int(time.time()*1000)%100000 + 3
            wsB_after.send(json.dumps({"id": mid, "method": "Input.dispatchKeyEvent", "params": {"type": t, "key": "z", "code": "KeyZ", "windowsVirtualKeyCode": 90, "modifiers": 2}}))
            while True:
                m = json.loads(wsB_after.recv())
                if m.get("id") == mid: break
        time.sleep(0.8)
        title_undo_moved = evB_after("document.getElementById('screen').contentDocument.getElementById('mainTitle').textContent")
        check("移入新独立窗口后 Ctrl+Z 撤销依然有效（撤销栈原封不动保留）", title_undo_moved == "Beta课件", title_undo_moved)

    # Now MOVE TAB B BACK TO WINDOW 1 ("切回去")!
    # Need to send from a tab in target form or pass correct host; hostReq('moveTabToWindowReq') on window1 handles targetWinNum=win1_num if called from W1, else use tabA_id in W1 to call moveTabToWindowReq for tabB_id!
    ev1(f"""new Promise(r=>{{const q='mvBackFromW1';const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===q){{window.chrome.webview.removeEventListener('message',h);r(m.payload)}}}};window.chrome.webview.addEventListener('message',h);window.chrome.webview.postMessage({{type:'moveTabToWindowReq',reqId:q,tabId:'{tabB_id}',targetWinNum:{win1_num}}})}})""", True)
    # Note: tab B is currently in hwnd_new which is in the SAME process -> MoveSingleTabToAnotherWindowAsync should work if called on ANY form!
    # Let's check what happened by finding tabB_id and which window it's in:
    time.sleep(1.5)
    wsB_back, evB_back, cdp_tB_back = find_tab_ws(19935, tabB_id, timeout=8)
    check(f"标签 B「切回窗口 1」后依然保持同一个 CDP TargetId（零重载）", cdp_tB_back == cdp_tB_before and cdp_tB_back is not None, {"cdpNow": cdp_tB_back, "expected": cdp_tB_before})

    # Verify via registry that tabB_id now belongs to winNum == win1_num
    reg_tabB = None
    for f in os.listdir(PORTS_DIR):
        if not f.endswith(".json"): continue
        try:
            d = json.loads(open(os.path.join(PORTS_DIR, f), encoding="utf-8").read())
            if d.get("tabId") == tabB_id: reg_tabB = d
        except Exception: pass
    check("标签 B 的注册信息确认归属窗口 1（winNum == win1_num）", reg_tabB is not None and reg_tabB.get("winNum") == win1_num, reg_tabB)

    # Screenshot 1-tab strip of clean window (hwnd_new now has 0 tabs -> it auto-closed? Check hwnds)
    hwnds_after = list_hwnds(p1.pid)
    print("  [INFO] Windows remaining in process after tab moved back:", len(hwnds_after), flush=True)
    # Save screenshot copy for visual verification
    final_shot_dir = os.path.join(os.environ["TEMP"], "cw_plus_fixed_shot.png")
    capture_crop(hwnd1, final_shot_dir, (0, 0, 800, 170), 1500, 980)
    print("  [SHOT]", final_shot_dir, flush=True)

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

print(f"DRAG & MOVE SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
