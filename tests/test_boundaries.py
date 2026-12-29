# -*- coding: utf-8 -*-
"""30 real-world HTML boundary scenarios against v1.5.0 candidate build (runs minimized, never touches user files)."""
import base64, ctypes, json, os, shutil, subprocess, sys, tempfile, time, urllib.request
sys.stdout.reconfigure(errors="replace")
import websocket
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_env

EXE = test_env.get_exe_path()
RED_DOT_B64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="

SCENARIOS = [
    ("S01_mixed_parents", '<!doctype html><html><body><section class="slide"><h1>第一页A</h1></section><div class="wrapper"><section class="slide"><h1>第二页B</h1></section></div><section class="slide"><h1>第三页C</h1></section></body></html>',
     3, "第二页B", 1),
    ("S02_custom_class_div", '<!doctype html><html><body><div class="screen"><h1>屏幕一 Alpha</h1></div><div class="screen"><h1>屏幕二 Beta</h1></div><div class="screen"><h1>屏幕三 Gamma</h1></div></body></html>',
     3, "屏幕二 Beta", 1),
    ("S03_template_overview", '<!doctype html><html><body><template id="tpl"><section class="slide"><h1>模板别算</h1></section></template><main id="slides"><section class="slide"><h1>真第1页</h1></section><section class="slide"><h1>真第2页</h1></section><section class="slide"><h1>真第3页</h1></section></main><div id="overview" style="display:none"><section class="slide"><h1>总览副本1</h1></section><section class="slide"><h1>总览副本2</h1></section></div></body></html>',
     3, "真第2页", 1),
    ("S04_dialog_sections", '<!doctype html><html><body><section class="page"><h1>正文页一</h1></section><section class="page"><h1>正文页二</h1></section><section class="dialog" role="dialog" style="display:none"><h1>弹窗设置面板</h1></section></body></html>',
     2, "正文页二", 1),
    ("S05_display_none_class", '<!doctype html><html><head><style>.chapter{display:none;padding:40px}.chapter.active{display:block}</style></head><body><div class="chapter"><h1>章节一内容</h1></div><div class="chapter"><h1>章节二隐藏内容</h1></div><div class="chapter"><h1>章节三隐藏内容</h1></div></body></html>',
     3, "章节二隐藏内容", 1),
    ("S06_transform_centered", '<!doctype html><html><head><style>body{margin:0;background:#111}.stage{position:relative;width:1600px;height:900px}.s{position:absolute;left:50%;top:50%;width:1280px;height:720px;transform:translate(-50%,-50%);background:#1d4ed8;color:#fff;padding:60px}</style></head><body><div class="stage"><div class="s" id="s1"><h1>居中第1页</h1></div><div class="s" id="s2"><h1>居中第2页</h1></div><div class="s" id="s3"><h1>居中第3页</h1></div></div></body></html>',
     3, "居中第2页", 1),
    ("S07_reveal_fragment", '<!doctype html><html><head><style>.slides>section{display:none}.slides>section.present{display:block}.fragment{opacity:0;visibility:hidden}.fragment.visible{opacity:1}</style></head><body><div class="reveal"><div class="slides"><section><h1 class="fragment">第一页标题</h1><p class="fragment">第一页要点</p></section><section><h1 class="fragment">第二页标题</h1><p class="fragment">第二页要点</p></section></div></div></body></html>',
     2, "第二页要点", 1),
    ("S08_swiper", '<!doctype html><html><head><style>.swiper-slide{width:800px;height:450px;opacity:0;transform:translate3d(-800px,0,0)}.swiper-slide-active{opacity:1;transform:none}</style></head><body><div class="swiper"><div class="swiper-wrapper"><div class="swiper-slide"><h1>轮播第1屏</h1></div><div class="swiper-slide"><h1>轮播第2屏</h1></div><div class="swiper-slide"><h1>轮播第3屏</h1></div></div></div></body></html>',
     3, "轮播第2屏", 1),
    ("S09_local_img", '<!doctype html><html><body><section class="slide" style="width:960px;height:540px"><h1>带图第一页</h1><img src="red_dot.png" style="width:100px;height:100px"><p>正文</p></section><section class="slide" style="width:960px;height:540px"><h1>第二页</h1></section></body></html>',
     2, "带图第一页", 0),
    ("S10_https_img", '<!doctype html><html><body><section class="slide" style="width:960px;height:540px"><h1>网图第一页</h1><img src="https://example.com/pic.png" style="width:100px"><p>正文</p></section><section class="slide" style="width:960px;height:540px"><h1>第二页</h1></section></body></html>',
     2, "网图第一页", 0),
    ("S11_articles", '<!doctype html><html><body><article><h2>文章一标题</h2><p>' + '正文。'*80 + '</p></article><article><h2>文章二标题</h2><p>' + '正文。'*80 + '</p></article><article><h2>文章三标题</h2><p>' + '正文。'*80 + '</p></article></body></html>',
     3, "文章二标题", 1),
    ("S12_li_slides", '<!doctype html><html><body><ul class="slides"><li style="width:800px;height:450px;list-style:none"><h1>列表第1页</h1></li><li style="width:800px;height:450px;list-style:none"><h1>列表第2页</h1></li><li style="width:800px;height:450px;list-style:none"><h1>列表第3页</h1></li></ul></body></html>',
     3, "列表第2页", 1),
    ("S13_iframe_srcdoc", '<!doctype html><html><body><section class="slide" style="width:960px;height:540px"><h1>嵌入图表页</h1><iframe srcdoc="&lt;h2&gt;内嵌图表标题&lt;/h2&gt;" style="width:600px;height:200px"></iframe></section><section class="slide" style="width:960px;height:540px"><h1>第二页</h1></section></body></html>',
     2, "嵌入图表页", 0),
    ("S14_js_dynamic", '<!doctype html><html><body><div id="app"></div><script>const data=[{t:"动态页一"},{t:"动态页二"},{t:"动态页三"}];const app=document.getElementById("app");data.forEach((d,i)=>{const s=document.createElement("section");s.className="slide";s.style.width="960px";s.style.height="540px";s.style.display=i===0?"block":"none";s.innerHTML="<h1>"+d.t+"</h1>";app.appendChild(s)});</script></body></html>',
     3, "动态页二", 1),
    ("S15_tab_pane", '<!doctype html><html><head><style>.tab-pane{display:none}.tab-pane.active{display:block}</style></head><body><div class="tab-pane active" id="t1"><h1>标签一</h1></div><div class="tab-pane" id="t2"><h1>标签二</h1></div><div class="tab-pane" id="t3"><h1>标签三</h1></div></body></html>',
     3, "标签二", 1),
    ("S16_nested_slides", '<!doctype html><html><body><div class="slide-outer"><section class="slide"><h1>内层第1页</h1></section><section class="slide"><h1>内层第2页</h1></section></div><section class="slide"><h1>外层第3页</h1></section></body></html>',
     3, "内层第2页", 1),
    ("S17_100_pages", '<!doctype html><html><body>' + ''.join(f'<section class="slide" style="width:1280px;height:720px"><h1>Stress页{i}</h1></section>' for i in range(1, 101)) + '</body></html>',
     100, "Stress页67", 66),
    ("S18_dark_abs", '<!doctype html><html><head><style>:root{--bg:#0f172a;--fg:#f8fafc}.deck{display:block;position:relative;width:960px;height:540px}.deck>section{width:960px;height:540px;background:var(--bg);color:var(--fg);padding:40px;position:absolute;top:0;left:0;display:none}.deck>section.on{display:block}</style></head><body><div class="deck"><section class="on"><h1>暗色第1页</h1></section><section><h1>暗色第2页</h1></section></div></body></html>',
     2, "暗色第2页", 1),
    ("S19_nav_footer", '<!doctype html><html><body><nav><a href="#">首页</a></nav><section class="lesson"><h1>课程第一节</h1></section><section class="lesson"><h1>课程第二节</h1></section><footer><p>版权页脚信息</p></footer></body></html>',
     2, "课程第二节", 1),
    ("S20_unique_uids_load", '<!doctype html><html><body><section class="slide" style="width:960px;height:540px" data-wb-uid="dup_uid"><h1>原页面</h1></section><section class="slide" style="width:960px;height:540px"><h1>第二页</h1></section></body></html>',
     2, "第二页", 1),
    # --- NEW boundary scenarios S23..S30 ---
    ("S23_bootstrap_carousel", "Bootstrap 轮播 .carousel-item（active 才显示）",
     '<!doctype html><html><head><style>.carousel-item{display:none}.carousel-item.active{display:block}</style></head><body><div id="car" class="carousel"><div class="carousel-inner"><div class="carousel-item active"><h1>轮播图第一页</h1></div><div class="carousel-item"><h1>轮播图第二页</h1></div><div class="carousel-item"><h1>轮播图第三页</h1></div></div></div></body></html>',
     3, "轮播图第二页", 1),
    ("S24_tailwind_hidden", "Tailwind 隐藏类 hidden + block 切换",
     '<!doctype html><html><head><style>.hidden{display:none}</style></head><body><main><section class="page-card hidden"><h1>Tailwind第1页</h1></section><section class="page-card hidden"><h1>Tailwind第2页</h1></section><section class="page-card"><h1>Tailwind第3页</h1></section></main></body></html>',
     3, "Tailwind第2页", 1),
    ("S25_horizontal_track", "横向滚动长轨道 transform:translateX(-300vw) 切页",
     '<!doctype html><html><head><style>body{margin:0;overflow:hidden}.track{display:flex;width:300vw;transform:translateX(-100vw)}.panel{width:100vw;height:100vh;flex:none;padding:50px}</style></head><body><div class="track"><div class="panel"><h1>横移第1屏</h1></div><div class="panel"><h1>横移第2屏</h1></div><div class="panel"><h1>横移第3屏</h1></div></div></body></html>',
     3, "横移第2屏", 1),
    ("S26_fragment_html_snippet", "无 html/head/body 标签的纯 HTML 片段（直接粘贴代码）",
     '<section class="slide" style="width:800px;height:450px"><h1>片段第1页</h1></section><section class="slide" style="width:800px;height:450px"><h1>片段第2页</h1></section>',
     2, "片段第2页", 1),
    ("S27_single_slide_plus_sections", "只有 1 个 .slide 封面 + 其余是 section（混合结构不应只识别 1 页）",
     '<!doctype html><html><body><section class="slide"><h1>封面唯一slide</h1></section><section><h1>章节二</h1></section><section><h1>章节三</h1></section></body></html>',
     3, "章节二", 1),
    ("S28_hidden_attr_pages", "HTML 原生 hidden 属性控制页面切换",
     '<!doctype html><html><body><div class="page" hidden><h1>隐藏属性第1页</h1></div><div class="page" hidden><h1>隐藏属性第2页</h1></div><div class="page"><h1>当前第3页</h1></div></body></html>',
     3, "隐藏属性第2页", 1),
    ("S29_300_pages_stress", "300 页大型课件分页与切页稳定性",
     '<!doctype html><html><body>' + ''.join(f'<section class="slide" style="width:960px;height:540px;padding:30px"><h1>大页码 {i}</h1></section>' for i in range(1, 301)) + '</body></html>',
     300, "大页码 240", 239),
    ("S30_stage_child_divs_short_cls", "舞台内自定义短类名 div.s（不在预置词库里）",
     '<!doctype html><html><body><div id="stage" style="position:relative;width:1280px;height:720px"><div class="s" style="position:absolute;inset:0"><h1>舞台短类1</h1></div><div class="s" style="position:absolute;inset:0"><h1>舞台短类2</h1></div><div class="s" style="position:absolute;inset:0"><h1>舞台短类3</h1></div></div></body></html>',
     3, "舞台短类2", 1),
]

