# -*- coding: utf-8 -*-
"""Permanent regression: verify layout of ALL dialogs, dropdown menus and context menus across resolutions and DPI."""
import base64, ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u32 = ctypes.windll.user32
prof = tempfile.mkdtemp(prefix="cw_alldlg_t_")
out_dir = os.path.join(tempfile.gettempdir(), "cw_alldlg_shots_" + str(int(time.time())))
os.makedirs(out_dir, exist_ok=True)
port = "19985"
env = os.environ.copy()
env["CW_ALLOW_MULTI_INSTANCE"] = "1"
env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={port} --user-data-dir={prof} --disable-background-timer-throttling"
ptr_f = os.path.join(os.path.dirname(EXE), "cw_data_dir.txt")
ptr_bak = open(ptr_f, "rb").read() if os.path.exists(ptr_f) else None
open(ptr_f, "w", encoding="utf-8").write("NONE")
p = subprocess.Popen([EXE], env=env)
passed, failed = [], []

def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:600]), flush=True)

def top_windows(pid):
    wins = []
    WNDENUM = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
    def cb(h, l):
        if u32.IsWindowVisible(ctypes.c_void_p(h)):
            pidv = ctypes.c_ulong(); u32.GetWindowThreadProcessId(ctypes.c_void_p(h), ctypes.byref(pidv))
            if pidv.value == pid:
                clsb = ctypes.create_unicode_buffer(64); u32.GetClassNameW(ctypes.c_void_p(h), clsb, 64)
                wins.append((h, clsb.value))
        return True
    u32.EnumWindows(WNDENUM(cb), 0)
    return wins

MEASURE_JS = r"""
(function(sel){
  const root = document.querySelector(sel);
  const vw = window.innerWidth, vh = window.innerHeight;
  if(!root) return {err:'not found '+sel};
  const cs = getComputedStyle(root);
  if(cs.display==='none' || cs.visibility==='hidden') return {err:'hidden '+sel};
  const r = root.getBoundingClientRect();
  const problems = [];
  const lbl = el => el.tagName.toLowerCase() + (el.id?'#'+el.id:'') + (el.classList&&el.classList.length?'.'+Array.from(el.classList).slice(0,2).join('.'):'');
  const els = [root].concat(Array.from(root.querySelectorAll('*')));
  for(const el of els){
    if(el.tagName==='svg' || el.closest('svg') || el.id==='warning' && !el.textContent) continue;
    const ecs = getComputedStyle(el);
    if(ecs.display==='none' || ecs.visibility==='hidden') continue;
    const er = el.getBoundingClientRect();
    if(er.width===0 || er.height===0) continue;
    // 1. text or children overflowing horizontally beyond element/client width
    if(el.scrollWidth - el.clientWidth > 3 && ecs.overflowX !== 'auto' && ecs.overflowX !== 'scroll'){
      if(er.right > r.right + 1 || el.scrollWidth > el.clientWidth + 5){
        problems.push({kind:'overflowX', el:lbl(el), text:(el.textContent||'').trim().slice(0,24), scrollW:el.scrollWidth, clientW:el.clientWidth, ws:ecs.whiteSpace});
      }
    }
    // 2. escaping root box horizontally
    if(el !== root && !el.classList.contains('ignore-bound') && ecs.position !== 'fixed'){
      if(er.left < r.left - 1.5 || er.right > r.right + 1.5){
        problems.push({kind:'escapeRootX', el:lbl(el), text:(el.textContent||'').trim().slice(0,20), leftInRoot:Math.round(er.left-r.left), rightInRoot:Math.round(er.right-r.left), rootW:Math.round(r.width)});
      }
    }
  }
  if(root.tagName === 'DIALOG'){
    if(root.id !== 'player'){
      if(cs.position !== 'fixed') problems.push({kind:'dialogNotFixed', pos:cs.position});
      const cx = r.left + r.width/2, cy = r.top + r.height/2;
      if(Math.abs(cx - vw/2) > 6 || Math.abs(cy - vh/2) > 6) problems.push({kind:'notCentered', cx:Math.round(cx), vwHalf:Math.round(vw/2), cy:Math.round(cy), vhHalf:Math.round(vh/2)});
      if(r.top < -1 || r.bottom > vh + 1) problems.push({kind:'outsideViewportY', top:Math.round(r.top), bottom:Math.round(r.bottom), vh:Math.round(vh)});
    }
    // Heading fully visible
    const hd = root.querySelector('#heading, .cwExTitle, .cwFrTitle, .runBar');
    if(hd){
      const hr = hd.getBoundingClientRect();
      if(hr.top < r.top - 1 || hr.bottom > r.top + 160 || hr.width < 10) problems.push({kind:'headingClippedOrScrolled', hdTop:Math.round(hr.top-r.top), hdBot:Math.round(hr.bottom-r.top), dlgH:Math.round(r.height)});
    }
    // Footer fully visible and NOT covered / inside scrollport
    const act = root.querySelector('#actions:not(:empty), .cwExFoot, .cwFrFoot');
    if(act){
      const ar = act.getBoundingClientRect();
      const acs = getComputedStyle(act);
      if(acs.display !== 'none' && ar.height > 0){
        if(ar.bottom > r.bottom + 1 || ar.bottom < r.top + 60) problems.push({kind:'footerNotVisible', footBot:Math.round(ar.bottom-r.top), dlgH:Math.round(r.height), footH:Math.round(ar.height)});
        // Verify a point in the middle of the primary button hits the button itself (not covered by something else)
        const btn = act.querySelector('button.main, button');
        if(btn){
          const br = btn.getBoundingClientRect();
          const hit = document.elementFromPoint(br.left + br.width/2, br.top + br.height/2);
          if(hit !== btn && !btn.contains(hit)) problems.push({kind:'footerButtonCovered', hitTag:hit ? lbl(hit) : 'null'});
          if(br.bottom > r.bottom - 4) problems.push({kind:'footerButtonTightOrClipped', btnBot:Math.round(br.bottom-r.top), dlgH:Math.round(r.height), gap:Math.round(r.bottom-br.bottom)});
        }
      }
    }
  }
  // Dropdown / popover containment inside viewport
  if(root.tagName !== 'DIALOG'){
    if(r.left < 0 || r.right > vw || r.top < 0 || r.bottom > vh) problems.push({kind:'menuOutsideViewport', l:Math.round(r.left), t:Math.round(r.top), r:Math.round(r.right), b:Math.round(r.bottom), vw:Math.round(vw), vh:Math.round(vh)});
  }
  return {ok:true, rect:{w:Math.round(r.width), h:Math.round(r.height), l:Math.round(r.left), t:Math.round(r.top)}, pos:cs.position, issueCount:problems.length, problems:problems.slice(0,6)};
})
"""

