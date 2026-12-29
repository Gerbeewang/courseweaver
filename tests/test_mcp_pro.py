# -*- coding: utf-8 -*-
"""End-to-end real MCP stdio test: spawns courseware_workbench_mcp.js via Node and speaks JSON-RPC over stdio."""
import ctypes, hashlib, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
MCP_JS = os.path.join(os.path.dirname(EXE), "mcp", "courseware_workbench_mcp.js")
ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
out_dir = os.path.join(tempfile.gettempdir(), "cw_mcp_e2e_" + str(int(time.time())))
os.makedirs(out_dir, exist_ok=True)

passed, failed = [], []
def check(name, cond, detail=""):
    (passed if cond else failed).append(name)
    print(("  [PASS] " if cond else "  [FAIL] ") + name + ("" if cond else " -> " + str(detail)[:400]), flush=True)

prof = tempfile.mkdtemp(prefix="cw_mcp_e2e_prof_")
port = "19970"
env = os.environ.copy()
env["CW_ALLOW_MULTI_INSTANCE"] = "1"
# Prepend a dedicated bridge port env so MCP server finds OUR isolated test instance, never another open instance!
test_bridge_port = "17991"
env["CW_BRIDGE_PORT"] = test_bridge_port
env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={port} --user-data-dir={prof} --disable-background-timer-throttling"
app_proc = subprocess.Popen([EXE], env=env)

# Write bridge port file temporarily and restore at end
bp_file = os.path.join(os.environ["LOCALAPPDATA"], "CoursewareWorkbench", "bridge_port.txt")
old_bp_content = open(bp_file, "rb").read() if os.path.exists(bp_file) else None
open(bp_file, "w", encoding="utf-8").write(test_bridge_port)

# Spawn real MCP stdio server (as any agent client would)
mcp_proc = subprocess.Popen(["node", MCP_JS], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env, bufsize=0)

mcp_seq = 0
def mcp_rpc(method, params=None, timeout=60):
    global mcp_seq
    mcp_seq += 1
    req_id = mcp_seq
    payload = json.dumps({"jsonrpc": "2.0", "id": req_id, "method": method, "params": params or {}}, ensure_ascii=False).encode("utf-8") + b"\n"
    mcp_proc.stdin.write(payload)
    mcp_proc.stdin.flush()
    # Read newline-delimited JSON replies (skip notifications)
    deadline = time.time() + timeout
    while time.time() < deadline:
        line = mcp_proc.stdout.readline()
        if not line:
            time.sleep(0.05)
            continue
        try:
            obj = json.loads(line.decode("utf-8"))
        except Exception as e:
            print("Bad MCP line:", line[:200]); continue
        if obj.get("id") == req_id:
            return obj
    raise TimeoutError(f"MCP {method} timed out after {timeout}s")

