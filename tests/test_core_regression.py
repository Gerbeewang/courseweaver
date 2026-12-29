# -*- coding: utf-8 -*-
"""Core feature regression for v1.5.1: cursors, locate, marquee, clean export, rule dropdown, real 66-page deck, undo."""
import ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
passed, failed = [], []
def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:300]), flush=True)

prof = tempfile.mkdtemp(prefix="cw_corereg_prof_")
port = "19765"
env = os.environ.copy()
env["CW_ALLOW_MULTI_INSTANCE"] = "1"
env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={port} --user-data-dir={prof}"
p = subprocess.Popen([EXE], env=env)
try:
    ws_url = None
    for _ in range(70):
        time.sleep(0.3)
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=1) as res:
                pages = [t for t in json.loads(res.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
            if pages:
                ws_url = pages[0]["webSocketDebuggerUrl"]; break
        except Exception:
            pass
    for _ in range(20):
        hwnd = ctypes.windll.user32.FindWindowW(None, "课件工作台")
        if hwnd:
            ctypes.windll.user32.SetWindowPos(ctypes.c_void_p(hwnd), 0, -2600, 60, 1600, 1000, 0x0040); break
        time.sleep(0.1)

    ws = websocket.create_connection(ws_url, timeout=20, suppress_origin=True)
    seq = [0]
    exc = []
    def rpc(method, params=None):
        seq[0] += 1
        mid = seq[0]
        ws.send(json.dumps({"id": mid, "method": method, "params": params or {}}))
        deadline = time.time() + 20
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
            return {"EXC": str(res["exceptionDetails"].get("exception", {}).get("description", ""))[:200]}
        return res.get("result", {}).get("value")

    rpc("Runtime.enable")
    rpc("Emulation.setDeviceMetricsOverride", {"width": 1440, "height": 900, "deviceScaleFactor": 1, "mobile": False})
    rpc("Emulation.setFocusEmulationEnabled", {"enabled": True})
    time.sleep(3.5)

    html = '<!doctype html><html><body>' + ''.join(f'<section class="slide" style="width:960px;height:540px;padding:30px"><h1>功能页{i}</h1></section>' for i in range(1, 9)) + '</body></html>'
    ev(f"window.__desktopOpenContent({json.dumps(html)}, 'core.html', false)")
    time.sleep(2.0)

    check("默认工具为鼠标模式", ev("window.__arbiterApi.getTool()") == "cursor")
    ev("window.__arbiterApi.selectTool('lasso')")
    time.sleep(0.4)
    pen_ok = ev('getComputedStyle(document.getElementById("screen").contentDocument.querySelector("h1")).cursor.startsWith(\'url("data:image/svg+xml;base64\')')
    check("自由圈画笔光标为钢笔矢量图", pen_ok is True)
    ev("window.__arbiterApi.selectTool('cursor')")
    time.sleep(0.3)

    # Locate page
    ev("document.querySelectorAll('.pageCard')[6].click(); document.getElementById('pages').scrollTop=0")
    time.sleep(0.4)
    ev("document.getElementById('btnLocatePage').click()")
    time.sleep(1.3)
    located = ev("(()=>{const c=document.querySelectorAll('.pageCard')[6],l=document.getElementById('pages');const r=c.getBoundingClientRect(),lr=l.getBoundingClientRect();return {inView:r.top>=lr.top-2&&r.bottom<=lr.bottom+2, flash:c.classList.contains('cwLocateFlash')}})()")
    check("「定位当前页」滚动居中高亮正常", located and located.get("inView") and located.get("flash"), located)

    # Marquee real mouse
    ev("window.__arbiterApi.selectTool('cursor'); window.__psToolsApi.resetPan()")
    time.sleep(0.4)
    ev("window.__markupApi.addMarkAtRel('pin',{x:0.25,y:0.3,w:0,h:0},'批注1'); window.__markupApi.addMarkAtRel('pin',{x:0.35,y:0.35,w:0,h:0},'批注2');")
    time.sleep(0.8)
    mInfo = ev("""(()=>{
      const scr=document.getElementById('screen'), sr=scr.getBoundingClientRect(), d=scr.contentDocument;
      const gs=[...d.querySelectorAll('[data-mark-id]')];
      const rs=gs.map(g=>{const r=g.getBoundingClientRect();return {l:r.left,t:r.top,r:r.right,b:r.bottom}});
      return {sl:sr.left, st:sr.top, sw:sr.width, sh:sr.height, cw:d.documentElement.clientWidth, ch:d.documentElement.clientHeight, marks:rs};
    })()""")
    sx = mInfo['sw'] / max(1, mInfo['cw'])
    sy = mInfo['sh'] / max(1, mInfo['ch'])
    # marks coords are iframe-internal client coords; convert to top-level viewport coords properly
    x0 = mInfo['sl'] + (min(m['l'] for m in mInfo['marks']) - 30) * sx
    y0 = mInfo['st'] + (min(m['t'] for m in mInfo['marks']) - 30) * sy
    x1 = mInfo['sl'] + (max(m['r'] for m in mInfo['marks']) + 30) * sx
    y1 = mInfo['st'] + (max(m['b'] for m in mInfo['marks']) + 30) * sy
    # Keep drag start/end inside iframe rect so events reach canvas iframe
    x0 = max(mInfo['sl'] + 6, min(x0, mInfo['sl'] + mInfo['sw'] - 6))
    y0 = max(mInfo['st'] + 6, min(y0, mInfo['st'] + mInfo['sh'] - 6))
    x1 = max(mInfo['sl'] + 10, min(x1, mInfo['sl'] + mInfo['sw'] - 4))
    y1 = max(mInfo['st'] + 10, min(y1, mInfo['st'] + mInfo['sh'] - 4))
    def msev(t, x, y, b):
        rpc("Input.dispatchMouseEvent", {"type": t, "x": x, "y": y, "button": "left", "buttons": b, "clickCount": 1})
    msev("mousePressed", x0, y0, 1)
    for i in range(1, 7):
        msev("mouseMoved", x0 + (x1 - x0)*i/6, y0 + (y1 - y0)*i/6, 1)
        time.sleep(0.03)
    msev("mouseReleased", x1, y1, 0)
    time.sleep(0.5)
    sel_ids = ev("window.__psToolsApi.getSelectedIds().length")
    check("鼠标模式框选选中当前页 2 个批注", sel_ids == 2, sel_ids)

    # Clean export
    clean_html = ev("""new Promise(resolve=>{
      const orig=window.chrome.webview.postMessage.bind(window.chrome.webview);
      let cap=null;
      window.chrome.webview.postMessage=function(m){
        if(m.type==='saveCleanHtmlReq'){cap=m.content;setTimeout(()=>window.chrome.webview.dispatchEvent(new MessageEvent('message',{data:JSON.stringify({__cwReply:m.reqId,payload:{ok:true,name:'c.html'}})})),40);return}
        orig(m);
      };
      window.__proNotesApi.exportCleanProduct().then(()=>{window.chrome.webview.postMessage=orig;resolve(cap)}).catch(e=>{window.chrome.webview.postMessage=orig;resolve('ERR:'+e.message)});
    })""", True)
    check("纯净导出不含批注且保留正文", isinstance(clean_html, str) and "__wbPageNotes" not in clean_html and "功能页1" in clean_html)

    # Real 66-page presentation.html
    pres_path = os.path.join(test_env.FIXTURES_DIR, "deck_66_pages.html")
    if os.path.exists(pres_path):
        pres_content = open(pres_path, encoding="utf-8").read()
        ev(f"window.__desktopOpenContent({json.dumps(pres_content)}, 'presentation.html', false, {json.dumps(pres_path)})")
        time.sleep(5.0)
        real_st = ev("({cards:document.querySelectorAll('.pageCard').length, pos:document.getElementById('position').textContent, hasRuleSel:!!document.getElementById('kind')&&document.getElementById('kind').textContent.includes('66')})")
        check("66 页测试课件识别为 66 页且出现分页方式下拉框", real_st and real_st.get("cards") == 66 and real_st.get("hasRuleSel") is True, real_st)
        ev("document.querySelectorAll('.pageCard')[29].click()")
        time.sleep(1.4)
        ok30 = ev("document.getElementById('position').textContent.indexOf('30')>=0")
        check("66 页课件切到第 30 页正常", ok30 is True)
        # Rule dropdown -> body -> undo back to 66
        ev("""(()=>{document.getElementById('kind').click();const b=Array.from(document.querySelectorAll('#cwRuleDropdownPop button')).find(x=>x.textContent.includes('整份'));if(b)b.click();return true})()""")
        time.sleep(1.5)
        body_cards = ev("document.querySelectorAll('.pageCard').length")
        rpc("Input.dispatchKeyEvent", {"type": "keyDown", "key": "z", "code": "KeyZ", "windowsVirtualKeyCode": 90, "modifiers": 2})
        rpc("Input.dispatchKeyEvent", {"type": "keyUp", "key": "z", "code": "KeyZ", "windowsVirtualKeyCode": 90, "modifiers": 2})
        time.sleep(2.5)
        undo_cards = ev("document.querySelectorAll('.pageCard').length")
        check("分页方式切换为整份1页后 Ctrl+Z 恢复 66 页", body_cards == 1 and undo_cards == 66, {"body": body_cards, "undo": undo_cards})

    # --- Disabled page / Enable page / Clone page regression (v1.5.1) ---
    h_dis = '<!doctype html><html><body>' + ''.join(f'<section class="slide" style="width:960px;height:540px;padding:30px"><h1>禁用页测试{i}</h1><p>内容{i}</p></section>' for i in range(1, 5)) + '</body></html>'
    ev(f"window.__desktopOpenContent({json.dumps(h_dis)}, 'dis_core.html', false)")
    time.sleep(2.0)
    ev("""(()=>{const card=document.querySelectorAll('.pageCard')[1];card.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true,button:2,clientX:120,clientY:200}));return true})()""")
    time.sleep(0.35)
    menu_txt = ev("""(()=>{const it=document.querySelector('#pageMenu [data-command="disablePage"]');return it?it.innerText.replace(/\\s+/g,' ').trim():null})()""")
    check("右键菜单有「禁用此页」并标 Alt+D", bool(menu_txt) and "禁用此页" in menu_txt and "Alt+D" in menu_txt, menu_txt)
    ev("""document.querySelector('#pageMenu [data-command="disablePage"]').click()""")
    time.sleep(0.7)
    dis_st = ev("({cnt:window.__disabledPagesApi.getDisabledCount(), paused:document.querySelectorAll('.pageCard')[1].classList.contains('paused'), badge:!!document.querySelectorAll('.pageCard')[1].querySelector('.wbDisabledBadge')})")
    check("禁用第 2 页后卡片 paused + 已禁用徽章生效", dis_st and dis_st.get("cnt") == 1 and dis_st.get("paused") and dis_st.get("badge"), dis_st)

    # Alt+D on current page 1 toggles -> 2 disabled; toggle again -> 1
    rpc("Input.dispatchKeyEvent", {"type": "keyDown", "key": "d", "code": "KeyD", "windowsVirtualKeyCode": 68, "modifiers": 1})
    rpc("Input.dispatchKeyEvent", {"type": "keyUp", "key": "d", "code": "KeyD", "windowsVirtualKeyCode": 68, "modifiers": 1})
    time.sleep(0.6)
    c2 = ev("window.__disabledPagesApi.getDisabledCount()")
    rpc("Input.dispatchKeyEvent", {"type": "keyDown", "key": "d", "code": "KeyD", "windowsVirtualKeyCode": 68, "modifiers": 1})
    rpc("Input.dispatchKeyEvent", {"type": "keyUp", "key": "d", "code": "KeyD", "windowsVirtualKeyCode": 68, "modifiers": 1})
    time.sleep(0.6)
    c1 = ev("window.__disabledPagesApi.getDisabledCount()")
    check("Alt+D 快捷键切换当前页禁用/启用", c2 == 2 and c1 == 1, {"on": c2, "off": c1})

    # Clean export excludes page 2
    clean2 = ev("""new Promise(resolve=>{
      const orig=window.chrome.webview.postMessage.bind(window.chrome.webview); let cap=null;
      window.chrome.webview.postMessage=function(m){
        if(m.type==='saveCleanHtmlReq'){cap=m.content;setTimeout(()=>window.chrome.webview.dispatchEvent(new MessageEvent('message',{data:JSON.stringify({__cwReply:m.reqId,payload:{ok:true,name:'c.html'}})})),30);return}
        orig(m);
      };
      window.__proNotesApi.exportCleanProduct().then(()=>{window.chrome.webview.postMessage=orig;resolve(cap)}).catch(e=>{window.chrome.webview.postMessage=orig;resolve('ERR:'+e.message)});
    })""", True)
    check("导出纯净成品剔除禁用页", isinstance(clean2, str) and "禁用页测试1" in clean2 and "禁用页测试2" not in clean2 and "禁用页测试3" in clean2 and "data-wb-disabled" not in clean2)

    # Clone disabled page via menu -> clone is enabled and count +1
    ev("""(()=>{const card=document.querySelectorAll('.pageCard')[1];card.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true,button:2,clientX:120,clientY:200}));return true})()""")
    time.sleep(0.35)
    ev("""document.querySelector('#pageMenu [data-command="copy"]').click()""")
    time.sleep(0.8)
    clone_st = ev("({count:document.querySelectorAll('.pageCard').length, pausedIdx:[...document.querySelectorAll('.pageCard')].map((c,i)=>c.classList.contains('paused')?i+1:0).filter(Boolean), cnt:window.__disabledPagesApi.getDisabledCount()})")
    check("复制禁用页克隆出的新页为启用状态且页数+1", clone_st and clone_st.get("count") == 5 and clone_st.get("cnt") == 1 and clone_st.get("pausedIdx") == [2], clone_st)

    check("全程无未捕获 JS 异常", not exc, exc[:3])
finally:
    subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
    time.sleep(0.5)
    shutil.rmtree(prof, ignore_errors=True)

print(f"\nCORE REGRESSION SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
