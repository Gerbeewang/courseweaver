/* ===================== Word 式「最近打开」列表 ===================== */
(()=>{
 let recentItems=[];

 // Helper: send request with reqId to C# host
 function hostReq(type,fields){
  return new Promise(resolve=>{
   if(!(window.chrome&&window.chrome.webview)){resolve(null);return}
   const reqId='rec_'+Math.random().toString(36).slice(2,10)+'_'+Date.now();
   const timer=setTimeout(()=>{window.chrome.webview.removeEventListener('message',onMsg);resolve(null)},15000);
   function onMsg(e){
    let raw=e.data,m=raw;
    if(typeof raw==='string'){try{m=JSON.parse(raw)}catch(_){return}if(typeof m==='string'){try{m=JSON.parse(m)}catch(_){return}}}
    if(m&&m.__cwReply===reqId){
     clearTimeout(timer);window.chrome.webview.removeEventListener('message',onMsg);
     let p=m.payload;if(typeof p==='string'){try{p=JSON.parse(p)}catch(_){}}
     resolve(p);
    }
   }
   window.chrome.webview.addEventListener('message',onMsg);
   window.chrome.webview.postMessage(Object.assign({type,reqId},fields||{}));
  });
 }

 // Also handle responses from native open (via action:'openHtml' with full path in m.extra):
 // Intercept native message to record local disk path into Recent when C# opens a file!
 function fmtRelativeTime(str){
  if(!str)return '';
  try{
   const d=new Date(String(str).replace(' ','T'));
   if(isNaN(d.getTime()))return str;
   const now=new Date();
   const diffSec=(now.getTime()-d.getTime())/1000;
   if(diffSec<60)return '刚刚';
   if(diffSec<3600)return Math.floor(diffSec/60)+' 分钟前';
   const sameDay=d.toDateString()===now.toDateString();
   if(sameDay)return '今天 '+String(str).slice(11,16);
   const yd=new Date(now.getTime()-86400000);
   if(d.toDateString()===yd.toDateString())return '昨天 '+String(str).slice(11,16);
   return String(str).slice(5,10)+' '+String(str).slice(11,16);
  }catch(_){return String(str)}
 }

 function dirnameShort(p){
  if(!p)return '';
  const s=String(p);
  const i=Math.max(s.lastIndexOf('\\'),s.lastIndexOf('/'));
  return i>0?s.slice(0,i):s;
 }

 function injectStyles(){
  if($('__recentStyles'))return;
  const st=document.createElement('style');st.id='__recentStyles';
  st.textContent=`
   /* Word-like start screen: two columns [最近打开 sidebar] + [新建/拖入 dropzone card] */
   body.home .landing{
    display:flex!important;align-items:stretch!important;justify-content:center!important;gap:28px!important;
    width:min(1120px,95vw)!important;max-width:1120px!important;margin:auto!important;padding:clamp(18px,3.5vh,44px) 0 16px!important;
    flex:none!important;
   }
   #recentPanel{
    flex:0 0 340px;width:340px;background:#ffffff;border:1px solid #d9e4da;border-radius:20px;
    box-shadow:0 2px 4px #18392d04,0 12px 38px #18392d09;padding:22px 18px 14px;display:flex;flex-direction:column;
    max-height:min(640px,calc(100vh - 170px));min-height:420px;box-sizing:border-box;position:relative;
   }
   #recentPanel:before{display:none!important}
   .recHeader{display:flex;align-items:center;justify-content:space-between;padding:0 4px 12px;border-bottom:1px solid #edf2ee;margin-bottom:10px}
   .recTitle{font-size:16px;font-weight:650;color:#123b34;display:flex;align-items:center;gap:8px;margin:0}
   .recTitle svg{color:#0b7d69;flex:none}
   .recClearBtn{font-size:12px;color:#6b827a;border:0;background:transparent;padding:4px 8px;border-radius:6px;cursor:pointer}
   .recClearBtn:hover{background:#f2f6f4;color:#ac3c2c}
   .recList{flex:1;overflow-y:auto;min-height:0;padding-right:4px;scrollbar-width:thin;scrollbar-color:#cbdcd3 transparent}
   .recItem{
    display:flex;align-items:flex-start;gap:11px;padding:11px 10px;border-radius:10px;cursor:pointer;
    transition:background .12s,border-color .12s;border:1px solid transparent;margin-bottom:4px;position:relative;
   }
   .recItem:hover{background:#eef8f3;border-color:#cdebe0}
   .recItem.recMissing{opacity:.58}
   .recItem.recMissing:hover{background:#faf3f0;border-color:#f3d1c7}
   .recIcon{
    flex:none;width:34px;height:40px;border-radius:7px;background:linear-gradient(160deg,#e8f6f0,#d4efe4);
    display:flex;align-items:center;justify-content:center;color:#0b7d69;border:1px solid #c7e6d8;margin-top:1px;position:relative;
   }
   .recIcon:after{content:'HTML';position:absolute;bottom:4px;font-size:8px;font-weight:700;letter-spacing:.2px}
   .recIcon svg{width:16px;height:16px;margin-bottom:7px}
   .recInfo{flex:1;min-width:0;display:flex;flex-direction:column;gap:3px}
   .recName{font-size:13.5px;font-weight:600;color:#173e35;line-height:1.35;overflow:hidden;text-overflow:ellipsis;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;word-break:break-all}
   .recItem:hover .recName{color:#075e50}
   .recDir{font-size:11px;color:#7a9189;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
   .recTime{font-size:11px;color:#4e7f71;display:flex;align-items:center;gap:6px}
   .recBadgeMissing{font-size:10px;color:#c2410c;background:#ffedd5;padding:1px 5px;border-radius:4px}
   .recRemoveBtn{
    flex:none;opacity:0;border:0;background:transparent;color:#8aa098;font-size:16px;line-height:1;
    width:24px;height:24px;border-radius:50%;cursor:pointer;display:flex;align-items:center;justify-content:center;transition:opacity .1s;
   }
   .recItem:hover .recRemoveBtn{opacity:1}
   .recRemoveBtn:hover{background:#fde8e4;color:#c5301d}
   .recEmpty{
    flex:1;display:flex;flex-direction:column;align-items:center;justify-content:center;text-align:center;
    color:#8a9f96;padding:28px 14px;font-size:13px;line-height:1.7;
   }
   .recEmpty svg{width:40px;height:40px;stroke:#c4d8cf;margin-bottom:10px}
   .recFootTip{font-size:11px;color:#8ba098;text-align:center;padding-top:10px;border-top:1px solid #f1f5f2;margin-top:8px}
   body.home #dropzone{flex:1 1 auto;max-width:620px;margin:0!important;display:flex!important}
   body.home .features{display:none!important}
   @media(max-width:920px){
    body.home .landing{flex-direction:column-reverse!important;align-items:center!important;gap:18px!important}
    #recentPanel{width:min(94%,620px)!important;max-width:620px!important;flex:none!important;min-height:0!important;max-height:280px!important}
   }
  `;
  document.head.appendChild(st);
 }

 function buildPanelShell(){
  if($('recentPanel'))return;
  const landing=document.querySelector('.landing');
  if(!landing)return;
  const panel=document.createElement('div');panel.id='recentPanel';
  landing.insertBefore(panel,landing.firstChild); // Left side like Word: 最近打开 on the left, 新建/拖入 on the right!
  renderPanel();
 }

 function renderPanel(){
  const panel=$('recentPanel');if(!panel)return;
  panel.replaceChildren();

  // Header
  const head=document.createElement('div');head.className='recHeader';
  head.innerHTML='<h3 class="recTitle"><svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/></svg><span>最近打开</span></h3>';
  if(recentItems.length){
   const bClear=document.createElement('button');bClear.type='button';bClear.className='recClearBtn';bClear.textContent='清空列表';
   bClear.onclick=async e=>{
    e.stopPropagation();
    // Confirm via simple inline switch (avoid modal blocking): two-step button -> click again to confirm
    if(bClear.dataset.confirming==='1'){
     await hostReq('recentClearReq',{});
     recentItems=[];renderPanel();
    }else{
     bClear.dataset.confirming='1';bClear.textContent='确认清空？';bClear.style.color='#c5301d';
     setTimeout(()=>{if(bClear.isConnected){bClear.dataset.confirming='';bClear.textContent='清空列表';bClear.style.color=''}},3000);
    }
   };
   head.appendChild(bClear);
  }
  panel.appendChild(head);

  if(!recentItems.length){
   const empty=document.createElement('div');empty.className='recEmpty';
   empty.innerHTML='<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><path d="M14 2v6h6"/></svg>'+
    '<div><b style="color:#5d7a70;font-weight:600">暂无最近打开的文件</b><br>在右侧拖入或打开一个 HTML 课件后，<br>这里会自动记录，下次直接点一下就打开。</div>';
   panel.appendChild(empty);
   return;
  }

  const list=document.createElement('div');list.className='recList';
  recentItems.forEach(item=>{
   const row=document.createElement('div');row.className='recItem'+(item.exists===false?' recMissing':'');
   row.title=item.exists===false?('文件已不存在或被移动：'+item.path):('点击直接打开：'+item.path);

   // Icon
   const icon=document.createElement('div');icon.className='recIcon';
   icon.innerHTML='<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M4 17l6-6-6-6M12 19h8"/></svg>';
   row.appendChild(icon);

   // Info
   const info=document.createElement('div');info.className='recInfo';
   info.appendChild(element('div',item.name||'untitled.html','recName'));
   const dirEl=element('div',dirnameShort(item.path),'recDir');dirEl.title=item.path||'';
   info.appendChild(dirEl);
   const timeRow=document.createElement('div');timeRow.className='recTime';
   timeRow.textContent=fmtRelativeTime(item.lastOpened);
   if(item.exists===false){const b=document.createElement('span');b.className='recBadgeMissing';b.textContent='已移动/不存在';timeRow.appendChild(b)}
   info.appendChild(timeRow);
   row.appendChild(info);

   // Remove × button
   const rm=document.createElement('button');rm.type='button';rm.className='recRemoveBtn';rm.textContent='×';rm.title='从最近列表中移除（不会删除原文件）';
   rm.onclick=async e=>{
    e.stopPropagation();
    await hostReq('recentRemoveReq',{path:item.path});
    recentItems=recentItems.filter(x=>x.path!==item.path);
    renderPanel();
   };
   row.appendChild(rm);

   // Click row -> open directly!
   row.onclick=async e=>{
    if(e.target===rm||rm.contains(e.target))return;
    if(item.exists===false){note('这个文件已不存在或被移动，可点右侧 × 移除该条记录');return}
    row.style.background='#dff4ea';
    await openRecentByPath(item.path);
   };
   list.appendChild(row);
  });
  panel.appendChild(list);

  const foot=document.createElement('div');foot.className='recFootTip';
  foot.textContent='共 '+recentItems.length+' 条记录 · 保存在本机，最多保留最近 20 个文件';
  panel.appendChild(foot);
 }

 function element(tag,text,cls){const d=document.createElement(tag);if(text!=null)d.textContent=text;if(cls)d.className=cls;return d}

 async function openRecentByPath(path){
  const res=await hostReq('recentOpenReq',{path});
  if(!res||!res.ok){
   note('打开失败：'+((res&&res.error)||'文件不存在')+' · 已自动移除失效记录');
   await hostReq('recentRemoveReq',{path});
   refreshRecent();
   return;
  }
  // Open content into editor using the standard undoable desktop open handler (with confirm if unsaved)
  try{
   // Use openHtmlSwitch if available inside outer closure? __desktopOpenContent is global:
   if(typeof window.__desktopOpenContent==='function')window.__desktopOpenContent(res.content,res.name,false,res.path||path);
   else location.reload();
   // Refresh recent list (it moved to top)
   setTimeout(refreshRecent,500);
  }catch(e){note('打开文件失败：'+(e.message||e))}
 }

 async function refreshRecent(){
  const r=await hostReq('recentListReq',{});
  if(Array.isArray(r)){recentItems=r;renderPanel()}
 }

 // Expose test/API hook
 window.__recentApi={
  refresh:refreshRecent,
  getItems:()=>recentItems,
  open:openRecentByPath,
 };

 function boot(){
  injectStyles();buildPanelShell();refreshRecent();
 }
 setTimeout(boot,50);
 // Refresh recent list whenever returning to home screen (model becomes null) or on periodic focus
 setInterval(()=>{
  const isHome=document.body.classList.contains('home');
  if(isHome){
   if(!$('recentPanel')){injectStyles();buildPanelShell();refreshRecent()}
  }
 },600);
 window.addEventListener('focus',()=>{if(document.body.classList.contains('home'))refreshRecent()});
})();
