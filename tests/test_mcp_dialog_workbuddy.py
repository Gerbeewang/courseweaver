# -*- coding: utf-8 -*-
"""Verify Settings dialog bottom button visibility across window sizes / DPI + WorkBuddy detection & trust hash."""
import base64, ctypes, hashlib, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u32 = ctypes.windll.user32
prof = tempfile.mkdtemp(prefix="cw_mcpwb_t_")
out_dir = os.path.join(tempfile.gettempdir(), "cw_mcpwb_shots_" + str(int(time.time())))
os.makedirs(out_dir, exist_ok=True)
port = "19987"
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
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:500]), flush=True)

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

wb_dir = os.path.expanduser("~/.workbuddy")
wb_mcp = os.path.join(wb_dir, "mcp.json")
wb_appr = os.path.join(wb_dir, "mcp-approvals.json")
wb_pre = {f: (open(f, "rb").read() if os.path.exists(f) else None) for f in (wb_mcp, wb_appr)}

def restore_wb():
    for f, content in wb_pre.items():
        try:
            if content is None:
                if os.path.exists(f): os.remove(f)
            else:
                open(f, "wb").write(content)
        except Exception as e:
            print("restore error:", f, e)
    for b in os.listdir(wb_dir):
        if (b.startswith("mcp.json.cw_backup_") or b.startswith("mcp-approvals.json.cw_backup_")):
            try: os.remove(os.path.join(wb_dir, b))
            except Exception: pass