try:
    time.sleep(4)
    # Ensure C# bridge listens on test_bridge_port (C# auto-picks 17863..17868; if it picked another, update bp_file to its actual port)
    actual_bridge_port = None
    for p in [17991] + list(range(17863, 17875)):
        try:
            r = urllib.request.urlopen(f"http://127.0.0.1:{p}/health", timeout=0.5).read().decode()
            if '"bridge":true' in r:
                # Confirm it's our instance by checking port? health returns port only; our app proc just started so check its bridgePort via CDP below
                pass
        except Exception:
            pass

    # Connect to app CDP to get exact BridgePort and webview ws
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
    def ev(expr, aw=False):
        seq[0] += 1; mid = seq[0]
        ws.send(json.dumps({"id": mid, "method": "Runtime.evaluate", "params": {"expression": expr, "returnByValue": True, "awaitPromise": aw}}))
        while True:
            m = json.loads(ws.recv())
            if m.get("id") == mid: return m.get("result", {}).get("result", {}).get("value")
    rpc("Runtime.enable") if False else None
    seq[0] += 1
    ws.send(json.dumps({"id": seq[0], "method": "Runtime.enable"}))
    while json.loads(ws.recv()).get("id") != seq[0]: pass

    # Explicitly start MCP bridge on port 17991 via JS request so this test is 100% isolated
    bp_started = ev(f"""new Promise(resolve=>{{
      const reqId='mcpStartTest';
      const h=e=>{{let m=e.data;if(typeof m==='string')m=JSON.parse(m);if(m&&m.__cwReply===reqId){{window.chrome.webview.removeEventListener('message',h);resolve(m.payload)}}}};
      window.chrome.webview.addEventListener('message',h);
      window.chrome.webview.postMessage({{type:'mcpBridgeStart',reqId,port:{test_bridge_port}}});
    }})""", True)
    print("Test bridge start result:", bp_started)
    # Bridge response payload structure may be {ok:true, port:...} or similar; read actual port from info or bridge_port.txt after start
    info_port = ev("window.__mcpClient.port()")
    real_bridge_port = info_port or test_bridge_port
    print("App bridge port:", real_bridge_port)
    open(bp_file, "w", encoding="utf-8").write(str(real_bridge_port))

    # Give MCP client env CW_BRIDGE_PORT = real port by restarting MCP proc with exact env
    mcp_proc.kill()
    mcp_proc.wait()
    env["CW_BRIDGE_PORT"] = str(real_bridge_port)
    mcp_proc = subprocess.Popen(["node", MCP_JS], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env, bufsize=0)
    mcp_seq = 0

    # 1. initialize + tools/list
    init_res = mcp_rpc("initialize", {"protocolVersion": "2024-11-05", "capabilities": {}, "clientInfo": {"name": "e2e-agent", "version": "1"}})
    check("MCP initialize 成功且 instructions 包含搭建/截图指导", str(init_res.get("result", {}).get("serverInfo", {}).get("version", "")).startswith("2.") and "capture_screenshot" in str(init_res.get("result", {}).get("instructions", "")))
    tools_res = mcp_rpc("tools/list")
    tools_list = tools_res.get("result", {}).get("tools", [])
    tool_names = [t["name"] for t in tools_list]
    check(f"MCP tools/list 暴露丰富工具集（≥20 个，实际 {len(tool_names)}）", len(tool_names) >= 20, tool_names)

    def call_tool(name, args=None, timeout=90):
        r = mcp_rpc("tools/call", {"name": name, "arguments": args or {}}, timeout=timeout)
        res = r.get("result", {})
        content = res.get("content", [])
        text_obj = None
        for c in content:
            if c.get("type") == "text":
                try: text_obj = json.loads(c["text"])
                except Exception: text_obj = c["text"]
                break
        imgs = [c for c in content if c.get("type") == "image"]
        return res, text_obj, imgs

    # Check MCP install info returns stable deployed path
    _, info_obj, _ = call_tool("get_mcp_install_info", {})
    stable_mcp = os.path.join(os.path.dirname(EXE), "mcp", "courseware_workbench_mcp.js")
    check("MCP 安装信息返回稳定释放路径（非 E:\\ 开发硬编码）且文件真实存在", info_obj and info_obj.get("serverPath", "").endswith("courseware_workbench_mcp.js") and os.path.dirname(os.path.abspath(info_obj.get("serverPath", ""))).lower().endswith("mcp") and os.path.exists(stable_mcp), info_obj)

    # 2. Build full animated 3-page deck via batch
    deck_steps = [
        {"tool": "manage_page", "args": {"action": "replaceDocument", "name": "ai_demo.html", "html": '<!doctype html><html><head><meta charset="utf-8"><title>AI动效演示</title><style>body{margin:0;background:#070b19;color:#fff;font-family:"Microsoft YaHei",sans-serif}.slide{width:1600px;height:900px;position:relative;overflow:hidden;padding:80px;box-sizing:border-box;background:radial-gradient(circle at 20% 20%,#162447,#070b19 70%)}h1{font-size:76px;margin:0;letter-spacing:2px}.badge{display:inline-block;padding:8px 20px;border-radius:30px;background:rgba(56,189,248,.2);color:#38bdf8;font-size:24px}</style></head><body><section class="slide"><span class="badge">CHAPTER 01</span><h1>占位封面标题</h1><p class="sub">占位描述</p></section><section class="slide"><h1>第二页架构</h1><p class="sub">基础内容</p></section></body></html>'}},
        {"tool": "manage_styles", "args": {"styleId": "fx-global", "css": "@keyframes neonGlow{0%,100%{text-shadow:0 0 12px #38bdf8,0 0 32px #38bdf8}50%{text-shadow:0 0 24px #a78bfa,0 0 64px #a78bfa}}@keyframes floatCard{0%,100%{transform:translateY(0)}50%{transform:translateY(-18px)}}.glow-title{animation:neonGlow 1.6s ease-in-out infinite}.float-card{animation:floatCard 2.4s ease-in-out infinite}"}},
        {"tool": "edit_page", "args": {"pageIndex": 1, "actions": [
            {"action": "setText", "selector": "h1", "text": "AI 原生：光影交互引擎"},
            {"action": "addClass", "selector": "h1", "className": "glow-title"},
            {"action": "setText", "selector": ".sub", "text": "Canvas 实时粒子星空 · 智能体通过 MCP 自动搭建与自检"}
        ]}},
        {"tool": "insert_page", "args": {"afterPageIndex": 1, "html": '''<section class="slide" style="background:linear-gradient(135deg,#0f172a,#1e1b4b)">
          <span class="badge">CHAPTER 02 · 实时物理画布</span>
          <h1>动态粒子星空 Canvas</h1>
          <canvas id="starCanvas" width="1100" height="460" style="display:block;margin-top:20px;border-radius:20px;background:rgba(15,23,42,.7);box-shadow:0 0 50px rgba(56,189,248,.18)"></canvas>
          <div class="float-card" style="position:absolute;right:90px;top:90px;width:220px;height:120px;border-radius:24px;background:linear-gradient(135deg,rgba(56,189,248,.35),rgba(168,85,247,.35));backdrop-filter:blur(8px);border:1px solid rgba(255,255,255,.25);display:flex;align-items:center;justify-content:center;font-size:28px;font-weight:700" id="fpsCard">FPS: --</div>
          <script>
            (function(){
              window.__starFrames = 0;
              var cv = document.getElementById('starCanvas');
              if(!cv) return;
              var ctx = cv.getContext('2d');
              var stars = [];
              for(var i=0;i<120;i++) stars.push({x:Math.random()*1100, y:Math.random()*460, vx:(Math.random()-0.5)*2.4, vy:(Math.random()-0.5)*2.4, r:1+Math.random()*2.8});
              function draw(){
                window.__starFrames++;
                ctx.clearRect(0,0,1100,460);
                for(var j=0;j<stars.length;j++){
                  var s=stars[j]; s.x+=s.vx; s.y+=s.vy;
                  if(s.x<0||s.x>1100)s.vx*=-1; if(s.y<0||s.y>460)s.vy*=-1;
                  ctx.fillStyle='hsl('+(190+(s.x%90))+',95%,70%)';
                  ctx.beginPath(); ctx.arc(s.x,s.y,s.r,0,Math.PI*2); ctx.fill();
                }
                var card=document.getElementById('fpsCard'); if(card) card.textContent='帧数: '+window.__starFrames;
                requestAnimationFrame(draw);
              }
              draw();
            })();
          </script>
        </section>'''}},
        {"tool": "insert_page", "args": {"afterPageIndex": 3, "html": '<section class="slide"><span class="badge">CHAPTER 03</span><h1>总结与展望</h1><p class="sub">由 MCP 工具链自动构建</p></section>'}},
    ]
    pre_batch_cards = ev("document.querySelectorAll('#pages .pageCard').length")
    print('Pre-batch card count:', pre_batch_cards)
    _, b_res, _ = call_tool("batch", {"steps": deck_steps, "label": "搭建三页特效课件"}, timeout=60)
    check("batch 一步搭建 3 页带动画/Canvas/脚本的课件成功并合并为一次撤销", b_res and b_res.get("ok") and b_res.get("executed") == 5 and "1 条撤销" in b_res.get("message", ""), b_res)

    pages_info = ev("({count:document.querySelectorAll('#pages .pageCard').length, pos:document.getElementById('position').textContent})")
    check("工作台左侧卡片数同步为 4 页（原2页+插入2页）", pages_info and pages_info.get("count") == 4, pages_info)

    # 3. Atomic rollback test: batch with intentional failure in step 2 -> entire batch reverted
    _, before_rb, _ = call_tool("get_page_html", {"pageIndex": 1})
    html_before_rb = (before_rb or {}).get("html", "")
    _, fail_b, _ = call_tool("batch", {"steps": [
        {"tool": "edit_page", "args": {"pageIndex": 1, "actions": [{"action": "setText", "selector": "h1", "text": "应该被回滚的标题"}]}},
        {"tool": "edit_page", "args": {"pageIndex": 1, "actions": [{"action": "setText", "selector": ".totally-nonexistent-xyz-class", "text": "不会匹配"}]}},
    ]})
    time.sleep(1.0)
    _, after_rb, _ = call_tool("get_page_html", {"pageIndex": 1})
    html_after_rb = (after_rb or {}).get("html", "")
    check("batch 任一步失败自动整体回滚（页面 HTML 与失败前逐字一致）", fail_b and fail_b.get("ok") is False and html_before_rb == html_after_rb, {"failOk": fail_b.get("ok"), "equal": html_before_rb == html_after_rb})

    # 4. Undo single batch reverts everything to pre-batch initial page
    _, undo_res, _ = call_tool("undo", {})
    time.sleep(1.5)
    after_undo_count = ev("document.querySelectorAll('#pages .pageCard').length")
    check("一次 undo 把刚才 5 步批量搭建全部回退（页数回到批量前）", isinstance(after_undo_count, int) and after_undo_count == pre_batch_cards, {"after": after_undo_count, "pre": pre_batch_cards})
    # Redo not needed; rebuild via batch again to continue tests
    call_tool("batch", {"steps": deck_steps, "label": "再次搭建三页特效课件"}, timeout=60)
    time.sleep(1.5)

    # 5. eval_in_live: verify JS & Canvas script actually run with zero exceptions in headless engine
    _, ev_res, _ = call_tool("eval_in_live", {"pageIndex": 2, "waitMs": 1200, "expression": "({frames: window.__starFrames, hasCanvas: !!document.getElementById('starCanvas')})"}, timeout=60)
    check("eval_in_live：无头引擎真实执行粒子 Canvas 脚本，__starFrames 持续增长且无 JS 报错", ev_res and ev_res.get("ok") and isinstance(ev_res.get("value", {}).get("frames"), int) and ev_res["value"]["frames"] > 10 and not ev_res.get("consoleErrors"), ev_res)

    # 6. capture_screenshot live twice (page 2 at 400ms and 1100ms) -> verify native image blocks & frames differ!
    _, shot_m1, imgs1 = call_tool("capture_screenshot", {"mode": "live", "pageIndex": 2, "width": 1600, "height": 900, "waitMs": 500}, timeout=60)
    _, shot_m2, imgs2 = call_tool("capture_screenshot", {"mode": "live", "pageIndex": 2, "width": 1600, "height": 900, "waitMs": 1300}, timeout=60)
    print("DEBUG shot_m1:", shot_m1); check("capture_screenshot(mode=live) 返回原生 MCP image/png 图片块", bool(imgs1) and imgs1[0].get("mimeType") == "image/png" and len(imgs1[0].get("data", "")) > 5000, shot_m1)
    import base64
    p_shot1 = os.path.join(out_dir, "live_p2_t1.png")
    p_shot2 = os.path.join(out_dir, "live_p2_t2.png")
    open(p_shot1, "wb").write(base64.b64decode(imgs1[0]["data"]))
    open(p_shot2, "wb").write(base64.b64decode(imgs2[0]["data"]))
    h1 = hashlib.md5(imgs1[0]["data"].encode()).hexdigest()
    h2 = hashlib.md5(imgs2[0]["data"].encode()).hexdigest()
    check("两次不同时刻的 live 截图内容不同（证明 CSS 动画与 Canvas 粒子特效真实在动）", h1 != h2)

    # Screenshot page 1 (glow title + gradient) and mobile viewport test
    _, _, imgs_p1 = call_tool("capture_screenshot", {"mode": "live", "pageIndex": 1, "width": 1600, "height": 900, "waitMs": 600}, timeout=60)
    if imgs_p1:
        open(os.path.join(out_dir, "live_p1.png"), "wb").write(base64.b64decode(imgs_p1[0]["data"]))
    _, _, imgs_mobile = call_tool("capture_screenshot", {"mode": "live", "pageIndex": 1, "width": 390, "height": 844, "waitMs": 400}, timeout=60)
    check("多分辨率自适应截图（手机竖屏 390×844）正常返回图片", bool(imgs_mobile) and len(imgs_mobile[0]["data"]) > 3000)

    # 7. Canvas screenshot via workbench bridge (mode=canvas)
    _, cv_meta, cv_imgs = call_tool("capture_screenshot", {"mode": "canvas", "pageIndex": 1}, timeout=60)
    check("工作台画布截图 mode=canvas 正常返回图片块", bool(cv_imgs) and len(cv_imgs[0]["data"]) > 2000, cv_meta)

    # 8. Selector-scoped screenshot (live mode crop to #starCanvas)
    _, sel_meta, sel_imgs = call_tool("capture_screenshot", {"mode": "live", "pageIndex": 2, "selector": "#starCanvas", "width": 1600, "height": 900, "waitMs": 400}, timeout=60)
    check("指定 CSS 选择器局部截图（只截 Canvas 区域）正常返回", bool(sel_imgs), sel_meta)
    if sel_imgs:
        open(os.path.join(out_dir, "live_canvas_element.png"), "wb").write(base64.b64decode(sel_imgs[0]["data"]))

    # 9. manage_page duplicate / move / reorder
    _, dup_r, _ = call_tool("manage_page", {"action": "duplicate", "pageIndex": 1})
    check("manage_page duplicate 克隆页成功（4->5页）", dup_r and dup_r.get("ok") and dup_r.get("pageCount") == 5, dup_r)
    _, del_r, _ = call_tool("manage_page", {"action": "delete", "pageIndex": 2})  # removes the clone inserted at position 2
    check("manage_page delete 删除刚克隆的页成功（5->4页）", del_r and del_r.get("ok") and del_r.get("pageCount") == 4, del_r)

    # 10. open_preview / close_preview on author workbench
    _, op_r, _ = call_tool("open_preview", {"pageIndex": 2, "runScripts": True})
    time.sleep(1.2)
    pv_st = ev("""(()=>{
      const p=document.getElementById('player');
      const f=p.querySelector('#theater iframe');
      let hasCanvas=false, scriptCount=0, frameTicks=-1;
      try{hasCanvas=!!f.contentDocument.getElementById('starCanvas');scriptCount=f.contentDocument.querySelectorAll('script').length}catch(e){}
      return {playerOpen:p&&p.open, hasIframe:!!f, hasCanvas, scriptCount};
    })()""")
    check("open_preview 在作者界面打开实时预览且包含页面 Canvas 与脚本", op_r and op_r.get("ok") and pv_st and pv_st.get("playerOpen") and pv_st.get("hasCanvas"), pv_st)
    call_tool("close_preview", {})
    time.sleep(0.4)
    check("close_preview 正常关闭预览窗口", ev("!document.getElementById('player').open") is True)

    # 11. Save to specified path (no dialog) -> verify exported HTML runs scripts standalone without CSP script-src 'none'
    save_target = os.path.join(out_dir, "standalone_fx_export.html")
    _, sv_r, _ = call_tool("save_workbench", {"saveAsPath": save_target})
    check("save_workbench(saveAsPath=...) 无弹窗直接保存成功", sv_r and sv_r.get("ok") and os.path.exists(save_target), sv_r)
    saved_content = open(save_target, encoding="utf-8").read()
    check("导出的 HTML 完整保留 <script> 脚本且不含 script-src 'none' 阻断 meta", "starCanvas" in saved_content and "requestAnimationFrame" in saved_content and "script-src 'none'" not in saved_content, len(saved_content))

    # 12. Run the SAVED standalone HTML file directly in headless via eval_in_live(html=saved_content) to prove exported file works out-of-the-box
    _, exp_ev, _ = call_tool("eval_in_live", {"html": saved_content, "waitMs": 1000, "expression": "({starFrames: window.__starFrames||0, titleText: (document.querySelector('h1')||{}).textContent||''})"}, timeout=60)
    check("导出的独立 HTML 直接加载运行：脚本真实运行、零脚本错误", exp_ev and isinstance(exp_ev.get("value", {}).get("starFrames"), int) and exp_ev["value"]["starFrames"] > 10 and not exp_ev.get("consoleErrors"), exp_ev)

    print("E2E screenshots & export dir:", out_dir, flush=True)
finally:
    try:
        mcp_proc.stdin.close()
    except Exception: pass
    try:
        mcp_proc.wait(timeout=5)
    except Exception:
        mcp_proc.kill()
    subprocess.run(["taskkill", "/PID", str(app_proc.pid), "/T", "/F"], capture_output=True)
    # Also kill any leftover headless msedge spawned by our MCP server (userDataDir prefix cw_mcp_headless_)
    subprocess.run(["powershell", "-NoProfile", "-Command", f"Get-CimInstance Win32_Process -Filter \"Name='msedge.exe'\" | Where-Object {{ $_.CommandLine -like '*cw_mcp_headless_*' }} | ForEach-Object {{ Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }}"], capture_output=True)
    if old_bp_content is not None:
        open(bp_file, "wb").write(old_bp_content)
    time.sleep(0.3)
    shutil.rmtree(prof, ignore_errors=True)

print(f"\nMCP PRO E2E SUMMARY: {len(passed)} passed, {len(failed)} failed.")
if failed:
    raise SystemExit(1)
