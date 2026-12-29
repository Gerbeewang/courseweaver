/* ===================== 定位当前页：一键在左侧列表滚动并高亮当前画布所在页 ===================== */
(()=>{
 const $=id=>document.getElementById(id);
 const CROSSHAIR_SVG='<svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="flex:none;vertical-align:-2px"><circle cx="12" cy="12" r="8.5"/><circle cx="12" cy="12" r="2.5"/><path d="M12 2v4M12 18v4M2 12h4M18 12h4"/></svg>';

 function injectCss(){
  if($('__locatePageCss'))return;
  const st=document.createElement('style');st.id='__locatePageCss';
  st.textContent=[
   '#btnLocatePage{display:inline-flex!important;align-items:center;justify-content:center;gap:5px;height:30px!important;padding:0 10px!important;font-size:12px!important;color:#0a6b59!important;background:#f2faf7!important;border:1px solid #c8e8dc!important;border-radius:7px;cursor:pointer;white-space:nowrap;flex:none}',
   '#btnLocatePage:hover{background:#e2f5ee!important;border-color:#8fd1bb!important;color:#075648!important}',
   '#btnLocatePage:disabled{opacity:.45;cursor:default}',
   '#btnLocatePage svg{width:15px;height:15px;min-width:15px;max-width:15px!important;margin:0!important}',
   '#btnLocateSideBtn{width:26px;height:26px;flex:none;display:inline-flex;align-items:center;justify-content:center;padding:0!important;border-radius:6px;color:#3d6b5e}',
   '#btnLocateSideBtn svg{width:15px;height:15px;min-width:15px;max-width:15px;margin:0!important}',
   '@keyframes cwLocatePulse{0%{box-shadow:0 0 0 0 rgba(16,185,129,.6),0 0 0 2px #10b981}70%{box-shadow:0 0 0 10px rgba(16,185,129,0),0 0 0 2px #10b981}100%{box-shadow:0 0 0 0 rgba(16,185,129,0),0 0 0 2px #10b981}}',
   '#pages .pageCard.cwLocateFlash{outline:2.5px solid #10b981!important;outline-offset:-2px!important;border-color:#10b981!important;background:#e6f9f2!important;animation:cwLocatePulse .85s ease-out 3!important;position:relative;z-index:3}'
  ].join('\n');
  document.head.appendChild(st);
 }

 function isLeftVisible(){
  const l=document.querySelector('.left');
  if(!l)return false;
  return getComputedStyle(l).display!=='none'&&!document.body.classList.contains('leftHidden');
 }

 // Compute card offset relative to #pages content box (independent of window position, animation or scale)
 function offsetInPages(el, pagesEl){
  let top=0, cur=el, guard=0;
  while(cur && cur!==pagesEl && guard++<15){
   top+=(cur.offsetTop||0);
   cur=cur.offsetParent;
  }
  // Fallback if offsetParent chain didn't land on pagesEl (e.g. positioned wrapper): use rect delta
  const listPr=pagesEl.getBoundingClientRect();
  if(!pagesEl.clientHeight){
   // If list has 0 height, retry later when expanded
   return 0;
  }
  if(listPr.height>0){
   const r=el.getBoundingClientRect();
   const viaRect=pagesEl.scrollTop+(r.top-listPr.top)-pagesEl.clientTop;
   if(r.height>0 || r.width>0) return Math.max(0, viaRect);
  }
  return Math.max(0, top);
 }

 function scrollToCard(card, pagesEl, smooth){
  if(!card||!pagesEl)return;
  const cardH=card.offsetHeight||card.getBoundingClientRect().height||60;
  const viewH=pagesEl.clientHeight||400;
  const relTop=offsetInPages(card, pagesEl);
  const target=Math.max(0, Math.round(relTop-Math.max(0,(viewH-cardH)/2)));
  try{
   if(smooth)pagesEl.scrollTo({top:target,behavior:'smooth'});
   else pagesEl.scrollTop=target;
  }catch(_){pagesEl.scrollTop=target}
 }

 function locateCurrentPage(){
  if(typeof model==='undefined'||!model){if(typeof note==='function')note('请先打开课件');return false}
  injectCss();
  try{
   // 1. Clear search filter if it might hide the current page
   const findEl=$('find');
   if(findEl&&findEl.value){
    findEl.value='';
    if(typeof drawList==='function')drawList(true);
   }
   // 2. Expand left sidebar if hidden
   if(!isLeftVisible()&&window.setLeftPanelVisible){
    window.setLeftPanelVisible(true);
   }
   if(typeof drawList==='function')drawList(false);

   const pagesEl=$('pages');
   const getCard=()=>(here&&typeof cardMap!=='undefined'&&cardMap)?cardMap.get(here):(pagesEl?pagesEl.querySelector('.pageCard.now'):null);

   const flashCard=()=>{
    const card=getCard();
    if(!card)return;
    card.classList.remove('cwLocateFlash');
    void card.offsetWidth;
    card.classList.add('cwLocateFlash');
    clearTimeout(window.__locateFlashTimer);
    window.__locateFlashTimer=setTimeout(()=>{try{document.querySelectorAll('.pageCard.cwLocateFlash').forEach(c=>c.classList.remove('cwLocateFlash'))}catch(_){}},2700);
   };

   const doScroll=(smooth)=>{
    if(!pagesEl)return;
    const card=getCard();
    if(!card)return;
    scrollToCard(card,pagesEl,smooth);
    flashCard();
   };

   setTimeout(()=>doScroll(true),25);
   setTimeout(()=>doScroll(false),450); // settle after left-panel expand / mini-thumb mount
   setTimeout(()=>doScroll(false),900); // final exact alignment
   if(typeof note==='function')note('已定位到左侧第 '+((roots.indexOf(here)||0)+1)+' / '+roots.length+' 页');
   return true;
  }catch(e){console.warn('locateCurrentPage err',e);return false}
 }

 function mountButtons(){
  if(typeof model==='undefined'||!model)return;
  injectCss();
  // 1. Top toolbar button next to #menu inside .barLeftTools
  const lw=document.querySelector('.center>.bar .barLeftTools');
  if(lw&&!$('btnLocatePage')){
   const b=document.createElement('button');
   b.id='btnLocatePage';b.type='button';
   b.innerHTML=CROSSHAIR_SVG+'<span>定位当前页</span>';
   b.title='定位当前页 (Ctrl+L)：在左侧页面列表中找到并高亮中间正在预览的页面';
   b.onclick=e=>{e.preventDefault();e.stopPropagation();e.stopImmediatePropagation();locateCurrentPage()};
   const menuBtn=$('menu');
   if(menuBtn&&menuBtn.parentElement===lw)menuBtn.after(b);
   else lw.insertBefore(b,lw.firstChild);
  }else if($('btnLocatePage')&&lw){
   const bp=$('btnLocatePage');
   if(bp.parentElement!==lw)lw.insertBefore(bp,$('menu')&&$('menu').nextSibling||lw.firstChild);
   bp.disabled=false;
  }

  // 2. Left sidebar header icon button next to #addPage
  const addBtn=$('addPage');
  if(addBtn&&!$('btnLocateSideBtn')){
   const sb=document.createElement('button');
   sb.id='btnLocateSideBtn';sb.type='button';
   sb.innerHTML=CROSSHAIR_SVG;
   sb.title='定位当前页：在左侧列表中找到并高亮中间正在预览的页面 (Ctrl+L)';
   sb.setAttribute('aria-label','定位当前页');
   sb.onclick=e=>{e.preventDefault();e.stopPropagation();locateCurrentPage()};
   addBtn.parentNode.insertBefore(sb,addBtn);
  }
 }

 document.addEventListener('keydown',e=>{
  if((e.ctrlKey||e.metaKey)&&!e.shiftKey&&!e.altKey&&(e.key||'').toLowerCase()==='l'){
   if(typeof model!=='undefined'&&model){
    e.preventDefault();e.stopPropagation();
    locateCurrentPage();
   }
  }
 },true);

 setInterval(()=>{if(typeof model!=='undefined'&&model)mountButtons()},900);
 if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',()=>setTimeout(mountButtons,200));
 else setTimeout(mountButtons,200);
 window.addEventListener('load',()=>setTimeout(mountButtons,300));

 // Highlight left-sidebar menu toggle when sidebar is hidden (especially narrow screens <940px where left list collapses automatically)
 function syncMenuBtnHint(){
  try{
   const mb=document.getElementById('menu');
   if(!mb)return;
   const l=document.querySelector('.left');
   const hidden=!l||getComputedStyle(l).display==='none'||document.body.classList.contains('leftHidden');
   mb.classList.toggle('cw-menu-drawer-hint',hidden&&typeof model!=='undefined'&&!!model);
   if(hidden&&typeof model!=='undefined'&&model){mb.title='左侧页面列表已收起（窗口较窄时自动收起）· 点击展开页面列表';}
  }catch(_){}
 }
 const __mbSt=document.createElement('style');
 __mbSt.textContent='@media(max-width:940px){#menu.cw-menu-drawer-hint{background:#e4f5ee!important;border:1.5px solid #4aae95!important;color:#076959!important;box-shadow:0 0 0 3px rgba(16,185,129,.12)!important}}';
 document.head.appendChild(__mbSt);
 setInterval(syncMenuBtnHint,700);

 window.__locatePageApi={locate:locateCurrentPage, mount:mountButtons};
})();
