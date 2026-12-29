# -*- coding: utf-8 -*-
import base64, ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u32 = ctypes.windll.user32
prof = tempfile.mkdtemp(prefix="cw_setblank_t_")
out_dir = os.path.join(tempfile.gettempdir(), "cw_setblank_shots_" + str(int(time.time())))
os.makedirs(out_dir, exist_ok=True)
port = "19993"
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
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:350]), flush=True)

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

try:
    ws_url = None
    for _ in range(70):
        time.sleep(0.3)
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=1) as r:
                pages = [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
            if pages: ws_url = pages[0]["webSocketDebuggerUrl"]; break
        except Exception: pass
    ws = websocket.create_connection(ws_url, timeout=30, suppress_origin=True)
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
        if "exceptionDetails" in r: return {"EXC": str(r["exceptionDetails"])[:200]}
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
    u32.SetWindowPos(ctypes.c_void_p(hwnd), 0, -2600, 40, 1900, 1150, 0x0040)
    time.sleep(0.8)

    st_home = ev("(()=>{const b=document.getElementById('btnSettings');if(!b)return null;const r=b.getBoundingClientRect(),cs=getComputedStyle(b);return {visible:cs.display!=='none'&&r.width>20,text:b.textContent.trim()}})()")
    check("起始页顶部栏显示常驻「设置」按钮", st_home and st_home.get("visible") and st_home.get("text") == "设置", st_home)

    ev("document.getElementById('btnSettings').click()")
    time.sleep(1.2)
    mcp_tab = ev("""(()=>{
      const d=document.getElementById('dialog');
      const nav=Array.from(d.querySelectorAll('.cwSetNavBtn')).map(b=>b.textContent.trim());
      const rows=Array.from(d.querySelectorAll('.cwSetClientRow')).map(r=>r.querySelector('.cwSetClientName').textContent.trim());
      const code=(d.querySelector('.cwSetCodeBox')||{}).textContent||'';
      return {open:d.open, title:document.getElementById('heading').textContent, nav, rows, codeHasStablePath:code.includes('courseware_workbench_mcp.js')&&code.includes('mcpServers')&&!code.includes('AppData')};
    })()""")
    check("点击「设置」打开设置中心，默认「智能体与 MCP」，3 个分区清晰", mcp_tab and mcp_tab.get("open") and mcp_tab.get("title") == "设置" and mcp_tab.get("nav") == ["智能体与 MCP", "动效与预览", "存储与备份"], mcp_tab)
    check("设置中心展示自动识别的本机客户端与稳定路径 JSON 配置", mcp_tab and len(mcp_tab.get("rows", [])) >= 2 and mcp_tab.get("codeHasStablePath"), mcp_tab)

    # Safe ZCode merge test with exact byte restore
    zcfg = os.path.join(os.path.expanduser("~"), ".zcode", "cli", "config.json")
    z_pre = open(zcfg, "rb").read() if os.path.exists(zcfg) else None
    z_exist = os.path.exists(zcfg)
    zr = ev("""new Promise(resolve=>{
      const reqId='applyZcodeTest';
      const h=e=>{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){window.chrome.webview.removeEventListener('message',h);resolve(m.payload)}};
      window.chrome.webview.addEventListener('message',h);
      window.chrome.webview.postMessage({type:'applyMcpToClientReq',reqId,clientId:'zcode'});
    })""", True)
    z_ok = False
    if zr and zr.get("ok") and os.path.exists(zcfg):
        cur = json.load(open(zcfg, encoding="utf-8"))
        orig_dict = json.loads(z_pre.decode("utf-8")) if z_pre else {}
        servers = cur.get("mcp", {}).get("servers", {})
        z_cmd = servers.get("courseware-workbench", {}).get("command", "")
        z_ok = ("courseware-workbench" in servers and all(k in cur for k in orig_dict.keys())
                and os.path.basename(z_cmd).lower() in ("node", "node.exe")
                and (z_cmd.lower() in ("node", "node.exe") or os.path.isfile(z_cmd.replace("/", os.sep))))
    check("一键接入 ZCode 写入真实读取位置（cli/config.json 的 mcp.servers）且不丢原有配置", z_ok, zr)
    if z_exist and z_pre is not None:
        open(zcfg, "wb").write(z_pre)
    elif os.path.exists(zcfg):
        os.remove(zcfg)
    zdir = os.path.dirname(zcfg)
    if os.path.isdir(zdir):
        for b in os.listdir(zdir):
            if b.startswith("config.json.cw_backup_"):
                try: os.remove(os.path.join(zdir, b))
                except Exception: pass

    # Codex TOML merge safety check
    ccod = os.path.join(os.path.expanduser("~"), ".codex", "config.toml")
    c_pre = open(ccod, "rb").read() if os.path.exists(ccod) else None
    c_exist = os.path.exists(ccod)
    cr = ev("""new Promise(resolve=>{
      const reqId='applyCodexTest';
      const h=e=>{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){window.chrome.webview.removeEventListener('message',h);resolve(m.payload)}};
      window.chrome.webview.addEventListener('message',h);
      window.chrome.webview.postMessage({type:'applyMcpToClientReq',reqId,clientId:'codex'});
    })""", True)
    ct_ok = False
    if cr and cr.get("ok") and os.path.exists(ccod):
        ct = open(ccod, encoding="utf-8").read()
        ct_ok = "[mcp_servers.courseware-workbench]" in ct and (c_pre is None or c_pre.decode("utf-8").strip()[:40] in ct)
    check("一键接入 Codex 追加 TOML mcp_servers 段且保留原内容", ct_ok, cr)
    if c_exist and c_pre is not None:
        open(ccod, "wb").write(c_pre)
    elif os.path.exists(ccod):
        os.remove(ccod)
    cdir = os.path.dirname(ccod)
    if os.path.isdir(cdir):
        for b in os.listdir(cdir):
            if b.startswith("config.toml.cw_backup_"):
                try: os.remove(os.path.join(cdir, b))
                except Exception: pass

    ev("Array.from(document.querySelectorAll('.cwSetNavBtn')).find(b=>b.textContent.trim()==='动效与预览').click()")
    time.sleep(0.5)
    m_st = ev("({switches:document.querySelectorAll('#dialog .cwSwitch').length})")
    check("「动效与预览」分区开关正常显示", m_st and m_st.get("switches") == 3, m_st)
    ev("document.querySelector('#dialog #actions .main').click()")
    time.sleep(0.5)
    check("「完成」按钮关闭设置面板", ev("!document.getElementById('dialog').open") is True)

    # Blank pages
    ev("document.getElementById('blank').click()")
    time.sleep(2.5)
    b0 = ev("({cards:document.querySelectorAll('#pages .pageCard').length, addDisabled:document.getElementById('addPage').disabled})")
    check("新建空白页后左侧「+」立即可点", b0 and b0.get("addDisabled") is False and b0.get("cards") == 1, b0)
    for i in range(3):
        ev("document.getElementById('addPage').click()")
        time.sleep(0.9)
    b3 = ev("({cards:document.querySelectorAll('#pages .pageCard').length, count:document.getElementById('count').textContent, marks:document.querySelectorAll('#pages .wbDisabledBadge').length})")
    check("连续点「+」3 次新建 4 张空白页（无强制 AI 待生成标签干扰）", b3 and b3.get("cards") == 4 and b3.get("count") == "4 页", b3)
    shot("blank_four_clean_pages")

    # Right-click insert
    ev("(()=>{const r=document.querySelector('.pageCard').getBoundingClientRect();window.__rcPos={x:r.left+r.width/2,y:r.top+r.height/2};return true})()")
    rpos = ev("window.__rcPos")
    rpc("Input.dispatchMouseEvent", {"type":"mousePressed","x":rpos["x"],"y":rpos["y"],"button":"right","buttons":2,"clickCount":1})
    rpc("Input.dispatchMouseEvent", {"type":"mouseReleased","x":rpos["x"],"y":rpos["y"],"button":"right","buttons":0,"clickCount":1})
    time.sleep(0.4)
    ev("document.querySelector('#pageMenu [data-command=\"insert\"]').click()")
    time.sleep(1.0)
    check("右键「在下方插入一页」新增到 5 页", ev("document.querySelectorAll('#pages .pageCard').length") == 5)

    for i in range(4):
        rpc("Input.dispatchKeyEvent", {"type":"keyDown", "key":"z", "code":"KeyZ", "windowsVirtualKeyCode":90, "modifiers":2})
        rpc("Input.dispatchKeyEvent", {"type":"keyUp", "key":"z", "code":"KeyZ", "windowsVirtualKeyCode":90, "modifiers":2})
        time.sleep(0.6)
    check("连续 Ctrl+Z 撤销 4 次回到 1 张空白页", ev("document.querySelectorAll('#pages .pageCard').length") == 1)

    # Whole-doc mode '+' works
    ev("document.getElementById('kind').click()")
    time.sleep(0.3)
    ev("Array.from(document.querySelectorAll('#cwRuleDropdownPop button')).find(x=>x.textContent.includes('整份')).click()")
    time.sleep(1.2)
    check("「整份文档作为 1 页」时「+」不置灰", ev("document.getElementById('addPage').disabled") is False)
    ev("document.getElementById('addPage').click()")
    time.sleep(1.5)
    check("整份模式下点「+」自动拆分并插入新页（≥2 页）", ev("document.querySelectorAll('#pages .pageCard').length") >= 2)

    check("全程无未捕获 JS 运行时异常", not exc, exc[:3])
finally:
    subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
    time.sleep(0.3)
    shutil.rmtree(prof, ignore_errors=True)
    try:
        if os.path.exists(ptr_f): os.remove(ptr_f)
        if ptr_bak is not None: open(ptr_f, "wb").write(ptr_bak)
    except Exception: pass

print(f"\nSETTINGS & BLANK PAGES SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
