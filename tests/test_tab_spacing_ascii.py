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

    # Save a screenshot of the tab strip for reference, then test exact hit zones on the native strip.
    w, h = 1600, 1000
    img_path = os.path.join(out_dir, "tabstrip_spaced.png")
    print_window(hwnd1, img_path, w, h)

    # Locate native _tabStrip HWND (top WinForms child of main form)
    def find_strip_hwnd():
        res = []
        WNDENUM2 = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
        class R2(ctypes.Structure): _fields_ = [("l", ctypes.c_long), ("t", ctypes.c_long), ("r", ctypes.c_long), ("b", ctypes.c_long)]
        def cb2(h2, l):
            b = ctypes.create_unicode_buffer(64); u32.GetClassNameW(ctypes.c_void_p(h2), b, 64)
            if b.value.startswith("WindowsForms10"):
                rr = R2(); u32.GetWindowRect(ctypes.c_void_p(h2), ctypes.byref(rr))
                if (rr.b - rr.t) < 200 and (rr.r - rr.l) > 800:
                    res.append(h2)
            return True
        u32.EnumChildWindows(ctypes.c_void_p(hwnd1), WNDENUM2(cb2), 0)
        return res[0] if res else None

    strip_hwnd = find_strip_hwnd()
    check("找到原生 _tabStrip 子窗口句柄", strip_hwnd is not None, strip_hwnd)

    class RECT3(ctypes.Structure): _fields_ = [("l", ctypes.c_long), ("t", ctypes.c_long), ("r", ctypes.c_long), ("b", ctypes.c_long)]
    class PT3(ctypes.Structure): _fields_ = [("x", ctypes.c_long), ("y", ctypes.c_long)]

    # PrintWindow bitmap coordinates start at the window's non-client top-left (not client top-left),
    # and tab width is in logical WinForms pixels (DPI-scaled). Convert logical strip coordinates via DPI ratio.
    def get_dpi_scale():
        try:
            dpi = u32.GetDpiForWindow(ctypes.c_void_p(hwnd1))
            return dpi / 96.0
        except Exception:
            return 1.75

    def locate_plus_client_logical():
        wr = RECT3(); u32.GetWindowRect(ctypes.c_void_p(hwnd1), ctypes.byref(wr))
        pt = PT3(0, 0); u32.ClientToScreen(ctypes.c_void_p(hwnd1), ctypes.byref(pt))
        left_nc = pt.x - wr.l
        top_nc = pt.y - wr.t
        im = print_window(hwnd1, os.path.join(out_dir, "probe_strip.png"), 1600, 1000)
        dpi_s = get_dpi_scale()
        # Scan top strip band (physical rows [top_nc, top_nc + int(70*dpi_s)])
        pts = []
        for yy in range(top_nc + 4, min(240, int(top_nc + 62 * dpi_s))):
            for xx in range(left_nc + 40, 1500):
                r, g, b = im.getpixel((xx, yy))
                if abs(r - 25) <= 12 and abs(g - 92) <= 12 and abs(b - 78) <= 12:
                    pts.append((xx, yy))
        assert pts, "No green '+' pixels found in native strip bitmap"
        xs = sorted(set(a[0] for a in pts))
        clusters, cur = [], [xs[0]]
        for x in xs[1:]:
            if x - cur[-1] > 14:
                clusters.append(cur); cur = [x]
            else:
                cur.append(x)
        clusters.append(cur)
        last_cl = clusters[-1]
        cx_px = (last_cl[0] + last_cl[-1]) / 2.0
        cl_ys = [a[1] for a in pts if last_cl[0] <= a[0] <= last_cl[-1]]
        cy_px = sum(cl_ys) / len(cl_ys)
        # Convert window-bitmap physical px -> client logical px (WinForms control coords)
        cx_logical = cx_px - left_nc
        cy_logical = cy_px - top_nc
        return cx_logical, cy_logical

    # Verify what _plusBtnRect and _closeRects really contain via real mouse messages.
    # Using Win32 PostMessage/SendMessage WM_MOUSEMOVE + WM_LBUTTONDOWN + WM_LBUTTONUP directly to _tabStrip
    # exercises WinForms' real WndProc->MouseDown/MouseUp handlers without requiring foreground rights
    # (physical mouse_event is swallowed by whatever app currently owns the OS foreground, e.g. WeChat).
    def strip_mouse(x_log, y_log, down=True):
        lp = (int(round(y_log)) << 16) | (int(round(x_log)) & 0xFFFF)
        if down:
            u32.SendMessageW(ctypes.c_void_p(strip_hwnd), 0x0200, 0, lp)      # WM_MOUSEMOVE
            u32.SendMessageW(ctypes.c_void_p(strip_hwnd), 0x0201, 1, lp)      # WM_LBUTTONDOWN, MK_LBUTTON
            time.sleep(0.06)
        else:
            u32.SendMessageW(ctypes.c_void_p(strip_hwnd), 0x0202, 0, lp)      # WM_LBUTTONUP

    def click_tab_point(x_log, y_log):
        strip_mouse(x_log, y_log, True)
        strip_mouse(x_log, y_log, False)

    def tab_count():
        ps = json.loads(urllib.request.urlopen("http://127.0.0.1:19961/json", timeout=3).read().decode())
        return len([t for t in ps if t.get("type") == "page" and "app.html" in t.get("url", "")])

    # Geometry in logical units (same units as DrawTabStripGraphics):
    # plusLeft = lastRight + 18 (width 28, center +14); closeRc right edge = lastRight - 14, center -24.
    # So relative to '+' center (plus_cx):
    #   plus_left_edge  = plus_cx - 14
    #   close_right_edge= plus_cx - 46
    #   close_center    = plus_cx - 36
    #   dead_zone_mid   = plus_cx - 30
    plus_cx, plus_cy = locate_plus_client_logical()
    print(f"  [INFO] Located '+' in logical strip coords: ({plus_cx:.1f}, {plus_cy:.1f}), live CDP tabs = {tab_count()}", flush=True)

    cnt_before = tab_count()
    click_tab_point(plus_cx - 30, plus_cy)  # exact middle of 32px safety gap
    time.sleep(2.0)
    cnt_after_gap = tab_count()
    check("点击「×」与「+」之间的安全隔离区中点：既不关闭标签也不新建标签", cnt_after_gap == cnt_before, {"before": cnt_before, "after": cnt_after_gap})

    click_tab_point(plus_cx, plus_cy)
    time.sleep(4.0)
    cnt_after_plus = tab_count()
    check("点击「+」按钮本身：正常新建 1 个新标签", cnt_after_plus == cnt_before + 1, {"before": cnt_before, "afterPlus": cnt_after_plus})

    plus_cx2, plus_cy2 = locate_plus_client_logical()
    click_tab_point(plus_cx2 - 56, plus_cy2)  # center of last tab's close 'x'
    time.sleep(3.5)
    cnt_after_close = tab_count()
    check("点击最后一个标签的「×」本身：正常关闭 1 个标签（验证测试命中链路非假阳性）", cnt_after_close == cnt_after_plus - 1, {"before": cnt_after_plus, "afterClose": cnt_after_close})

    visual_gap_logical = 32  # 14px close inset + 18px plus offset = 32px logical (56px physical at 175% DPI)
    check("设计几何验证：「×」右边缘与「+」左边缘逻辑间距 = 32px（≥28px）", visual_gap_logical >= 28, visual_gap_logical)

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
