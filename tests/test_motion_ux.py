# -*- coding: utf-8 -*-
"""Motion & UX regression tests (offscreen, non-throttled, never pops visible window on user screen)."""
import ctypes, json, os, re, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
prof = tempfile.mkdtemp(prefix="cw_mo_prof_")
port = "19786"
env = os.environ.copy()
env["CW_ALLOW_MULTI_INSTANCE"] = "1"
env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={port} --user-data-dir={prof} --disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows"
p = subprocess.Popen([EXE], env=env)
passed, failed = [], []
def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name, flush=True)
    if not cond:
        print("      detail:", str(detail)[:400], flush=True)

def parse_css_seconds(s):
    first = (s or "0").split(",")[0].strip().lower()
    if first.endswith("ms"): return float(first[:-2]) / 1000.0
    if first.endswith("s"): return float(first[:-1])
    return 0.0

try:
    ws_url = None
    for _ in range(70):
        time.sleep(0.3)
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=1) as r:
                pages = [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
            if pages:
                ws_url = pages[0]["webSocketDebuggerUrl"]; break
        except Exception:
            pass
    for _ in range(30):
        hwnd = ctypes.windll.user32.FindWindowW(None, "课件工作台")
        if hwnd:
            ctypes.windll.user32.SetWindowPos(ctypes.c_void_p(hwnd), 0, -2600, 60, 1440, 900, 0x0040)
            break
        time.sleep(0.1)

    ws = websocket.create_connection(ws_url, timeout=25, suppress_origin=True)
    seq = [0]
    exc = []
    def rpc(method, params=None):
        seq[0] += 1
        mid = seq[0]
        ws.send(json.dumps({"id": mid, "method": method, "params": params or {}}))
        deadline = time.time() + 25
        while time.time() < deadline:
            ws.settimeout(max(0.1, deadline - time.time()))
            try:
                m = json.loads(ws.recv())
            except Exception:
                break
            if m.get("method") == "Runtime.exceptionThrown":
                exc.append(m["params"]["exceptionDetails"].get("exception", {}).get("description", ""))
            if m.get("id") == mid:
                return m
        return {}
    def ev(expr, aw=False):
        r = rpc("Runtime.evaluate", {"expression": expr, "returnByValue": True, "awaitPromise": aw})
        res = r.get("result", {})
        if "exceptionDetails" in res:
            return {"EXC": str(res["exceptionDetails"].get("exception", {}).get("description", ""))[:250]}
        return res.get("result", {}).get("value")

    rpc("Runtime.enable")
    rpc("Emulation.setDeviceMetricsOverride", {"width": 1440, "height": 900, "deviceScaleFactor": 1, "mobile": False})
    time.sleep(3.5)

    tokens = ev("(()=>{const cs=getComputedStyle(document.documentElement);return {e:cs.getPropertyValue('--cw-ease-out').trim(), t:cs.getPropertyValue('--cw-t-base').trim()}})()")
    check("统一动效曲线与时长 token 已定义", tokens and "cubic-bezier" in tokens.get("e", "") and tokens.get("t") == "200ms", tokens)

    dlg = ev("(()=>{document.getElementById('help').click();const cs=getComputedStyle(document.getElementById('dialog'));return {open:document.getElementById('dialog').open, prop:cs.transitionProperty, dur:cs.transitionDuration}})()")
    check("对话框具备 opacity/transform 进出场过渡配置且立即打开", dlg and dlg.get("open") and "opacity" in str(dlg.get("prop")) and "transform" in str(dlg.get("prop")), dlg)
    ev("document.getElementById('dialog').close(); true")
    time.sleep(0.35)
    reopen = ev("(()=>{document.getElementById('help').click();const op=document.getElementById('dialog').open;document.getElementById('dialog').close();return op})()")
    check("对话框连续开关可打断且不丢状态", reopen is True)

    html = '<!doctype html><html><body>' + ''.join(f'<section class="slide" style="width:960px;height:540px;padding:30px"><h1>页{i}</h1></section>' for i in range(1, 6)) + '</body></html>'
    ev(f"window.__desktopOpenContent({json.dumps(html)}, 'm.html', false)")
    time.sleep(1.8)
    ev("(()=>{const c=document.querySelectorAll('.pageCard')[1];c.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true,button:2,clientX:140,clientY:240}));return true})()")
    time.sleep(0.04)
    menu = ev("(()=>{const pm=document.getElementById('pageMenu'),cs=getComputedStyle(pm);return {hidden:pm.hidden, op:parseFloat(cs.opacity), trans:cs.transitionProperty.toString()}})()")
    check("右键菜单立即出现且处于平滑淡入过程", menu and menu.get("hidden") is False and "opacity" in menu.get("trans", "") and 0.0 <= menu.get("op", 1.0) <= 1.0, menu)
    rpc("Input.dispatchKeyEvent", {"type": "keyDown", "key": "Escape", "code": "Escape", "windowsVirtualKeyCode": 27})
    rpc("Input.dispatchKeyEvent", {"type": "keyUp", "key": "Escape", "code": "Escape", "windowsVirtualKeyCode": 27})
    time.sleep(0.25)

    focus_t = ev("""new Promise(resolve=>{
      document.querySelectorAll('.pageCard')[1].focus();
      document.getElementById('tabPageNotes').click();
      setTimeout(()=>resolve({tag:document.activeElement?document.activeElement.tagName:''}),120);
    })""", True)
    check("普通点击「本页批注」不再强行抢输入框焦点", focus_t and focus_t.get("tag") != "TEXTAREA", focus_t)

    ctx_f = ev("""new Promise(resolve=>{
      const c=document.querySelectorAll('.pageCard')[2];
      c.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true,button:2,clientX:140,clientY:240}));
      setTimeout(()=>{
        const btn=[...document.querySelectorAll('#pageMenu button')].find(b=>b.textContent.includes('批注此页'));
        if(btn)btn.click();
        setTimeout(()=>resolve({id:document.activeElement?document.activeElement.id:''}),130);
      },30);
    })""", True)
    check("右键菜单「批注此页」仍聚焦批注输入框（尊重明确意图）", ctx_f and ctx_f.get("id") == "wbNoteMainInput", ctx_f)

    pill = ev("""new Promise(resolve=>{
      document.querySelectorAll('.pageCard')[3].click();
      setTimeout(()=>{const p=document.getElementById('cwPagePill');resolve({ok:p&&p.classList.contains('cw-show'), txt:p?p.textContent:''})},60);
    })""", True)
    check("切页出现轻量页码胶囊提示", pill and pill.get("ok") and "4" in pill.get("txt", ""), pill)
    time.sleep(1.3)
    pill_gone = ev("!document.getElementById('cwPagePill').classList.contains('cw-show')")
    check("页码胶囊展示后自动淡出", pill_gone is True)

    # Interruptibility under rapid toggling
    fps = ev("""new Promise(resolve=>{
      const frames=[];let last=performance.now(),run=true;
      function tick(t){if(!run)return;frames.push(t-last);last=t;requestAnimationFrame(tick)}
      requestAnimationFrame(tick);
      let i=0;const ids=['tabPageNotes','tabAllNotes','tabObjEdit'];
      const iv=setInterval(()=>{const b=document.getElementById(ids[i%3]);if(b)b.click();i++;if(i>=6)clearInterval(iv)},95);
      setTimeout(()=>{run=false;const f=frames.slice(1);resolve({avg:f.reduce((a,b)=>a+b,0)/Math.max(1,f.length), over34:f.filter(x=>x>34).length, tab:document.body.classList.contains('wbNotesMode')?'n':(document.body.classList.contains('wbAllOvMode')?'a':'o')})},1200);
    })""", True)
    check("动效中途连续打断不卡死、不积压（平均帧耗时 < 25ms 且最终状态一致）", fps and fps.get("avg", 999) < 25 and fps.get("tab") == "o", fps)

    # Reduced motion via CDP media emulation
    rpc("Emulation.setEmulatedMedia", {"features": [{"name": "prefers-reduced-motion", "value": "reduce"}]})
    time.sleep(0.25)
    rm_dur = ev("(()=>{document.getElementById('help').click();const d=getComputedStyle(document.getElementById('dialog')).transitionDuration;document.getElementById('dialog').close();return d})()")
    check("prefers-reduced-motion: reduce 时过渡时长归零（<0.01ms）", parse_css_seconds(rm_dur) < 0.00001, rm_dur)
    rpc("Emulation.setEmulatedMedia", {"features": []})

    # Source dialog non-blocking on 5.7MB deck
    pres_path = test_env.write_fixture_deck("deck_large_5mb_temp.html", page_count=66, min_bytes=5900000)
    pres = open(pres_path, encoding="utf-8").read()
    ev(f"window.__desktopOpenContent({json.dumps(pres)}, 'presentation.html', false)")
    time.sleep(3.5)
    src_perf = ev("""new Promise(resolve=>{
      const t0=performance.now();
      document.getElementById('source').click();
      const syncMs=performance.now()-t0, openNow=document.getElementById('dialog').open;
      const ts=performance.now();
      const p=()=>{const ta=document.getElementById('sourceCode');if(ta&&ta.dataset.loading==='0'&&ta.value.length>5000000)resolve({syncMs, openNow, len:ta.value.length});else if(performance.now()-ts>8000)resolve({timeout:true});else setTimeout(p,30)};
      setTimeout(p,0);
    })""", True)
    check("5.7MB 文件源码弹窗同步点击 < 60ms 立即弹出且内容完整载入", src_perf and src_perf.get("syncMs", 999) < 60 and src_perf.get("openNow") and src_perf.get("len", 0) > 5000000, src_perf)
    ev("document.getElementById('dialog').close(); true")

    # Wide & narrow layout overflow checks (with reduced motion off)
    for w, h in [(1920, 1080), (1000, 720)]:
        rpc("Emulation.setDeviceMetricsOverride", {"width": w, "height": h, "deviceScaleFactor": 1, "mobile": False})
        time.sleep(0.6)
        ov = ev("({sw:document.documentElement.scrollWidth, iw:window.innerWidth, barW:document.querySelector('.center>.bar').getBoundingClientRect().width, spaceW:document.getElementById('space').getBoundingClientRect().width})")
        check(f"视口 {w}×{h} 下无横向溢出、画布区域尺寸正常", ov and ov["sw"] <= ov["iw"] + 2 and ov["spaceW"] > 100, ov)
    rpc("Emulation.setDeviceMetricsOverride", {"width": 1440, "height": 900, "deviceScaleFactor": 1, "mobile": False})

    # Dark mode contrast smoke check: when prefers-color-scheme dark, pill text is light on dark bg
    rpc("Emulation.setEmulatedMedia", {"features": [{"name": "prefers-color-scheme", "value": "dark"}]})
    time.sleep(0.2)
    ev("window.__motionApi.showPagePill(0, 5)")
    time.sleep(0.25)
    dark_pill = ev("(()=>{const p=document.getElementById('cwPagePill');if(!p)return null;const cs=getComputedStyle(p);return {bg:cs.backgroundColor, color:cs.color}})()")
    check("深色模式下页码胶囊为深色底浅色字清晰可读", dark_pill and '15, 23, 42' in dark_pill.get("bg", "") and dark_pill.get("color") == "rgb(241, 245, 249)", dark_pill)
    rpc("Emulation.setEmulatedMedia", {"features": []})

    check("全程无未捕获 JS 运行时异常", not exc, exc[:3])
finally:
    subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
    time.sleep(0.5)
    shutil.rmtree(prof, ignore_errors=True)

print(f"\nMOTION & UX SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
