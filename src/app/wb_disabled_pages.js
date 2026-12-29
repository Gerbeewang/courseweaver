/* ===================== 禁用此页 / 启用此页：页面级禁用标记（导出/预览跳过，AI 不动，支持撤销与快捷键） ===================== */
(()=>{
 const $=id=>document.getElementById(id);
 const ATTR='data-wb-disabled';
 const DISABLE_LABEL='禁用此页';

 function isPageDisabled(node){
  return !!(node&&node.getAttribute&&node.getAttribute(ATTR)==='1');
 }
 function setPageDisabledFlag(node,disabled){
  if(!node||!node.setAttribute)return false;
  if(disabled){
   if(node.getAttribute(ATTR)==='1')return false;
   node.setAttribute(ATTR,'1');
  }else{
   if(node.getAttribute(ATTR)!=='1')return false;
   node.removeAttribute(ATTR);
  }
  return true;
}
 // Build list of target nodes for the action (single page or marked multi-selection)
 function getTargets(explicitNode){
  if(explicitNode&&roots.includes(explicitNode)){
   if(marked&&marked.has(explicitNode)&&marked.size>1)return Array.from(marked).filter(n=>roots.includes(n));
   return [explicitNode];
  }
  if(marked&&marked.size>1)return Array.from(marked).filter(n=>roots.includes(n));
  return here?[here]:[];
 }
 // Clone multiple selected pages (each clone inserted right below its source page, enabled & new uid)
 function clonePagesMulti(group){
  if(typeof model==='undefined'||!model||!group||!group.length)return;
  if(typeof deck!=='undefined'&&deck){note('互动课件依赖唯一页面编号，无法直接复制页面，请使用「插入一页」');return}
  let cloned=0;
  group.slice().forEach(src=>{
   try{
    if(!roots.includes(src)||src===model.body)return;
    const beforeCount=roots.length;
    addPage(true,src);
    cloned++;
   }catch(_){}
  });
  if(cloned>0){
   note('已克隆 '+cloned+' 页（克隆页为启用状态，可 Ctrl+Z 撤销）');
  }
 }

 function togglePagesDisabled(explicitNode,forceState){
  if(typeof model==='undefined'||!model)return false;
  const targets=getTargets(explicitNode).filter(n=>n&&n!==model.body);
  if(!targets.length){note('请先选择要禁用的页面');return false}
  const anyEnabled=targets.some(n=>!isPageDisabled(n));
  const wantDisable=(forceState===true)?true:(forceState===false)?false:anyEnabled;
  // Capture snapshot for custom undo step (keeps full history + Ctrl+Z support)
  const beforeSnap=snapshotDoc();beforeSnap.verBefore=verNow;beforeSnap.savedVer=savedVer;
  let changedCount=0;
  targets.forEach(n=>{
   // In model + mirror replica: set attribute on model node; mirror re-render below picks it up
   if(setPageDisabledFlag(n,wantDisable))changedCount++;
  });
  if(!changedCount){
   note(wantDisable?'选中的页面已经是禁用状态':'选中的页面本来就是启用状态');
   return false;
  }
  // Record undo step (full doc snapshot for reliable cross-state undo)
  verNow=++verSeq;changed=verNow;
  const afterSnap=snapshotDoc();afterSnap.verBefore=verNow;afterSnap.savedVer=savedVer;
  past.push({kind:'custom',label:wantDisable?'禁用页面':'启用页面',beforeSnap,afterSnap,vBefore:beforeSnap.verBefore,vAfter:verNow,savedVerBefore:beforeSnap.savedVer,savedVerAfter:savedVer});
  future=[];
  // Refresh visual state in cards + render + archive list + AI notes
  try{drawList()}catch(_){}
  try{render(true)}catch(_){}
  try{update()}catch(_){}
  try{if(window.__refreshAnnoUI)window.__refreshAnnoUI(true)}catch(_){}
  try{if(window.__stabilityApi)window.__stabilityApi.fixMirror()}catch(_){}
  try{updateDisabledBadges()}catch(_){}
  const pCount=targets.length;
  note((wantDisable?'已禁用 ':'已启用 ')+(pCount>1?pCount+' 页':'第 '+(roots.indexOf(targets[0])+1)+' 页')+' · '+(wantDisable?'预览/导出将跳过此页，AI 批注导出不会修改它':'已恢复显示与导出')+'（Ctrl+Z 可撤销）');
  return true;
 }

 // Update left page cards: add .paused class + a compact 「已禁用」 chip + aria/shortcut tooltips
 function updateDisabledBadges(){
  if(typeof model==='undefined'||!model||typeof cardMap==='undefined'||!cardMap)return;
  roots.forEach((node,idx)=>{
   const card=cardMap.get(node);if(!card)return;
   const dis=isPageDisabled(node);
   card.classList.toggle('paused',dis);
   card.dataset.disabled=(dis?'1':'0');
   // Add / remove small badge
   let badge=card.querySelector('.wbDisabledBadge');
   if(dis){
    if(!badge){
     badge=element('span','已禁用','wbDisabledBadge');
     const cardName=card.querySelector('.cardName')||card;
     cardName.appendChild(badge);
    }
    card.title=(card.title||'').replace(/ · 已禁用/g,'')+' · 已禁用（预览/导出跳过）';
   }else if(badge){badge.remove();card.title=(card.title||'').replace(/ · 已禁用（预览\/导出跳过）/g,'')}
  });
 }

 function injectCss(){
  if($('__disabledPagesCss'))return;
  const st=document.createElement('style');st.id='__disabledPagesCss';
  st.textContent=[
   '#pages .pageCard.paused{background:#f6f8f7!important;color:#75847f!important;border-style:dashed!important;opacity:.8}',
   '#pages .pageCard.paused i{color:#975821!important;background:#f9ecdb!important}',
   '#pages .pageCard.paused .cardName strong,#pages .pageCard.paused .cardName small{text-decoration:line-through!important;color:#8a9994!important}',
   '#pages .pageCard.paused.now{outline:2px solid #c79d65!important;outline-offset:-1px!important;border-color:#c79d65!important;background:#fff6e9!important}',
   '#pages .pageCard.paused .mini{filter:grayscale(.45);opacity:.72}',
   '.wbDisabledBadge{display:inline-flex;align-items:center;justify-content:center;font-size:10px;line-height:1;font-weight:700;color:#9a5a16;background:#fdebd4;border:1px solid #e9b97a;border-radius:4px;padding:2px 4px;margin-left:4px;flex:none;white-space:nowrap}',
   '#pageMenu .disItem small{color:#8c6a3f;font-size:10.5px;margin-left:auto}',
   '#pageMenu .disItem{display:flex;align-items:center;gap:8px}'
  ].join('\n');
  document.head.appendChild(st);
 }

 // Wrap drawList & update so disable state visual stays in sync after every redraw
 function hookListSync(){
  if(typeof drawList==='function'&&!window.__disDrawHooked){
   window.__disDrawHooked=true;
   const orig=drawList;
   drawList=function(){
    const r=orig.apply(this,arguments);
    try{updateDisabledBadges()}catch(_){}
    return r;
   };
  }
  if(typeof update==='function'&&!window.__disUpdateHooked){
   window.__disUpdateHooked=true;
   const origU=update;
   update=function(){
    const r=origU.apply(this,arguments);
    try{updateDisabledBadges()}catch(_){}
    return r;
   };
  }
 }

 // Wrap managePages: add 「禁用此页 / 启用此页」 command in page context menu
 function hookPageMenu(){
  if(typeof managePages!=='function'||window.__disMenuHooked)return;
  window.__disMenuHooked=true;
  const origManage=managePages;
  managePages=function(node,origin,point,keyboard){
   const res=origManage.apply(this,arguments);
   const pm=$('pageMenu');
   if(!pm||pm.hidden)return res;
   if(node===model.body)return res; // whole-document mode has no page-level disable
   // Determine multi-selection state consistent with managePages
   const group=(marked&&marked.size>1&&marked.has(node))?Array.from(marked).filter(n=>roots.includes(n)):[node];
   const allDisabled=group.every(n=>isPageDisabled(n));
   const someDisabled=group.some(n=>isPageDisabled(n));
   // Multi-select: also offer 「复制选中的 N 页」(clone each selected page right below itself)
   if(pm.__cwMultiCopyInjected!==group)pm.__cwMultiCopyInjected=group;
   if(group.length>1&&!pm.querySelector('[data-command="copyMulti"]')){
    const copyMulti=button('复制选中的 '+group.length+' 页（克隆）',()=>{
     closePageMenu(true);
     clonePagesMulti(group);
    });
    copyMulti.type='button';copyMulti.dataset.command='copyMulti';copyMulti.setAttribute('role','menuitem');copyMulti.tabIndex=-1;
    copyMulti.title='把选中的 '+group.length+' 页各克隆一份放在原页下方（克隆页为启用状态，自动生成独立批注标识，可 Ctrl+Z 撤销）';
    let copyAnchor=pm.querySelector('[data-command="disablePage"]');
    if(copyAnchor&&copyAnchor.parentElement===pm)pm.insertBefore(copyMulti,copyAnchor);
    else{
     const firstRule=pm.querySelector('.menuRule');
     if(firstRule)firstRule.before(copyMulti);else pm.appendChild(copyMulti);
    }
   }
   const label=group.length>1?(allDisabled?'启用选中的 '+group.length+' 页':'禁用选中的 '+group.length+' 页'):(isPageDisabled(node)?'启用此页':'禁用此页');
   // Insert before the erase (delete) divider's last rule if present? Place right before delete item (or before annoPage item if any)
   let anchor=pm.querySelector('[data-command="erase"]');
   let ruleBeforeDelete=anchor?anchor.previousElementSibling:null;
   const item=button(label,()=>{
    closePageMenu(true);
    togglePagesDisabled(group.length>1?null:node);
   });
   item.type='button';item.dataset.command='disablePage';item.setAttribute('role','menuitem');item.tabIndex=-1;
   item.className='disItem';
   item.title=(allDisabled?'重新启用':'禁用')+'：'+(allDisabled?'恢复在预览和导出中显示':'在预览、导出和 AI 任务中跳过此页（仍保留在文件里可随时启用）')+' · 快捷键 Alt+D';
   // Add simple icon & shortcut hint
   const ic=document.createElement('span');ic.innerHTML='<svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="flex:none"><circle cx="12" cy="12" r="8.5"/><path d="M6.5 17.5l11-11"/></svg>';
   item.prepend(ic);
   item.appendChild(element('small','Alt+D'));
   if(anchor&&anchor.parentElement===pm){pm.insertBefore(item,anchor)}
   else{
    const firstRule=pm.querySelector('.menuRule');
    if(firstRule)firstRule.before(item);else pm.appendChild(item);
   }
   // Also reflect states on existing 'annoPage' item? leave untouched.
   return res;
  };
 }

 // Keyboard shortcut: Alt+D toggles disable state of current page or marked selection
 function hookKeyboard(){
  document.addEventListener('keydown',e=>{
   if(e.isComposing||!e.altKey||e.ctrlKey||e.metaKey||e.shiftKey)return;
   if((e.key||'').toLowerCase()!=='d')return;
   // Don't hijack when typing in inputs/editable fields
   if(e.target&&e.target.closest&&e.target.closest('input,textarea,select,[contenteditable]'))return;
   if(typeof model==='undefined'||!model)return;
   if($('dialog')&&$('dialog').open)return;
   if($('player')&&$('player').open)return;
   e.preventDefault();e.stopPropagation();
   togglePagesDisabled(null);
  },true);
 }

 // Filter out disabled pages in export/preview helpers used by other modules
 function removeDisabledPagesFromDoc(doc,baseDir){
  if(!doc||typeof document==='undefined')return doc;
  try{
   // All elements carrying the disabled flag (only page roots are flagged, but remove any)
   doc.querySelectorAll('['+ATTR+'="1"]').forEach(el=>{el.remove()});
  }catch(_){}
  return doc;
 }

 // ===== Integrate into export / clean export / AI export / preview =====
 function hookExportsAndPreview(){
  // 1) Clean product export: wb_pro_suite.js already defines stripAllWorkbenchAnnotations; wrap via window.__proNotesApi? It's a closure function not exposed. We'll patch its source separately? 
  // Better: wrap nativeHost.writeFile? Or wrap export functions directly:
  //    - exportHtmlDialog (from wb_core.js) -> wraps local write inside its dialog callback; cannot intercept easily unless we wrap `ask`? 
  // Instead expose helper & patch via monkey-patched `toHTML` to check a flag? Safer: we patch wb_pro_suite's strip function & wb_loop's buildTaskHtmlForAi directly in their own source; here we export utility + handle preview.

  // 2) Preview (slideshow/static preview): wrap `play` to strip disabled pages from cloned document
  if(typeof play==='function'&&!window.__disPlayHooked){
   window.__disPlayHooked=true;
   const origPlay=play;
   play=function(run){
    // Temporarily patch clone step: play(run) clones model; we can hide disabled pages by CSS after? The clone happens inside play; easiest: wrap by patching document serialization? 
    // We rewrite play behavior by temporarily hiding disabled pages' outerHTML? Simpler: override `cloneNode`? No.
    // The cleanest: replicate play(run) by temporarily toggling a marker on model nodes then restore? That would mutate model.
    // Instead use a CSS injection trick: call original play, then patch the iframe srcdoc HTML string via a custom play? Let's implement own static preview if disabled pages exist.
    try{
     const disabledRoots=(typeof roots!=='undefined'&&roots)?roots.filter(n=>isPageDisabled(n)):[];
     if(!disabledRoots.length)return origPlay.apply(this,arguments);
     // Build modified clone for preview: hide disabled pages via style display:none
     const d=model.cloneNode(true);
     // map roots positions: model clone children correspond; easier: mark all disabled roots in clone by data-wb-disabled attr (outerHTML preserves attr), then add style hiding them
     d.querySelectorAll('['+ATTR+'="1"]').forEach(el=>{el.style.setProperty('display','none','important');el.setAttribute('hidden','')});
     // Temporarily call origPlay? It clones model again without hide. Instead replicate minimal play with hidden style:
     const frame=element('iframe');frame.title='网页预览';frame.setAttribute('sandbox',run?'allow-scripts':'');frame.referrerPolicy='no-referrer';
     d.querySelectorAll('base,meta[http-equiv="refresh" i],meta[data-workbench-static],style[data-wb-reading],iframe,object,embed,portal').forEach(e=>e.remove());
     const meta=d.createElement('meta');meta.httpEquiv='Content-Security-Policy';meta.content="default-src 'none'; style-src 'unsafe-inline'; img-src data:; font-src data:; media-src data:; script-src "+(run?"'unsafe-inline'":"'none'")+"; base-uri 'none'; form-action 'none'; frame-src 'none'";d.head.prepend(meta);
     if(!run&&deck&&typeof makeReadable==='function')makeReadable(d);
     if(run&&deck&&/^\d+$/.test(here.dataset.p)){const js=d.createElement('script');js.textContent='window.rehearsal?.jump('+Number(here.dataset.p)+');';d.body.append(js)}
     $('runInfo').textContent=(run?'已启用内嵌脚本 · 隔离预览':'静态预览 · 已暂停脚本')+' · 已跳过 '+disabledRoots.length+' 页禁用页';
     $('restart').onclick=()=>play(run);const panel=$('player');if(!panel.open)panel.showModal();
     frame.onload=()=>{if(panel.open&&frame.isConnected)frame.focus()};frame.srcdoc=toHTML(d);$('theater').replaceChildren(frame);
     return;
    }catch(_){return origPlay.apply(this,arguments)}
   };
  }
 }

 // Helper for other modules: check whether page is disabled
 window.__disabledPagesApi={
  isDisabled:(node)=>isPageDisabled(node),
  toggle:togglePagesDisabled,
  updateBadges:updateDisabledBadges,
  removeDisabledFromDoc:removeDisabledPagesFromDoc,
  getDisabledCount:()=>roots?roots.filter(isPageDisabled).length:0,
  clonePagesMulti
 };

 // Init
 injectCss();
 hookListSync();
 hookPageMenu();
 hookKeyboard();
 hookExportsAndPreview();
 setInterval(()=>{try{hookListSync();hookPageMenu();hookExportsAndPreview();updateDisabledBadges()}catch(_){}},1200);
 // Update after model loads
 let lastModel=null;
 setInterval(()=>{try{if(typeof model!=='undefined'&&model&&model!==lastModel){lastModel=model;updateDisabledBadges();if($('pageMenu'))hookPageMenu()}}catch(_){}},500);

 // Also make sure drawList's initial creation adds badge (calls updateDisabledBadges via wrapper)
 setTimeout(()=>{try{updateDisabledBadges()}catch(_){}},300);
})();