try:
    ws_url = None
    for _ in range(80):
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
        if "exceptionDetails" in r: return {"EXC": str(r["exceptionDetails"])[:300]}
        return r.get("result", {}).get("value")
    def shot(name):
        s = rpc("Page.captureScreenshot", {"format": "png"})
        if "result" in s:
            fp = os.path.join(out_dir, name + ".png")
            open(fp, "wb").write(base64.b64decode(s["result"]["data"]))
            print("  [SHOT]", fp, flush=True)

    rpc("Runtime.enable"); rpc("Page.enable")
    time.sleep(3.5)
    hwnd = 0
    for h, cls in top_windows(p.pid):
        if cls.startswith("WindowsForms10"): hwnd = h
    # Never use full desktop screenshots; park offscreen
    u32.SetWindowPos(ctypes.c_void_p(hwnd), 0, -2600, 40, 1900, 1150, 0x0040)
    time.sleep(0.8)

    cases = [
        ("large_1900x1150_dsf1", 1900, 1150, 1.0),
        ("hd_1366x768_dsf1", 1366, 768, 1.0),
        ("small_1100x680_dsf1", 1100, 680, 1.0),
        ("dpi175_1366x768", 1366, 768, 1.75),
        ("dpi175_1920x1080", 1920, 1080, 1.75),
    ]
    for label, w, h, dsf in cases:
        rpc("Emulation.setDeviceMetricsOverride", {"width": w, "height": h, "deviceScaleFactor": dsf, "mobile": False})
        time.sleep(0.6)
        ev("(()=>{if(window.__settingsApi){if(document.getElementById('dialog').open)document.getElementById('dialog').close();window.__settingsApi.open('mcp')}return true})()")
        time.sleep(1.2)
        m = ev("""(()=>{
          const dlg=document.getElementById('dialog');
          const body=dlg.querySelector('.cwSetBody');
          const actions=dlg.getElementById?null:dlg.querySelector('#actions');
          const bReveal=Array.from(dlg.querySelectorAll('button')).find(b=>b.textContent.trim()==='打开文件所在文件夹');
          const pLine=dlg.querySelector('.cwPathLine');
          if(!body||!actions||!bReveal)return {missing:true,hasBody:!!body,hasActions:!!actions,hasBtn:!!bReveal};
          body.scrollTop = body.scrollHeight;
          const dr=dlg.getBoundingClientRect(), br=body.getBoundingClientRect(), ar=actions.getBoundingClientRect(), rbr=bReveal.getBoundingClientRect();
          const cs=getComputedStyle(actions);
          const names=Array.from(dlg.querySelectorAll('.cwSetClientName')).map(x=>x.textContent.trim());
          return {
            dlgTop:Math.round(dr.top), dlgBottom:Math.round(dr.bottom),
            bodyTop:Math.round(br.top), bodyBottom:Math.round(br.bottom),
            actionsTop:Math.round(ar.top), actionsBottom:Math.round(ar.bottom),
            btnTop:Math.round(rbr.top), btnBottom:Math.round(rbr.bottom), btnH:Math.round(rbr.height),
            scrollTop:Math.round(body.scrollTop), maxScroll:Math.round(body.scrollHeight-body.clientHeight),
            actionsPos:cs.position, actionsDisplay:cs.display,
            pathOverflow:pLine ? (pLine.scrollWidth - pLine.clientWidth) : -999,
            names
          };
        })()""")
        print("  [INFO]", label, json.dumps(m, ensure_ascii=False), flush=True)
        ok = (
            isinstance(m, dict) and not m.get("missing") and
            m["btnH"] >= 30 and
            m["btnBottom"] <= m["actionsTop"] + 1 and
            m["btnBottom"] <= m["bodyBottom"] + 1 and
            m["actionsBottom"] <= m["dlgBottom"] + 1 and
            m["actionsPos"] == "static" and
            m["scrollTop"] >= m["maxScroll"] - 2 and
            m["pathOverflow"] <= 1 and
            any(n.startswith("WorkBuddy") for n in m.get("names", []))
        )
        check(f"[{label}] 底部「打开文件所在文件夹」完整可见不被遮挡、路径不横向截断、检测到 WorkBuddy", ok, m)
        shot("mcp_bottom_" + label)

        # Also check WorkBuddy row visible at top of scroll
        ev("document.querySelector('.cwSetBody').scrollTop=0")
        time.sleep(0.4)
        shot("mcp_top_" + label)

    rpc("Emulation.clearDeviceMetricsOverride")
    time.sleep(0.4)

    # Switch tabs back & forth and verify layout stays intact
    ev("Array.from(document.querySelectorAll('.cwSetNavBtn')).find(b=>b.textContent.trim()==='动效与预览').click()")
    time.sleep(0.3)
    ev("Array.from(document.querySelectorAll('.cwSetNavBtn')).find(b=>b.textContent.trim()==='存储与备份').click()")
    time.sleep(0.5)
    ev("Array.from(document.querySelectorAll('.cwSetNavBtn')).find(b=>b.textContent.trim()==='智能体与 MCP').click()")
    time.sleep(1.0)
    back_ok = ev("""(()=>{
      const dlg=document.getElementById('dialog');const body=dlg.querySelector('.cwSetBody');
      body.scrollTop=body.scrollHeight;
      const b=Array.from(dlg.querySelectorAll('button')).find(b=>b.textContent.trim()==='打开文件所在文件夹').getBoundingClientRect();
      const a=dlg.querySelector('#actions').getBoundingClientRect();
      return b.bottom<=a.top+1 && b.height>=30;
    })()""")
    check("切换 动效/存储 分区再切回 MCP，底部按钮仍完整不被遮挡", back_ok is True)

    # ---- WorkBuddy 一键接入 & trust hash verification ----
    wb_pre_mcp_servers = {}
    if wb_pre[wb_mcp]:
        try: wb_pre_mcp_servers = json.loads(wb_pre[wb_mcp].decode("utf-8")).get("mcpServers", {}) or {}
        except Exception: pass

    r1 = ev("""new Promise(resolve=>{
      const reqId='applyWbTest';
      const h=e=>{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){window.chrome.webview.removeEventListener('message',h);resolve(m.payload)}};
      window.chrome.webview.addEventListener('message',h);
      window.chrome.webview.postMessage({type:'applyMcpToClientReq',reqId,clientId:'workbuddy'});
    })""", True)
    print("  [INFO] applyMcpToClient workbuddy:", json.dumps(r1, ensure_ascii=False), flush=True)
    check("一键接入 WorkBuddy 返回 ok", isinstance(r1, dict) and r1.get("ok") is True, r1)

    mcp_doc = json.load(open(wb_mcp, encoding="utf-8"))
    ap_doc = json.load(open(wb_appr, encoding="utf-8"))
    srv = mcp_doc.get("mcpServers", {}).get("courseware-workbench", {})
    cmd = srv.get("command", "")
    args = srv.get("args", [])
    env_keys = sorted((srv.get("env") or {}).keys())
    cwd = srv.get("cwd", "")
    mat = f"{cmd}|{','.join(sorted(args))}|{','.join(env_keys)}" + (f"|{cwd}" if cwd else "")
    expected_hash = hashlib.sha256(mat.encode("utf-8")).hexdigest() + "::courseware-workbench"
    check("WorkBuddy mcp.json 写入 command(node) + args(脚本路径)，且保留原有 mcpServers",
          bool(cmd) and len(args) == 1 and args[0].endswith("mcp/courseware_workbench_mcp.js") and all(k in mcp_doc["mcpServers"] for k in wb_pre_mcp_servers),
          srv)
    check("WorkBuddy mcp-approvals.json 写入精确 SHA256 信任哈希键（值是数字时间戳）",
          expected_hash in ap_doc and isinstance(ap_doc[expected_hash], (int, float)), {"expectedKey": expected_hash, "apprKeys": list(ap_doc.keys())[:5]})

    # Re-detect via getAppSettingsInfo -> should report configured=true, needsTrust=false
    info = ev("""new Promise(resolve=>{
      const reqId='getAppInfoWb1';
      const h=e=>{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){window.chrome.webview.removeEventListener('message',h);resolve(typeof m.payload==='string'?JSON.parse(m.payload):m.payload)}};
      window.chrome.webview.addEventListener('message',h);
      window.chrome.webview.postMessage({type:'getAppSettingsInfo',reqId});
    })""", True)
    wb_item = next((c for c in (info.get("clients") or []) if c.get("id") == "workbuddy"), None) if isinstance(info, dict) else None
    check("接入后重新检测：WorkBuddy configured=True 且 needsTrust=False",
          wb_item is not None and wb_item.get("configured") is True and wb_item.get("needsTrust") is False, wb_item)

    # Devil's advocate: remove approval -> needsTrust must flip to True (genuine detection)
    ap_doc.pop(expected_hash, None)
    open(wb_appr, "w", encoding="utf-8").write(json.dumps(ap_doc))
    info2 = ev("""new Promise(resolve=>{
      const reqId='getAppInfoWb2';
      const h=e=>{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){window.chrome.webview.removeEventListener('message',h);resolve(typeof m.payload==='string'?JSON.parse(m.payload):m.payload)}};
      window.chrome.webview.addEventListener('message',h);
      window.chrome.webview.postMessage({type:'getAppSettingsInfo',reqId});
    })""", True)
    wb_item2 = next((c for c in (info2.get("clients") or []) if c.get("id") == "workbuddy"), None) if isinstance(info2, dict) else None
    check("反方验证：删掉信任哈希后重新检测确实报「待信任」，不是假阳性",
          wb_item2 is not None and wb_item2.get("needsTrust") is True, wb_item2)

    check("全程无未捕获 JS 运行时异常", not exc, exc[:3])
finally:
    restore_wb()
    print("  [CLEANUP] WorkBuddy mcp.json / mcp-approvals.json restored to exact pre-test state.", flush=True)
    subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
    time.sleep(0.3)
    shutil.rmtree(prof, ignore_errors=True)
    try:
        if os.path.exists(ptr_f): os.remove(ptr_f)
        if ptr_bak is not None: open(ptr_f, "wb").write(ptr_bak)
    except Exception: pass
    ports_dir = os.path.join(os.path.dirname(EXE), "mcp", "ports")
    if os.path.isdir(ports_dir):
        for f in os.listdir(ports_dir):
            if f.endswith(".json"):
                try:
                    d = json.load(open(os.path.join(ports_dir, f), encoding="utf-8"))
                    pid = d.get("pid")
                    if pid:
                        r = subprocess.run(["tasklist", "/FI", f"PID eq {pid}"], capture_output=True, text=True)
                        if str(pid) not in r.stdout:
                            os.remove(os.path.join(ports_dir, f))
                except Exception: pass

print(f"\nMCP DIALOG & WORKBUDDY SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
