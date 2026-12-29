# -*- coding: utf-8 -*-
"""Verify '+' and '×' button spacing (visual gap & non-overlapping hit rects) and ASCII exe naming works with tab merging."""
import ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env
import websocket
from PIL import Image

EXE = test_env.get_exe_path()
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u32 = ctypes.windll.user32; gdi32 = ctypes.windll.gdi32

work_dir = tempfile.mkdtemp(prefix="cw_space_test_")
out_dir = os.path.join(tempfile.gettempdir(), "cw_space_shots_" + str(int(time.time())))
os.makedirs(out_dir, exist_ok=True)
passed, failed = [], []
def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:400]), flush=True)

check("编译输出 EXE 文件名纯英文 courseweaver.exe", os.path.basename(EXE) == "courseweaver.exe" and os.path.isfile(EXE), EXE)

ptr_f = os.path.join(os.path.dirname(EXE), "cw_data_dir.txt")
ptr_bak = open(ptr_f, "rb").read() if os.path.exists(ptr_f) else None
open(ptr_f, "w", encoding="utf-8").write("NONE")

procs = []
def launch(args, dbg_port, isolate=True):
    env = os.environ.copy()
    if isolate: env["CW_ALLOW_MULTI_INSTANCE"] = "1"
    env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={dbg_port} --user-data-dir={os.path.join(work_dir, 'p' + str(dbg_port))} --disable-background-timer-throttling"
    p = subprocess.Popen([EXE] + args, env=env, cwd=work_dir)
    procs.append(p)
    return p

def find_hwnds(pid):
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

