/* ===================== 多窗口独立并存支持 (wb_multiwindow.js) =====================
 * - 顶部常驻「新窗口」下拉按钮（支持：新建空白项目到新窗口 / 打开 HTML 到新窗口）
 * - 原窗口内容原封不动，不被替换或清空；新窗口独立进程、独立数据、独立 MCP 桥接端口。
 * - 工具栏右上角显示窗口短编号徽标（如「窗口 2」），悬停查看窗口 ID，点击激活本窗口供 AI 识别。
 */
(()=>{
 const $=id=>document.getElementById(id);

 function hostReq(type,fields,timeoutMs){
  return new Promise(resolve=>{
   if(!window.chrome||!window.chrome.webview){resolve(null);return}
   const reqId='mw_'+Date.now()+'_'+Math.floor(Math.random()*99999);
   const timer=setTimeout(()=>{window.chrome.webview.removeEventListener('message',h);resolve(null)},timeoutMs||30000);
   const h=e=>{
    let m=e.data;if(typeof m==='string'){try{m=JSON.parse(m)}catch(_){return}if(typeof m==='string'){try{m=JSON.parse(m)}catch(_){return}}}
    if(m&&m.__cwReply===reqId){
     clearTimeout(timer);window.chrome.webview.removeEventListener('message',h);
     let p=m.payload;if(typeof p==='string'){try{p=JSON.parse(p)}catch(_){}}
     resolve(p);
    }
   };
   window.chrome.webview.addEventListener('message',h);
   window.chrome.webview.postMessage(Object.assign({type:type,reqId:reqId},fields||{}));
  });
 }

 async function openBlankInNewWindow(){
  const r=await hostReq('openNewWindowReq',{filePath:''},10000);
  if(r&&r.ok){try{note('已在新窗口打开空白项目，当前窗口保持不变')}catch(_){}}
  else{try{note('打开新窗口失败：'+((r&&r.error)||'未知错误'))}catch(_){}}
 }

 async function openHtmlInNewWindow(){
  // Pick an HTML file using existing native picker (NativePickHtml returns content+path+name), then spawn a NEW window with that file path
  const res=await hostReq('pickReq',{},120000);
  if(!res||!res.path){
   if(res&&res.error)try{note('选择文件失败：'+res.error)}catch(_){}
   return;
  }
  const r=await hostReq('openNewWindowReq',{filePath:res.path},10000);
  if(r&&r.ok){try{note('已在新窗口打开「'+res.name+'」，当前窗口不受影响')}catch(_){}}
  else{try{note('打开新窗口失败：'+((r&&r.error)||'未知错误'))}catch(_){}}
 }

 function injectCss(){
  if(document.getElementById('__cwMwCss'))return;
  const st=document.createElement('style');st.id='__cwMwCss';
  st.textContent=[
   'header #btnNewWindow{border-color:transparent!important;background:#fff!important;color:#405651!important;display:inline-flex!important;align-items:center;gap:5px;height:36px!important;min-height:36px!important;font-size:13px!important;padding:0 11px!important;border-radius:7px!important;flex:none!important;box-shadow:none!important;margin:0!important}',
   'header #btnNewWindow:hover{background:#f3f7f5!important;color:#173e35!important}',
   'header #btnNewWindow svg.icon{width:16px!important;height:16px!important;display:block!important;flex:none!important}',
   'body.home header #btnNewWindow{display:inline-flex!important}',
   '#cwWinBadge{display:inline-flex!important;align-items:center;font-size:11px;font-weight:600;color:#4b7d70;background:#eef7f3;border:1px solid #d3ebe1;border-radius:6px;padding:0 7px!important;height:22px!important;line-height:1;white-space:nowrap;width:auto!important;min-width:0!important;max-width:none!important;cursor:default;flex:none!important;user-select:none;box-sizing:border-box}',
   '#cwWinMenu{position:fixed;z-index:1000002;width:260px;background:#fff;border:1px solid #d6e5de;border-radius:11px;box-shadow:0 12px 34px rgba(12,45,38,.18);padding:6px;display:none;font-family:"Microsoft YaHei",system-ui,sans-serif}',
   '#cwWinMenu.open{display:block}',
   '#cwWinMenu button{display:flex;align-items:flex-start;gap:10px;width:100%;text-align:left;padding:10px 11px;border:0;background:transparent;border-radius:8px;cursor:pointer;color:#173e35;font-size:13px;line-height:1.4}',
   '#cwWinMenu button:hover{background:#eff7f3}',
   '#cwWinMenu button b{display:block;font-weight:600;font-size:13px}',
   '#cwWinMenu button small{display:block;font-size:11.5px;color:#6b877e;margin-top:2px;font-weight:400}',
   '#cwWinMenu .mIco{width:28px;height:28px;border-radius:7px;background:#eaf6f0;color:#096859;display:flex;align-items:center;justify-content:center;flex:none;font-weight:700;font-size:15px}'
  ].join('\n');
  document.head.appendChild(st);
 }

 function closeWinMenu(){const m=$('cwWinMenu');if(m)m.classList.remove('open')}

 function mount(){
  injectCss();
  const hdr=document.querySelector('header');if(!hdr)return;
  if($('btnNewWindow'))return;
  const btn=document.createElement('button');
  btn.id='btnNewWindow';btn.type='button';
  btn.title='新开独立窗口（可一边改当前文件，一边在新窗口新建空白项目或打开另一个 HTML）';
  btn.setAttribute('aria-label','新窗口');
  btn.innerHTML='<svg class="icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="5" width="14" height="14" rx="2"/><path d="M7 3h12a2 2 0 0 1 2 2v12"/><path d="M10 12h4M12 10v4"/></svg><span>新窗口</span>';
  const helpBtn=$('help');
  if(helpBtn&&helpBtn.parentNode===hdr)hdr.insertBefore(btn,helpBtn);
  else hdr.appendChild(btn);

  btn.onclick=e=>{
   e.stopPropagation();
   let m=$('cwWinMenu');
   if(!m){
    m=document.createElement('div');m.id='cwWinMenu';m.setAttribute('role','menu');
    m.innerHTML=[
     '<button type="button" id="cwMwBlankBtn"><div class="mIco">＋</div><div><b>新建空白项目（新窗口）</b><small>另开新窗口从零搭建，当前窗口内容保持不变</small></div></button>',
     '<button type="button" id="cwMwHtmlBtn"><div class="mIco">↗</div><div><b>打开 HTML 到新窗口…</b><small>两个文件并排同时改、互不影响</small></div></button>'
    ].join('');
    document.body.appendChild(m);
    m.querySelector('#cwMwBlankBtn').onclick=e=>{e.stopPropagation();closeWinMenu();openBlankInNewWindow()};
    m.querySelector('#cwMwHtmlBtn').onclick=e=>{e.stopPropagation();closeWinMenu();openHtmlInNewWindow()};
   }
   const isOpen=m.classList.contains('open');
   if(isOpen){m.classList.remove('open');return}
   const r=btn.getBoundingClientRect();
   m.style.top=Math.round(r.bottom+6)+'px';
   m.style.left=Math.max(8,Math.min(Math.round(r.left)-20,window.innerWidth-268))+'px';
   m.classList.add('open');
   setTimeout(()=>document.addEventListener('click',closeWinMenu,{once:true}),0);
  };

  // Badge showing window tag (e.g. 窗口 2) after title to match window title & help user tell windows apart
  if(!$('cwWinBadge')){
   const badge=document.createElement('span');badge.id='cwWinBadge';
   const mTag=(document.title||'').match(/\[窗口\s*([^\]]+)\]/);
   const tagText=mTag?('窗口 '+mTag[1].trim()):'窗口';
   badge.textContent=tagText;
   badge.title='当前窗口编号（窗口多开时，AI 可通过它识别并只修改这个窗口）';
   const homeBtn=$('homeBtn');
   if(homeBtn&&homeBtn.parentNode===hdr)homeBtn.after(badge);
   else hdr.prepend(badge);
   hostReq('getWindowIdentityReq',{},3000).then(r=>{
    if(r&&r.ok&&r.windowNum){badge.textContent='窗口 '+r.windowNum;badge.dataset.windowId=r.windowId||'';badge.title='当前窗口编号：窗口 '+r.windowNum+'（ID: '+(r.windowId||'')+'）';}
   });
   setInterval(()=>{},5000);
  }
 }

 // Also support AI calling open_workbench_window via bridge -> open blank or html path in a NEW window
 window.__cwOpenNewWindowFromAi=async function(htmlPath){
  const r=await hostReq('openNewWindowReq',{filePath:htmlPath||''},10000);
  return r&&r.ok;
 };

 // Expose in window.__multiWindowApi for tests & MCP
 window.__multiWindowApi={openBlank:openBlankInNewWindow,openHtml:openHtmlInNewWindow,mount,getIdentity:()=>hostReq('getWindowIdentityReq',{},3000)};

 mount();
 setInterval(mount,2000);
})();