def run_tests(exe):
    tmp = tempfile.mkdtemp(prefix="cw_bnd2_")
    prof = tempfile.mkdtemp(prefix="cw_bnd2_prof_")
    open(os.path.join(tmp, "red_dot.png"), "wb").write(base64.b64decode(RED_DOT_B64))
    gbk_file = os.path.join(tmp, "gbk_fixture.html")
    gbk_text = '<!DOCTYPE html><html><head><meta charset="gbk"></head><body><section class="slide"><h1>中文编码第一页</h1></section><section class="slide"><h1>中文编码第二页</h1></section></body></html>'
    open(gbk_file, "wb").write(gbk_text.encode("gbk"))

    port = "19752"
    env = os.environ.copy()
    env["CW_ALLOW_MULTI_INSTANCE"] = "1"
    env["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = f"--remote-debugging-port={port} --user-data-dir={prof}"
    proc = subprocess.Popen([exe], env=env)
    try:
        ws_url = None
        for _ in range(80):
            time.sleep(0.3)
            try:
                with urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=1) as r:
                    pages = [t for t in json.loads(r.read().decode()) if t.get("type") == "page" and "app.html" in t.get("url", "")]
                if pages:
                    ws_url = pages[0]["webSocketDebuggerUrl"]; break
            except Exception:
                pass
        for _ in range(20):
            hwnd = ctypes.windll.user32.FindWindowW(None, "课件工作台")
            if hwnd:
                ctypes.windll.user32.ShowWindow(ctypes.c_void_p(hwnd), 6)
                break
            time.sleep(0.1)

        ws = websocket.create_connection(ws_url, timeout=20, suppress_origin=True)
        seq = [0]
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
        time.sleep(3.5)

        results = []
        for entry in SCENARIOS:
            if isinstance(entry[1], str) and entry[1].lstrip().startswith('<'):
                sid, html, exp_pages, exp_kw, page_k = entry[:5]
                label = sid
            else:
                sid, label, html, exp_pages, exp_kw, page_k = entry[:6]
            ev(f"window.__desktopOpenContent({json.dumps(html)}, '{sid}.html', false, {json.dumps(os.path.join(tmp, sid + '.html'))})")
            wtime = 2.0
            if sid == "S14_js_dynamic": wtime = 8.5
            elif sid in ("S17_100_pages", "S29_300_pages_stress"): wtime = 4.5
            time.sleep(wtime)
            st = ev("({cards:document.querySelectorAll('.pageCard').length, pos:document.getElementById('position').textContent, kind:document.getElementById('kind').textContent})")
            cards = st.get("cards") if isinstance(st, dict) else None
            ok_pages = (cards == exp_pages)
            ok_kw = False
            detail_canvas = None
            if ok_pages and 0 <= page_k < (cards or 0):
                ev(f"document.querySelectorAll('.pageCard')[{page_k}].click()")
                time.sleep(2.2 if sid in ("S09_local_img", "S10_https_img", "S13_iframe_srcdoc") else 1.4)
                cst = ev("""(()=>{
                  const d=document.getElementById('screen').contentDocument;
                  const scr=document.getElementById('screen').getBoundingClientRect();
                  const kw=%s;
                  const all=[...d.querySelectorAll('h1,h2,h3,h4,p,section,article,li')];
                  const match=all.find(e=>e.textContent.includes(kw));
                  let visible=false, inViewport=false, rect=null, dispReason='';
                  if(match){
                    let vis=true, cur=match;
                    while(cur&&cur!==d.documentElement){
                      const cs=getComputedStyle(cur);
                      if(cs.display==='none'||cs.visibility==='hidden'||parseFloat(cs.opacity||'1')<0.5){vis=false;dispReason=cs.display+'/'+cs.visibility+'/'+cs.opacity+' on '+cur.tagName+'.'+cur.className;break}
                      cur=cur.parentElement;
                    }
                    const r=match.getBoundingClientRect();
                    visible=vis&&r.width>5&&r.height>5;
                    inViewport=visible && (r.left+scr.left)>=scr.left-25 && (r.left+scr.left)<scr.right+25 && (r.top+scr.top)>=scr.top-25 && (r.top+scr.top)<scr.bottom+25;
                    rect=[Math.round(r.left),Math.round(r.top),Math.round(r.width),Math.round(r.height)];
                  }
                  return {visible, inViewport, rect, dispReason};
                })()""" % json.dumps(exp_kw))
                detail_canvas = cst
                ok_kw = isinstance(cst, dict) and cst.get("visible") and cst.get("inViewport")

            extra_ok = True
            extra_note = ""
            if sid == "S09_local_img":
                imgs = ev("Array.from(document.getElementById('screen').contentDocument.querySelectorAll('img')).map(i=>({src:i.getAttribute('src'),w:i.naturalWidth}))")
                extra_ok = bool(imgs) and imgs[0]["src"] and imgs[0]["src"].startswith("data:image/")
                extra_note = f"local img resolved={extra_ok}"
            elif sid == "S10_https_img":
                imgs = ev("Array.from(document.getElementById('screen').contentDocument.querySelectorAll('img')).map(i=>i.getAttribute('src'))")
                extra_ok = bool(imgs) and bool(imgs[0]) and (imgs[0] == "https://example.com/pic.png" or imgs[0].startswith("data:image/"))
                extra_note = f"https img kept={extra_ok}"
            elif sid == "S13_iframe_srcdoc":
                ifr = ev("(()=>{const f=document.getElementById('screen').contentDocument.querySelector('iframe');return f?(f.getAttribute('srcdoc')||''):null})()")
                extra_ok = bool(ifr) and "内嵌图表标题" in ifr
                extra_note = f"iframe srcdoc kept={extra_ok}"

            passed = ok_pages and ok_kw and extra_ok
            results.append((sid, passed))
            print(f"  {'PASS' if passed else 'FAIL'} {sid} ({label}): cards={cards} (exp {exp_pages}), canvas={detail_canvas}, {extra_note}", flush=True)

        # S21 GBK
        gbk_html_decoded = open(gbk_file, encoding="gbk").read()
        ev(f"window.__desktopOpenContent({json.dumps(gbk_html_decoded)}, 'gbk_fixture.html', false)")
        time.sleep(2.0)
        gbk_ok = ev("document.getElementById('screen').contentDocument.body.innerText.includes('中文编码第一页')") and ev("document.querySelectorAll('.pageCard').length") == 2
        results.append(("S21_gbk", gbk_ok))
        print(f"  {'PASS' if gbk_ok else 'FAIL'} S21_gbk_chinese", flush=True)

        # S22 duplicate UID
        html_dup = '<!doctype html><html><body><section class="slide" data-wb-uid="dup1"><h1>页1</h1></section><section class="slide" data-wb-uid="dup1"><h1>页2</h1></section></body></html>'
        ev(f"window.__desktopOpenContent({json.dumps(html_dup)}, 'dup.html', false)")
        time.sleep(2.0)
        uids = ev("window.__annoStructuredList().map(p=>p.pageId)")
        dup_ok = isinstance(uids, list) and len(uids) == 2 and uids[0] != uids[1]
        results.append(("S22_dup_uids", dup_ok))
        print(f"  {'PASS' if dup_ok else 'FAIL'} S22_duplicate_uids_distinct: uids={uids}", flush=True)

        passed_cnt = sum(1 for r in results if r[1])
        print(f"\nV2 SUMMARY: {passed_cnt} / {len(results)} passed, {len(results)-passed_cnt} failed.")
        return results
    finally:
        subprocess.run(["taskkill", "/PID", str(proc.pid), "/T", "/F"], capture_output=True)
        time.sleep(0.4)
        shutil.rmtree(tmp, ignore_errors=True)
        shutil.rmtree(prof, ignore_errors=True)

if __name__ == "__main__":
    run_tests(EXE)
