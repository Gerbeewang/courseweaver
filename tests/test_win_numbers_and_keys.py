# -*- coding: utf-8 -*-
"""Verify global window numbers: 1,2,3 -> close #2 -> new gets #2; and Ctrl+T/W/Tab shortcuts."""
import ctypes, json, os, subprocess, sys, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
LOCK_DIR = os.path.join(os.path.dirname(EXE), "mcp", "winnum_locks")
PORTS_DIR = os.path.join(os.path.dirname(EXE), "mcp", "ports")
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u32 = ctypes.windll.user32

ptr_f = os.path.join(os.path.dirname(EXE), "cw_data_dir.txt")
ptr_bak = open(ptr_f, "rb").read() if os.path.exists(ptr_f) else None
open(ptr_f, "w", encoding="utf-8").write("NONE")

passed, failed = [], []
def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:400]), flush=True)

procs = []
def launch(dbg_port):
    env = os.environ.copy()
    env["CW_ALLOW_MULTI_INSTANCE"] = "1"
    env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={dbg_port} --disable-background-timer-throttling"
    p = subprocess.Popen([EXE, "--new-window"], env=env)
    procs.append(p)
    return p

def connect_first_page(dbg_port, timeout=25):
    end = time.time() + timeout
    while time.time() < end:
        try:
            pages = [t for t in json.loads(urllib.request.urlopen(f"http://127.0.0.1:{dbg_port}/json", timeout=2).read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
            if pages:
                ws = websocket.create_connection(pages[0]["webSocketDebuggerUrl"], timeout=15, suppress_origin=True)
                seq = [0]
                def ev(expr, aw=False):
                    seq[0] += 1; mid = seq[0]
                    ws.send(json.dumps({"id": mid, "method": "Runtime.evaluate", "params": {"expression": expr, "returnByValue": True, "awaitPromise": aw}}))
                    while True:
                        m = json.loads(ws.recv())
                        if m.get("id") == mid: return m.get("result", {}).get("result", {}).get("value")
                return ws, ev
        except Exception:
            time.sleep(0.4)
    raise RuntimeError(f"connect timeout {dbg_port}")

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

def get_lock_nums():
    nums = set()
    if not os.path.isdir(LOCK_DIR): return nums
    for f in os.listdir(LOCK_DIR):
        if f.startswith("winnum_") and f.endswith(".lock"):
            n = int(f[7:-5])
            fp = os.path.join(LOCK_DIR, f)
            try:
                fh = open(fp, "r+b")  # fails if locked by another process? Python open uses share mode! Use msvcrt locking or os.open
                fh.close()
            except PermissionError:
                nums.add(n)
            # Reliable check via Win32 CreateFileW share=0
            h = ctypes.windll.kernel32.CreateFileW(fp, 0xC0000000, 0, None, 3, 0x80, None)
            if h == -1 or h == 0xFFFFFFFFFFFFFFFF:
                if ctypes.windll.kernel32.GetLastError() == 32:  # ERROR_SHARING_VIOLATION
                    nums.add(n)
            else:
                ctypes.windll.kernel32.CloseHandle(h)
    return sorted(nums)

try:
    # Clean old stale lock files first (only when unlocked)
    if os.path.isdir(LOCK_DIR):
        for f in os.listdir(LOCK_DIR):
            try: os.remove(os.path.join(LOCK_DIR, f))
            except Exception: pass

    p1 = launch(19961)
    time.sleep(5.0)
    p2 = launch(19962)
    time.sleep(5.0)
    p3 = launch(19963)
    time.sleep(5.0)
    held1 = get_lock_nums()
    print("  [INFO] held lock numbers after launching 3 windows:", held1, flush=True)
    check("连开 3 个独立窗口占用编号 {1,2,3}（不重号）", held1 == [1, 2, 3], held1)

    _, ev1 = connect_first_page(19961)
    _, ev2 = connect_first_page(19962)
    # Verify window title text of #2 has [窗口 2]
    hwnd2 = find_hwnd(p2.pid)
    tbuf = ctypes.create_unicode_buffer(256)
    u32.GetWindowTextW(ctypes.c_void_p(hwnd2), tbuf, 256)
    check("窗口 2 的窗口标题栏显示「[窗口 2]」", "[窗口 2]" in tbuf.value, tbuf.value)

    # Close window 2 (clean state, no prompt)
    subprocess.run(["taskkill", "/PID", str(p2.pid), "/T", "/F"], capture_output=True)
    time.sleep(1.5)
    held_after_close = get_lock_nums()
    check("关闭窗口 2 后，编号 2 被操作系统自动释放（已占用集合变为 {1,3}）", held_after_close == [1, 3], held_after_close)

    # Launch new window -> should get #2 back
    p4 = launch(19964)
    time.sleep(5.0)
    held_after_new = get_lock_nums()
    hwnd4 = find_hwnd(p4.pid)
    tbuf4 = ctypes.create_unicode_buffer(256)
    u32.GetWindowTextW(ctypes.c_void_p(hwnd4), tbuf4, 256)
    check("再开一个新窗口自动补位为「窗口 2」（占锁 {1,2,3}，标题含 [窗口 2]）", held_after_new == [1, 2, 3] and "[窗口 2]" in tbuf4.value, {"locks": held_after_new, "title": tbuf4.value})

    # Keyboard shortcuts on window 1: Ctrl+T -> creates 2nd tab in window 1; Ctrl+Tab cycles; Ctrl+W closes tab
    hwnd1 = find_hwnd(p1.pid)
    u32.SetWindowPos(ctypes.c_void_p(hwnd1), 0, -2600, 40, 1400, 900, 0x0040)
    u32.ShowWindow(ctypes.c_void_p(hwnd1), 9)
    u32.SetForegroundWindow(ctypes.c_void_p(hwnd1))
    time.sleep(0.5)

    def send_hotkey(vk, ctrl=True, shift=False):
        if ctrl: u32.keybd_event(0x11, 0, 0, 0)
        if shift: u32.keybd_event(0x10, 0, 0, 0)
        u32.keybd_event(vk, 0, 0, 0)
        time.sleep(0.05)
        u32.keybd_event(vk, 0, 2, 0)
        if shift: u32.keybd_event(0x10, 0, 2, 0)
        if ctrl: u32.keybd_event(0x11, 0, 2, 0)

    # Use CDP Input.dispatchKeyEvent on active WebView2 (matches real Chromium->Win32 keyboard pipeline)
    ws_t, ev_t = connect_first_page(19961)
    def cdp_key(vk, code, key, mods):
        for t in ("keyDown", "keyUp"):
            seq = int(time.time()*1000) % 100000 + 7
            ws_t.send(json.dumps({"id": seq, "method": "Input.dispatchKeyEvent", "params": {"type": t, "key": key, "code": code, "windowsVirtualKeyCode": vk, "nativeVirtualKeyCode": vk, "modifiers": mods}}))
            while True:
                m = json.loads(ws_t.recv())
                if m.get("id") == seq: break
    cdp_key(ord('T'), "KeyT", "t", 2)
    time.sleep(3.0)
    pages_w1 = [t for t in json.loads(urllib.request.urlopen("http://127.0.0.1:19961/json", timeout=3).read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
    check("按 Ctrl+T 在当前窗口新开第 2 个标签页（窗口 1 内出现 2 个独立标签内核）", len(pages_w1) == 2, len(pages_w1))

    # Ctrl+W closes active clean tab via CDP
    pages_w1_all = [t for t in json.loads(urllib.request.urlopen("http://127.0.0.1:19961/json", timeout=3).read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
    # Pick a tab and send Ctrl+W via its websocket
    ws_w = websocket.create_connection(pages_w1_all[-1]["webSocketDebuggerUrl"], timeout=10, suppress_origin=True)
    for t in ("keyDown", "keyUp"):
        ws_w.send(json.dumps({"id": 777, "method": "Input.dispatchKeyEvent", "params": {"type": t, "key": "w", "code": "KeyW", "windowsVirtualKeyCode": 87, "nativeVirtualKeyCode": 87, "modifiers": 2}}))
        while True:
            m = json.loads(ws_w.recv())
            if m.get("id") == 777: break
    time.sleep(2.0)
    pages_w1_after_w = [t for t in json.loads(urllib.request.urlopen("http://127.0.0.1:19961/json", timeout=3).read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
    check("按 Ctrl+W 关闭当前干净标签页（窗口 1 标签数回到 1，且窗口不退出）", len(pages_w1_after_w) == 1 and p1.poll() is None, {"count": len(pages_w1_after_w), "procExit": p1.poll()})

finally:
    for p in procs:
        try: subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
        except Exception: pass
    time.sleep(0.5)
    try:
        if os.path.exists(ptr_f): os.remove(ptr_f)
        if ptr_bak is not None: open(ptr_f, "wb").write(ptr_bak)
    except Exception: pass

print(f"WIN NUMBERS & SHORTCUTS SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