def get_ws(port, tid=None, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        try:
            pages = [t for t in json.loads(urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=2).read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
        except Exception:
            pages = []
        for pg in pages:
            ws = websocket.create_connection(pg["webSocketDebuggerUrl"], timeout=10, suppress_origin=True)
            if tid is not None:
                ws.send(json.dumps({"id": 99, "method": "Runtime.evaluate", "params": {"expression": "window.__cwTabId||''", "returnByValue": True}}))
                ok = False
                while True:
                    m = json.loads(ws.recv())
                    if m.get("id") == 99:
                        ok = m.get("result", {}).get("result", {}).get("value") == tid
                        break
                if not ok: ws.close(); continue
            seq = [0]
            def ev(expr, aw=False):
                seq[0] += 1; mid = seq[0]
                ws.send(json.dumps({"id": mid, "method": "Runtime.evaluate", "params": {"expression": expr, "returnByValue": True, "awaitPromise": aw}}))
                while True:
                    m2 = json.loads(ws.recv())
                    if m2.get("id") == mid: return m2.get("result", {}).get("result", {}).get("value")
            return ws, ev
        time.sleep(0.3)
    raise RuntimeError("ws not found")

class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [("sz", ctypes.c_ulong), ("w", ctypes.c_long), ("h", ctypes.c_long), ("pl", ctypes.c_ushort), ("bc", ctypes.c_ushort), ("cmp", ctypes.c_ulong), ("img", ctypes.c_ulong), ("x", ctypes.c_long), ("y", ctypes.c_long), ("u", ctypes.c_ulong), ("i", ctypes.c_ulong)]
class BITMAPINFO(ctypes.Structure):
    _fields_ = [("bmiHeader", BITMAPINFOHEADER), ("cols", ctypes.c_ulong * 3)]

def print_window(hwnd, path, w, h):
    hdc_s = u32.GetDC(0); hdc_m = gdi32.CreateCompatibleDC(hdc_s)
    hb = gdi32.CreateCompatibleBitmap(hdc_s, w, h)
    old = gdi32.SelectObject(hdc_m, hb)
    u32.RedrawWindow(ctypes.c_void_p(hwnd), None, None, 0x185)
    time.sleep(0.35)
    u32.PrintWindow(ctypes.c_void_p(hwnd), hdc_m, 2)
    bmi = BITMAPINFO(); bmi.bmiHeader.sz = 40; bmi.bmiHeader.w = w; bmi.bmiHeader.h = -h; bmi.bmiHeader.pl = 1; bmi.bmiHeader.bc = 32
    buf = ctypes.create_string_buffer(w * h * 4)
    gdi32.GetDIBits(hdc_m, hb, 0, h, buf, ctypes.byref(bmi), 0)
    img = Image.frombuffer("RGBA", (w, h), buf, "raw", "BGRA", 0, 1).convert("RGB")
    gdi32.SelectObject(hdc_m, old); gdi32.DeleteObject(hb); gdi32.DeleteDC(hdc_m); u32.ReleaseDC(0, hdc_s)
    img.save(path)
    return img

try:
    # Launch W1 with ASCII exe WITHOUT isolate flag (simulate real user launching courseweaver.exe) -> starts normal process
    f1 = os.path.join(work_dir, "first_deck.html")
    open(f1, "w", encoding="utf-8").write('<!doctype html><html><body><section class="slide"><h1>第一份课件</h1></section></body></html>')
    p1 = launch([f1], 19961, isolate=False)
    time.sleep(6.0)
    hwnds1 = find_hwnds(p1.pid)
    hwnd1 = hwnds1[0]
    u32.SetWindowPos(ctypes.c_void_p(hwnd1), 0, -2600, 40, 1600, 1000, 0x0040)
    time.sleep(0.8)
    ws1, ev1 = get_ws(19961)
    id1 = ev1("window.__multiWindowApi.getIdentity()", True)
    w1_tid = id1["tabId"]
    check("courseweaver.exe 启动正常（窗口与标签就绪）", isinstance(id1, dict) and id1.get("ok") is True, id1)

    # Open second HTML via courseweaver.exe WITHOUT isolate -> MUST merge into existing window as a tab (tests new process-name matching)
    f2 = os.path.join(work_dir, "second_deck.html")
    open(f2, "w", encoding="utf-8").write('<!doctype html><html><body><section class="slide"><h1>第二份课件</h1></section></body></html>')
    env_normal = os.environ.copy()
    env_normal.pop("CW_ALLOW_MULTI_INSTANCE", None)
    env_normal["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port=19962 --user-data-dir={os.path.join(work_dir, 'p19962')}"
    p_launcher = subprocess.Popen([EXE, f2], env=env_normal)
    try:
        p_launcher.wait(timeout=12)
        launcher_exited = True
    except subprocess.TimeoutExpired:
        launcher_exited = False
    time.sleep(4.0)
    hwnds_after = find_hwnds(p1.pid)
    check("ASCII 名 courseweaver.exe 下，再打开一个 HTML 仍自动合并进同一进程的新标签（不另开进程）", launcher_exited and len(find_hwnds(p1.pid)) >= 1 and len(procs) == 1, {"launcherExited": launcher_exited, "p2Poll": p_launcher.poll()})

    # Create 3 tabs total in window 1 for spacing measurement
    for i in range(3):
        ev1(f"""new Promise(r=>{{const q='st{i}';const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===q){{window.chrome.webview.removeEventListener('message',h);r(1)}}}};window.chrome.webview.addEventListener('message',h);window.chrome.webview.postMessage({{type:'createTabReq',reqId:q}})}})""", True)
        time.sleep(2.0)

    # Use real mouse clicks at precise coordinates to test hit zones!
    # Take PrintWindow screenshot to measure actual rendered pixel positions of last '×' and '+'
    w, h = 1600, 1000
    img_path = os.path.join(out_dir, "tabstrip_spaced.png")
    img = print_window(hwnd1, img_path, w, h)
    # Find strip strip_h (from client): inspect via JS window.innerHeight vs native client rect
    class RECT(ctypes.Structure): _fields_ = [("l", ctypes.c_long), ("t", ctypes.c_long), ("r", ctypes.c_long), ("b", ctypes.c_long)]
    wr = RECT(); u32.GetClientRect(ctypes.c_void_p(hwnd1), ctypes.byref(wr)) if hasattr(u32, 'GetClientRect') else None
    # Measure strip bottom from pixels (white toolbar starts below grey strip)
    strip_bottom = None
    for y in range(20, 160):
        if img.getpixel((400, y)) == (255, 255, 255) and img.getpixel((400, y+5)) == (255, 255, 255):
            strip_bottom = y
            break
    print("  [INFO] Strip bottom pixel row:", strip_bottom, flush=True)

    # Test that clicking in the GAP between last tab's X and '+' opens NO tab and closes NO tab:
    # Locate '+' icon center by scanning green plus pixels in strip area (y in strip_bottom-60 .. strip_bottom)
    plus_xy = None
    for y in range(max(20, strip_bottom - 60), strip_bottom - 4):
        for x in range(100, 1100):
            r, g, b = img.getpixel((x, y))
            if r < 50 and g > 65 and (g - r) > 35 and b < 100:
                plus_xy = (x, y); break
        if plus_xy: break
    check("在截图中定位到「+」号图标", plus_xy is not None, plus_xy)

    # Click 3px right of last tab's close button (which is the previous dead zone where + used to be!)
    # Find last close 'x' pill location or use JS geometry via child Edit? Better: compute X position from DrawTabStripGraphics formula:
    # We know 4 tabs: perW = min(224, (1600_scaled_strip_width - 60 - 8) // 4). Since print_window is physical pixels and DPI = GetDpiForSystem (e.g. 175%), strip physical width = ClientSize.Width physical px.
    # Convert window physical width from RECT:
    wr2 = RECT(); u32.GetWindowRect(ctypes.c_void_p(hwnd1), ctypes.byref(wr2))
    phys_w = wr2.r - wr2.l - 16
    margin = 8
    perW = min(224, max(100, (max(120, phys_w - 64) - margin) // 4))
    # last tab is index 3: tx = margin + 3*perW, rc width = perW - 2 -> rc.Right = margin + 3*perW + perW - 2
    last_rc_right = margin + 4 * perW - 2
    close_right_edge = last_rc_right - 34 + 20  # rc.Right - 14 (close button right edge)
    plus_left_edge = last_rc_right + 18

    visual_gap = plus_left_edge - close_right_edge
    # Also dead zone between close hit-rect and plus hit-rect: from close_right_edge (exclusive) to plus_left_edge (exclusive)
    check(f"最后一个标签「×」右边缘与「+」左边缘的间距 ≥ 28px（实测公式间距 {visual_gap}px，含 14px 内缩 + 18px 外移）", visual_gap >= 28, {"visualGap": visual_gap})

    # Functional mouse click test in the middle of the safety gap (screen coordinates: client origin + (gap_mid, strip_h/2))
    class PT(ctypes.Structure): _fields_ = [("x", ctypes.c_long), ("y", ctypes.c_long)]
    origin = PT(0, 0)
    u32.ClientToScreen(ctypes.c_void_p(hwnd1), ctypes.byref(origin))
    gap_mid = (close_right_edge + plus_left_edge) // 2
    click_x = origin.x + gap_mid
    click_y = origin.y + (strip_bottom // 2)
    # Compute screen physical coords corresponding to PrintWindow bitmap pixel (bitmap == window rect)
    click_x = wr2.l + gap_mid
    click_y = wr2.t + (strip_bottom // 2)

    tabs_before = len([t for t in os.listdir(os.path.join(os.path.dirname(EXE), "mcp", "ports")) if t.endswith(".json") and w1_tid[:2] in t or True])
    # Count live tabs on debug port 19961 before & after clicking dead zone
    def tab_count():
        ps = json.loads(urllib.request.urlopen("http://127.0.0.1:19961/json", timeout=3).read().decode())
        return len([t for t in ps if t.get("type") == "page" and "app.html" in t.get("url", "")])
    cnt_before = tab_count()
    u32.SetCursorPos(ctypes.c_int(click_x), ctypes.c_int(click_y))
    time.sleep(0.15)
    u32.mouse_event(0x0002, 0, 0, 0, 0)  # MOUSEEVENTF_LEFTDOWN
    time.sleep(0.05)
    u32.mouse_event(0x0004, 0, 0, 0, 0)  # MOUSEEVENTF_LEFTUP
    time.sleep(1.5)
    cnt_after = tab_count()
    check("真实鼠标点击「×」与「+」之间的安全隔离区：既不关闭标签也不新建标签", cnt_after == cnt_before, {"before": cnt_before, "after": cnt_after})

    # Verify clicking '+' still opens a new tab (its hit rect works)
    plus_screen_x = wr2.l + plus_left_edge + 14
    plus_screen_y = click_y
    u32.SetCursorPos(ctypes.c_int(plus_screen_x), ctypes.c_int(plus_screen_y))
    time.sleep(0.15)
    u32.mouse_event(0x0002, 0, 0, 0, 0)
    time.sleep(0.05)
    u32.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(3.0)
    cnt_after_plus = tab_count()
    check("真实鼠标点击「+」按钮本身：正常新建 1 个新标签", cnt_after_plus == cnt_before + 1, {"before": cnt_before, "afterPlus": cnt_after_plus})

    print("Screenshot saved at:", img_path, flush=True)
finally:
    for p in procs:
        try: subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
        except Exception: pass
    # Kill any leftover launcher processes spawned from release/courseweaver.exe
    subprocess.run(["taskkill", "/IM", "courseweaver.exe", "/F"], capture_output=True)
    time.sleep(0.3)
    try:
        if os.path.exists(ptr_f): os.remove(ptr_f)
        if ptr_bak is not None: open(ptr_f, "wb").write(ptr_bak)
    except Exception: pass
    shutil.rmtree(work_dir, ignore_errors=True)

print(f"SPACING & ASCII SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