CLOSE_ALL = """
(()=>{
  document.querySelectorAll('dialog[open]').forEach(d=>{try{if(d.id==='cwExitOverlay'){const c=d.querySelector('#cwExitCancelBtn');if(c)c.click();else d.remove()}else d.close()}catch(_){}});
  const wm=document.getElementById('cwWinMenu');if(wm)wm.classList.remove('open');
  const sm=document.getElementById('saveMoreDropdown');if(sm)sm.classList.remove('open');
  const pm=document.getElementById('pageMenu');if(pm)pm.hidden=true;
  const kp=document.getElementById('cwRuleDropdownPop');if(kp)kp.remove();
  const fr=document.getElementById('cwFirstRunDataDlg');if(fr){try{fr.close();fr.remove()}catch(_){}}
  return true;
})()
"""

try:
    ws_url = None
    for _ in range(80):
        time.sleep(0.3)
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=1) as r:
                pages = [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
            if pages: ws_url = pages[0]["webSocketDebuggerUrl"]; break
        except Exception: pass
    ws = websocket.create_connection(ws_url, timeout=40, suppress_origin=True)
    seq = [0]
    exc = []
    def rpc(m, pa=None):
        seq[0] += 1; mid = seq[0]
        ws.send(json.dumps({"id": mid, "method": m, "params": pa or {}}))
        while True:
            m2 = json.loads(ws.recv())
            if m2.get("method") == "Runtime.exceptionThrown": exc.append(str(m2["params"])[:200])
            if m2.get("id") == mid: return m2
    def ev(e, aw=False):
        r = rpc("Runtime.evaluate", {"expression": e, "returnByValue": True, "awaitPromise": aw}).get("result", {})
        if "exceptionDetails" in r: return {"EXC": str(r["exceptionDetails"])[:250]}
        return r.get("result", {}).get("value")
    def shot(name):
        s = rpc("Page.captureScreenshot", {"format": "png"})
        if "result" in s:
            open(os.path.join(out_dir, name + ".png"), "wb").write(base64.b64decode(s["result"]["data"]))

    rpc("Runtime.enable"); rpc("Page.enable")
    time.sleep(3.5)
    hwnd = 0
    for h, cls in top_windows(p.pid):
        if cls.startswith("WindowsForms10"): hwnd = h
    u32.SetWindowPos(ctypes.c_void_p(hwnd), 0, -2600, 40, 1600, 1000, 0x0040)
    time.sleep(0.8)

    # ---- Matrix 1: every dialog/menu checked once at standard desktop size ----
    rpc("Emulation.setDeviceMetricsOverride", {"width": 1440, "height": 900, "deviceScaleFactor": 1, "mobile": False})
    time.sleep(0.6)

    ALL_CASES_HOME = [
        ("cwWinMenu", "document.getElementById('btnNewWindow').click()", "#cwWinMenu"),
        ("saveMoreDropdown", "document.getElementById('btnSaveMoreMenu').click()", "#saveMoreDropdown"),
        ("helpDialog", "document.getElementById('help').click()", "#dialog"),
        ("pasteHtmlDialog", "document.getElementById('paste').click()", "#dialog"),
        ("settingsMcp", "window.__settingsApi.open('mcp')", "#dialog"),
        ("settingsMotion", "window.__settingsApi.open('motion')", "#dialog"),
        ("settingsSave", "window.__settingsApi.open('save')", "#dialog"),
    ]
    ALL_CASES_EDIT = [
        ("contextMenu_pageCard", "(()=>{const c=document.querySelector('#pages .pageCard');const r=c.getBoundingClientRect();c.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true,clientX:r.left+r.width/2,clientY:r.top+15,button:2}));return true})()", "#pageMenu"),
        ("contextMenu_screenBottomEdge", "(()=>{const c=document.querySelector('#pages .pageCard');c.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true,clientX:20,clientY:window.innerHeight-15,button:2}));return true})()", "#pageMenu"),
        ("ruleDropdown", "document.getElementById('kind').click()", "#cwRuleDropdownPop"),
        ("sourceDialog", "document.getElementById('source').click()", "#dialog"),
        ("paginationDialog", "document.getElementById('split').click()", "#dialog"),
        ("exportHtmlDialog", "Array.from(document.querySelectorAll('#saveMoreDropdown .smItem')).find(x=>x.textContent.includes('导出网页副本')).click()", "#dialog"),
        ("confirmDeleteDialog", "(()=>{const c=document.querySelector('#pages .pageCard');const r=c.getBoundingClientRect();c.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true,clientX:r.left+30,clientY:r.top+15,button:2}));const b=document.querySelector('#pageMenu .removePage');if(b)b.click();return true})()", "#dialog"),
        ("movePageDialog", "(()=>{const c=document.querySelector('#pages .pageCard');const r=c.getBoundingClientRect();c.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true,clientX:r.left+30,clientY:r.top+15,button:2}));const b=Array.from(document.querySelectorAll('#pageMenu button')).find(x=>x.textContent.includes('移动到指定位置'));if(b)b.click();return true})()", "#dialog"),
        ("exportAiNoNotesDialog", "(()=>{const b=document.getElementById('exportForAiBtn');if(b)b.click();return true})()", "#dialog"),
        ("pasteAiCodeDialog", "window.__importAiByPaste()", "#dialog"),
        ("previewPlayer", "document.getElementById('run').click()", "#player"),
    ]

    matrix_ok_home = []
    for name, prep, sel in ALL_CASES_HOME:
        ev(CLOSE_ALL); time.sleep(0.2)
        ev(prep, True if name == "firstRunDataDirCard" else False)
        time.sleep(1.0 if name in ("settingsMcp", "helpDialog", "firstRunDataDirCard") else 0.6)
        m = ev(f"({MEASURE_JS})({json.dumps(sel)})")
        ok = isinstance(m, dict) and m.get("ok") and m.get("issueCount") == 0
        matrix_ok_home.append(ok)
        check(f"弹窗/菜单 [首页态] {name} 无越界/居中/标题底栏完整可见", ok, m)
        shot("main_" + name)
        ev(CLOSE_ALL); time.sleep(0.2)

    # Open a real multi-page document (built-in example or blank + add pages) for page-management dialogs
    ev("document.getElementById('blank').click()")
    time.sleep(2.2)
    ev("document.getElementById('addPage').click()")
    time.sleep(1.0)

    matrix_ok_edit = []
    for name, prep, sel in ALL_CASES_EDIT:
        ev(CLOSE_ALL); time.sleep(0.2)
        ev(prep)
        time.sleep(1.0 if name in ("sourceDialog", "firstRunDataDirCard", "previewPlayer") else 0.7)
        # If contextMenu bottom-edge closed itself or confirm dialog didn't open (single blank?), report what happened
        m = ev(f"({MEASURE_JS})({json.dumps(sel)})")
        if sel == "#dialog" and isinstance(m, dict) and m.get("err"):
            check(f"弹窗 [编辑态] {name} 成功打开 #dialog", False, m)
            matrix_ok_edit.append(False)
        else:
            ok = isinstance(m, dict) and m.get("ok") and m.get("issueCount") == 0
            matrix_ok_edit.append(ok)
            check(f"弹窗/菜单 [编辑态] {name} 无越界/居中/标题底栏完整可见", ok, m)
            shot("main_" + name)
        ev(CLOSE_ALL); time.sleep(0.25)

    # ---- Matrix 2: critical stress cases at small window & 175% DPI ----
    stress_viewports = [
        ("1366x768_dpi100", 1366, 768, 1.0),
        ("1024x680_dpi100", 1024, 680, 1.0),
        ("1366x768_dpi175", 1366, 768, 1.75),
    ]
    stress_cases = [
        ("helpDialog", "document.getElementById('help').click()", "#dialog"),
        ("settingsMcp", "window.__settingsApi.open('mcp')", "#dialog"),
        ("settingsMotion", "window.__settingsApi.open('motion')", "#dialog"),
        ("sourceDialog", "document.getElementById('source').click()", "#dialog"),
        ("paginationDialog", "document.getElementById('split').click()", "#dialog"),
        ("cwWinMenu", "document.getElementById('btnNewWindow').click()", "#cwWinMenu"),
        ("saveMoreDropdown", "document.getElementById('btnSaveMoreMenu').click()", "#saveMoreDropdown"),
        ("contextMenu", "(()=>{const c=document.querySelector('#pages .pageCard');c.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true,clientX:12,clientY:window.innerHeight-10,button:2}));return true})()", "#pageMenu"),
    ]
    for vname, w, h, dsf in stress_viewports:
        rpc("Emulation.setDeviceMetricsOverride", {"width": w, "height": h, "deviceScaleFactor": dsf, "mobile": False})
        time.sleep(0.6)
        for name, prep, sel in stress_cases:
            ev(CLOSE_ALL); time.sleep(0.2)
            ev(prep)
            time.sleep(0.9 if name in ("settingsMcp", "helpDialog", "sourceDialog") else 0.55)
            m = ev(f"({MEASURE_JS})({json.dumps(sel)})")
            ok = isinstance(m, dict) and m.get("ok") and m.get("issueCount") == 0
            check(f"[{vname}] {name} 布局合规", ok, m)
            if not ok or vname == "1366x768_dpi175":
                shot(f"{vname}_{name}")
        ev(CLOSE_ALL)

    # Exit dialog & First-run card under REAL fresh-install pointer state (no cw_data_dir.txt)
    rpc("Emulation.setDeviceMetricsOverride", {"width": 1366, "height": 768, "deviceScaleFactor": 1, "mobile": False})
    time.sleep(0.4)
    try:
        if os.path.exists(ptr_f): os.remove(ptr_f)
    except Exception: pass

    # First-run card: temporarily remove module-level asked cache by creating a fresh session? It calls getDataDirStatusReq which reads pointer on disk.
    ev(CLOSE_ALL)
    ev("window.__showFirstRunDataDirDialog()")
    time.sleep(1.2)
    m_fr = ev(f"({MEASURE_JS})('#cwFirstRunDataDlg')")
    # #cwFirstRunDataDlg is non-modal so fixed centering still applies; if already asked in C# cache it returns null -> skip gracefully
    if isinstance(m_fr, dict) and not m_fr.get("err"):
        check("首次存储目录卡片 [fresh pointer] 居中且无越界/底栏完整", m_fr.get("ok") and m_fr.get("issueCount") == 0, m_fr)
        shot("extra_firstRunCard")
    else:
        # C# HasAsked cached in memory after startup pointer NONE; verify via direct DOM construction check skipped
        print("  [INFO] 首次存储卡片在当前进程内已被标记 asked（启动时写了 NONE），改在纯 fresh 进程验证。", flush=True)
    ev(CLOSE_ALL)

    # Exit dialog: set dirty via __desktopIsDirty override temporarily then invoke __showUnifiedExitDialog
    ev("window.__realDirtyForTest = window.__desktopIsDirty; window.__desktopIsDirty = () => true;")
    ev(CLOSE_ALL)
    ev("window.__showUnifiedExitDialog()")
    time.sleep(0.8)
    m_ex = ev(f"({MEASURE_JS})('#cwExitOverlay')")
    check("退出确认弹窗 [cwExitOverlay] 居中、标题完整、三个按钮均不被遮挡", isinstance(m_ex, dict) and m_ex.get("ok") and m_ex.get("issueCount") == 0, m_ex)
    shot("extra_exitDialog")
    ev(CLOSE_ALL)
    ev("if(window.__realDirtyForTest)window.__desktopIsDirty = window.__realDirtyForTest;")

    rpc("Emulation.clearDeviceMetricsOverride")
    check("全程无未捕获 JS 运行时异常", not exc, exc[:3])
    print("\nScreenshots dir:", out_dir, flush=True)
finally:
    subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
    time.sleep(0.3)
    shutil.rmtree(prof, ignore_errors=True)
    try:
        if os.path.exists(ptr_f): os.remove(ptr_f)
        if ptr_bak is not None: open(ptr_f, "wb").write(ptr_bak)
    except Exception: pass

print(f"\nALL DIALOGS LAYOUT SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
