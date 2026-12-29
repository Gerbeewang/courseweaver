/* ===================== AI 对比差异高亮 + 等比单页并排审阅引擎（左右同尺寸对齐、不裁切、不空白） ===================== */
(()=>{
 const $=id=>document.getElementById(id);
 let st=null; // {diffs, mode:'split'|'orig'|'ai', onlyChanged:false, idx:0, hlOn:true, origHtml, aiHtml, fO, fA, spots:[], spotIdx:0, curPageIdx:0}

 function getPageList(doc){
  try{const l=detect(doc,'auto').list;if(l&&l.length)return l}catch(_){}
  try{
   const sels=['.slide','.page','[data-slide]','[data-page]','main > section','body > section','section','article'];
   for(const s of sels){const f=Array.from(doc.body.querySelectorAll(s)).filter(e=>!e.closest('script,style'));if(f.length>=1)return f}
  }catch(_){}
  return Array.from(doc.body.children||[]);
 }

 function cleanCloneForCompare(el){
  const c=el.cloneNode(true);
  c.querySelectorAll('script#__wbPageNotes,script#__wbMarkupNotes,script#__wbTargetMarkupTasks,style[data-wb-anno-badge]').forEach(n=>n.remove());
  const cleanAttrs=n=>{
   n.removeAttribute('data-ai-target-note');n.removeAttribute('data-ai-task');n.removeAttribute('data-ai-generate');
  };
  if(c.removeAttribute)cleanAttrs(c);
  c.querySelectorAll('*').forEach(cleanAttrs);
  return c;
 }

 function elementSignature(el){
  if(!el||el.nodeType!==1)return '';
  const stl=(el.getAttribute('style')||'').replace(/\s+/g,'').replace(/;+$/,'');
  const cls=(el.getAttribute('class')||'').replace(/\b(active|current)\b/g,'').replace(/\s+/g,' ').trim();
  const own=Array.from(el.childNodes).filter(n=>n.nodeType===3).map(n=>n.nodeValue.trim()).join('').replace(/\s+/g,' ');
  const kids=Array.from(el.children).map(elementSignature).join('|');
  return el.tagName+'['+cls+']['+stl+']('+own+'){'+kids+'}';
 }

 function computePageDiffs(origHtml, aiHtml){
  const oDoc=new DOMParser().parseFromString(origHtml||'<!doctype html><html><body></body></html>','text/html');
  const aDoc=new DOMParser().parseFromString(aiHtml||'<!doctype html><html><body></body></html>','text/html');
  const oPages=getPageList(oDoc), aPages=getPageList(aDoc);
  const maxLen=Math.max(oPages.length,aPages.length);
  const items=[];
  for(let i=0;i<maxLen;i++){
   const oEl=oPages[i]||null, aEl=aPages[i]||null;
   let kind='same';
   if(oEl&&!aEl)kind='deleted';
   else if(!oEl&&aEl)kind='added';
   else if(oEl&&aEl){
    if(elementSignature(cleanCloneForCompare(oEl))!==elementSignature(cleanCloneForCompare(aEl)))kind='modified';
   }
   items.push({index:i,pageNo:i+1,kind,oEl,aEl,changed:kind!=='same'});
  }
  return {
   total:Math.max(oPages.length,aPages.length)||1,items,
   modifiedCount:items.filter(x=>x.kind==='modified').length,
   addedCount:items.filter(x=>x.kind==='added').length,
   deletedCount:items.filter(x=>x.kind==='deleted').length,
   changedItems:items.filter(x=>x.changed),oDoc,aDoc
  };
 }

 // Build clean single-page HTML from parsed doc showing ONLY page pageIdx, with natural page dims measured
 function buildPageViewSrcdoc(srcDoc, pageIdx, isAiSide){
  const htmlDoc='<!doctype html>\n'+srcDoc.documentElement.outerHTML;
  const d=new DOMParser().parseFromString(htmlDoc,'text/html');
  // Strip embedded note data & scripts/styles of editor
  d.querySelectorAll('script#__wbPageNotes,script#__wbMarkupNotes,script#__wbTargetMarkupTasks,style[data-wb-anno-badge],meta[data-workbench-static]').forEach(e=>e.remove());
  // Remove CSP meta so scripts/layout render identically to AI page preview
  d.querySelectorAll('meta[http-equiv]').forEach(m=>{if((m.getAttribute('http-equiv')||'').toLowerCase()==='content-security-policy')m.remove()});

  const pages=getPageList(d);
  pages.forEach((el,i)=>{
   if(i!==pageIdx){el.style.setProperty('display','none','important');el.setAttribute('hidden','')}
   else{
    el.removeAttribute('hidden');el.classList.add('active','current');
    el.style.setProperty('opacity','1');el.style.setProperty('visibility','visible');
    el.style.removeProperty('transform');
    if(!el.style.position||el.style.position==='fixed'||el.style.position==='absolute'){
     // Keep relative flow so natural page dims work cleanly inside viewport-sized iframe
     if(el.style.position==='fixed')el.style.setProperty('position','relative');
    }
   }
  });
  // Force html/body to not center-slide with huge margins or push page down by header offsets
  const stExtra=d.createElement('style');
  stExtra.textContent=[
   'html,body{margin:0!important;padding:0!important;background:#ffffff!important;overflow:hidden!important}',
   'script#__wbPageNotes{display:none!important}',
   '::-webkit-scrollbar{display:none}'
  ].join('\n');
  (d.head||d.documentElement).appendChild(stExtra);

  // Measure natural page dimensions of this page element from style attributes or computed class dimensions
  const target=pages[pageIdx];
  let W=1280, H=720;
  if(target){
   const stl=target.getAttribute('style')||'';
   const mw=stl.match(/(?:^|;)\s*width\s*:\s*([\d.]+)px/i), mh=stl.match(/(?:^|;)\s*height\s*:\s*([\d.]+)px/i);
   if(mw&&mh){W=parseFloat(mw[1]);H=parseFloat(mh[1])}
  }
  return {html:'<!doctype html>\n'+d.documentElement.outerHTML, W:Math.round(W), H:Math.round(H)};
 }

 function layoutStages(){
  if(!st)return;
  [['stageWrapO','loopFrameOrig','loopPaneOrig'],['stageWrapA','loopFrameAi','loopPaneAi']].forEach(([swId,frId,pnId])=>{
   const wrap=$(swId), fr=$(frId), pn=$(pnId);
   if(!wrap||!fr||!pn)return;
   if(getComputedStyle(pn).display==='none')return;
   const sw=wrap.clientWidth, sh=wrap.clientHeight;
   if(sw<10||sh<10)return;
   const W=fr.dataset.natW?parseFloat(fr.dataset.natW):(st.natW||1280);
   const H=fr.dataset.natH?parseFloat(fr.dataset.natH):(st.natH||720);
   const s=Math.min((sw-8)/W,(sh-8)/H);
   const cw=Math.max(1,Math.round(W*s)), ch=Math.max(1,Math.round(H*s));
   Object.assign(fr.style,{
    width:W+'px',height:H+'px',
    left:Math.max(0,Math.round((sw-cw)/2))+'px',
    top:Math.max(0,Math.round((sh-ch)/2))+'px',
    transformOrigin:'0 0',
    transform:'scale('+s+')'
   });
  });
 }

 function domPath(el, rootEl){
  const path=[];let cur=el;
  while(cur&&cur!==rootEl){const p=cur.parentElement;if(!p)break;path.unshift(Array.prototype.indexOf.call(p.children,cur));cur=p}
  return path.join('/');
 }

 function highlightPair(fO, fA){
  const r={targets:[],count:0};
  if(!st||!st.hlOn)return r;
  try{
   const dA=fA&&fA.contentDocument, dO=fO&&fO.contentDocument;
   if(!dA||!dA.body||!dO||!dO.body)return r;
   const pagesA=getVisiblePages(dA), pagesO=getVisiblePages(dO);
   const rA=pagesA[0]||dA.body, rO=pagesO[0]||dO.body;

   let stA=dA.getElementById('__cwDiffStyle');
   if(!stA){stA=dA.createElement('style');stA.id='__cwDiffStyle';(dA.head||dA.documentElement).appendChild(stA)}
   stA.textContent='[data-diff-change="mod"]{outline:2.5px solid #16a34a!important;outline-offset:2px!important}[data-diff-change="add"]{outline:2.5px dashed #059669!important;outline-offset:3px!important}';

   let stO=dO.getElementById('__cwDiffStyle');
   if(!stO){stO=dO.createElement('style');stO.id='__cwDiffStyle';(dO.head||dO.documentElement).appendChild(stO)}
   stO.textContent='[data-diff-orig="mod"]{outline:2px dashed #2563eb!important;outline-offset:2px!important}';

   const oMap=new Map();
   Array.from(rO.querySelectorAll('*')).forEach(el=>{if(!el.closest('script,style'))oMap.set(domPath(el,rO),el)});
   const matched=new Set();
   Array.from(rA.querySelectorAll('*')).forEach(el=>{
    if(el.closest('script,style'))return;
    const p=domPath(el,rA), oEl=oMap.get(p);
    if(!oEl){
     if(el.parentElement&&!el.parentElement.hasAttribute('data-diff-change')){el.setAttribute('data-diff-change','add');r.targets.push(el);r.count++}
     return;
    }
    matched.add(p);
    const direct=el.tagName!==oEl.tagName||el.children.length!==oEl.children.length||
     Array.from(el.childNodes).filter(n=>n.nodeType===3).map(n=>n.nodeValue.trim()).join('')!==Array.from(oEl.childNodes).filter(n=>n.nodeType===3).map(n=>n.nodeValue.trim()).join('')||
     (el.getAttribute('style')||'').replace(/\s+/g,'')!==(oEl.getAttribute('style')||'').replace(/\s+/g,'');
    if(direct){el.setAttribute('data-diff-change','mod');oEl.setAttribute('data-diff-orig','mod');r.targets.push(el);r.count++}
   });
   r.spots=r.targets.length?r.targets:[rA];
   if(st.spotIdx>=r.spots.length)st.spotIdx=0;
  }catch(_){r.spots=[]}
  return r;
 }

 function getVisiblePages(doc){
  const pages=getPageList(doc);
  return pages.filter(p=>p.style.display!=='none'&&!p.hasAttribute('hidden'));
 }

 function applyHlVisibility(){
  if(!st)return;
  const paint=(fr,sel,css)=>{
   try{
    const d=fr&&fr.contentDocument;if(!d||!d.body)return;
    if(st.hlOn){let s=d.getElementById('__cwDiffStyle');if(s)s.textContent=css}
    else{const s=d.getElementById('__cwDiffStyle');if(s)s.textContent='';d.querySelectorAll('['+sel+']').forEach(e=>{e.removeAttribute('data-diff-change');e.removeAttribute('data-diff-orig')})}
   }catch(_){}
  };
  paint(st.fA,'data-diff-change','[data-diff-change="mod"]{outline:2.5px solid #16a34a!important;outline-offset:2px!important}[data-diff-change="add"]{outline:2.5px dashed #059669!important;outline-offset:3px!important}');
  paint(st.fO,'data-diff-orig','[data-diff-orig="mod"]{outline:2px dashed #2563eb!important;outline-offset:2px!important}');
 }

 function renderPair(scrollToSpot){
  if(!st)return;
  const list=st.onlyChanged?st.diffs.changedItems:st.diffs.items;
  const len=Math.max(1,list.length);
  st.idx=((st.idx%len)+len)%len;
  const item=list[st.idx]||{index:0,pageNo:1,kind:'same',changed:false};
  st.curPageIdx=item.index;

  // Update headings & pager
  const kindTxt={modified:'有修改',added:'AI 新增页',deleted:'AI 删除页',same:'未改动'}[item.kind]||'';
  const hO=$('dvHeadO'), hA=$('dvHeadA');
  if(hO)hO.textContent='← 原稿 · 第 '+item.pageNo+' 页（共 '+st.diffs.total+' 页）'+(item.kind==='added'?' · 原本无此页':'');
  if(hA)hA.textContent='AI 修改后的第 '+item.pageNo+' 页 →'+(kindTxt&&item.changed?'（'+kindTxt+'）':'');

  const pg=$('cwDiffPager');
  if(pg){
   pg.textContent=st.onlyChanged
    ?(st.diffs.changedItems.length?((st.idx+1)+' / '+st.diffs.changedItems.length+' 处改动'):'0 / 0')
    :('第 '+item.pageNo+' / '+st.diffs.total+' 页');
  }

  const natO=item.oEl?buildPageViewSrcdoc(st.diffs.oDoc,item.index,false):null;
  const natA=item.aEl?buildPageViewSrcdoc(st.diffs.aDoc,item.index,true):null;

  // Use one common canvas size so left & right are IDENTICAL size and position (perfect visual alignment!)
  const W=(natA&&natA.W)||(natO&&natO.W)||st.natW||1280;
  const H=(natA&&natA.H)||(natO&&natO.H)||st.natH||720;
  st.natW=W;st.natH=H;

  const writeInto=(fr,info,emptyMsg)=>{
   if(!fr)return;
   fr.dataset.natW=W;fr.dataset.natH=H;
   const html=info?info.html:('<!doctype html><meta charset="utf-8"><body style="margin:0;background:#f8fafc;display:flex;align-items:center;justify-content:center;height:'+H+'px;font:18px Microsoft YaHei,sans-serif;color:#64748b"><div style="text-align:center;padding:30px">'+emptyMsg+'</div></body>');
   try{
    // Synchronous document write avoids srcdoc async race/drops
    const doc=fr.contentDocument;
    doc.open('text/html','replace');
    doc.write(html);
    doc.close();
   }catch(_){
    try{fr.srcdoc=html}catch(e){}
   }
  };

  writeInto(st.fO,item.oEl?natO:null,'这一页是 AI 新增的页面，原稿中不存在');
  writeInto(st.fA,item.aEl?natA:null,'AI 在修改稿中删除了这一页（原稿第 '+item.pageNo+' 页）');

  applyViewModeLayout();

  // Apply highlights & position
  setTimeout(()=>{
   if(!st)return;
   const res=highlightPair(st.fO,st.fA);
   st.spots=res.spots&&res.spots.length?res.spots:[];
   if(!st.spots.length)st.spots=null;
   applyHlVisibility();
   if(scrollToSpot&&st.spots&&st.spots.length)scrollSpotIntoView(0);
  },140);
 }

 function scrollSpotIntoView(idx){
  if(!st||!st.spots||!st.spots.length)return;
  st.spotIdx=((idx%st.spots.length)+st.spots.length)%st.spots.length;
  const el=st.spots[st.spotIdx];
  try{
   const doc=el.ownerDocument;
   // Center element inside iframe by scrolling its window
   const win=doc.defaultView;
   const r=el.getBoundingClientRect();
   const cw=doc.documentElement.clientWidth||st.natW||1280, ch=doc.documentElement.clientHeight||st.natH||720;
   if(win&&win.scrollTo){win.scrollTo({top:Math.max(0,win.scrollY+r.top+win.scrollY-ch/2),left:0,behavior:'auto'})}
   // Simpler reliable scroll: set scrollTop directly
   try{doc.documentElement.scrollTop=Math.max(0,r.top+doc.documentElement.scrollTop-ch*0.35);doc.body.scrollTop=doc.documentElement.scrollTop}catch(_){}
   // Temporarily flash brighter outline on current spot
   el.style.transition='outline-color .2s';
   const prevOutline=el.style.outline;
   el.style.setProperty('outline','4px solid #f59e0b','important');
   setTimeout(()=>{try{el.style.removeProperty('outline');el.removeAttribute('style');}catch(_){}},900);
  }catch(_){}
 }

 function applyViewModeLayout(){
  if(!st)return;
  const po=$('loopPaneOrig'), pa=$('loopPaneAi'), body=$('loopBody');
  if(!po||!pa)return;
  const m=st.mode||'split';
  po.style.display=m==='ai'?'none':'flex';
  pa.style.display=m==='orig'?'none':'flex';
  po.style.flex='1 1 0';pa.style.flex='1 1 0';
  const ov=$('loopOverlay');
  if(ov)ov.querySelectorAll('.lHead .seg button').forEach(b=>b.classList.toggle('active',b.dataset.m===m));
  requestAnimationFrame(layoutStages);
  setTimeout(layoutStages,40);
 }

 function setViewMode(m){if(!st)return;st.mode=m;applyViewModeLayout()}

 function enhance(){
  const ov=$('loopOverlay');
  if(!ov||!ov.classList.contains('show'))return;
  const head=ov.querySelector('.lHead'), body=$('loopBody');
  if(!head||!body)return;
  ensureStyles();

  const origHtml=body.dataset.origHtml||(window.__loopApi&&window.__loopApi.peekBaseline?window.__loopApi.peekBaseline():'');
  const aiHtml=body.dataset.aiHtml||'';
  if(!origHtml||!aiHtml){setTimeout(()=>{if($('loopBody')===body)enhance()},150);return}

  const diffs=computePageDiffs(origHtml,aiHtml);
  const totalChanges=diffs.changedItems.length;

  // Remove old bar if present
  const oldBar=$('cwDiffBar');if(oldBar)oldBar.remove();

  st={
   diffs,mode:'split',onlyChanged:false,idx:0,hlOn:true,origHtml,aiHtml,
   fO:$('loopFrameOrig'),fA:$('loopFrameAi'),spots:null,spotIdx:0,natW:1280,natH:720
  };

  const bar=document.createElement('div');bar.id='cwDiffBar';
  const badge=document.createElement('span');badge.className='dbBadge';
  badge.textContent=totalChanges?('改了 '+totalChanges+' 页'):'无差异';
  const info=document.createElement('span');info.className='dbInfo';
  const parts=[];
  if(diffs.modifiedCount)parts.push('修改 '+diffs.modifiedCount);
  if(diffs.addedCount)parts.push('新增 '+diffs.addedCount);
  if(diffs.deletedCount)parts.push('删除 '+diffs.deletedCount);
  info.textContent=parts.length?(parts.join(' · ')+' 页'):'内容与原稿一致';
  const sep=document.createElement('span');sep.className='dbSep';
  bar.append(badge,info,sep);

  const bOnly=document.createElement('button');bOnly.type='button';bOnly.id='btnOnlyChangedPages';
  bOnly.textContent='仅看改动页 ('+totalChanges+')';
  bOnly.title='只逐页查看有改动的页面，自动跳过没有变化的页';
  bOnly.onclick=()=>{
   if(!st)return;
   st.onlyChanged=!st.onlyChanged;st.idx=0;
   bOnly.classList.toggle('active',st.onlyChanged);
   renderPair(true);
  };
  bar.appendChild(bOnly);

  const bPrev=document.createElement('button');bPrev.type='button';bPrev.id='btnDiffPrev';bPrev.textContent='‹ 上一页';
  bPrev.onclick=()=>{if(!st)return;st.idx--;renderPair(st.onlyChanged)};
  const bNext=document.createElement('button');bNext.type='button';bNext.id='btnDiffNext';bNext.textContent='下一页 ›';
  bNext.onclick=()=>{if(!st)return;st.idx++;renderPair(st.onlyChanged)};
  const pager=document.createElement('span');pager.id='cwDiffPager';pager.style.cssText='font-size:12px;min-width:96px;text-align:center;color:#e6f5f0;white-space:nowrap';
  bar.append(bPrev,pager,bNext);

  const sep2=document.createElement('span');sep2.className='dbSep';bar.appendChild(sep2);

  const bHl=document.createElement('button');bHl.type='button';bHl.id='btnDiffHighlight';bHl.className='active';bHl.textContent='差异高亮：开';
  bHl.title='AI 版里改动的元素用绿色实线框标出，新增用绿色虚线框标出，原稿对应位置标蓝虚线';
  bHl.onclick=()=>{if(!st)return;st.hlOn=!st.hlOn;bHl.classList.toggle('active',st.hlOn);bHl.textContent='差异高亮：'+(st.hlOn?'开':'关');renderPair(false)};
  bar.appendChild(bHl);

  const bSpot=document.createElement('button');bSpot.type='button';bSpot.id='btnDiffNextSpot';bSpot.textContent='本页改动位置 ↓';
  bSpot.title='在本页存在多处改动时，依次滚动定位到每一处被标记的元素';
  bSpot.onclick=()=>{
   if(!st)return;
   if(!st.spots||!st.spots.length)renderPair(true);
   else{scrollSpotIntoView(st.spotIdx+1)}
  };
  bar.appendChild(bSpot);

  head.after(bar);

  if(!st._resizeBound){
   st._resizeBound=true;
   window.addEventListener('resize',()=>{if($('loopOverlay')&&$('loopOverlay').classList.contains('show'))layoutStages()});
   if(window.ResizeObserver){new ResizeObserver(()=>{if(st)layoutStages()}).observe(body)}
  }

  renderPair(true);
 }

 function ensureStyles(){
  if($('__cwDiffStyles'))return;
  const s=document.createElement('style');s.id='__cwDiffStyles';
  s.textContent=[
   '#cwDiffBar{background:#105249;color:#e6f5f0;padding:6px 14px;display:flex;align-items:center;gap:6px 8px;flex-wrap:wrap!important;overflow:visible;font-size:12px;border-top:1px solid #ffffff1c;border-bottom:1px solid #0000001a;min-height:36px;flex:none}',
   '#cwDiffBar .dbBadge{background:#16a34a;color:#fff;padding:2px 8px;border-radius:11px;font-weight:700;font-size:11.5px;white-space:nowrap;flex:none}',
   '#cwDiffBar .dbInfo{font-weight:600;white-space:nowrap;flex:none;font-size:12px}',
   '#cwDiffBar .dbSep{width:1px;height:14px;background:#ffffff33;margin:0 2px;flex:none}',
   '#cwDiffBar button{border:1px solid rgba(255,255,255,.32);background:rgba(255,255,255,.10);color:#fff;padding:3px 9px;border-radius:6px;font-size:11.5px;cursor:pointer;white-space:nowrap;flex:none;height:26px}',
   '#cwDiffBar button:hover{background:rgba(255,255,255,.22)}',
   '#cwDiffBar button.active{background:#f7d597!important;color:#143c32!important;border-color:#f7d597!important;font-weight:700}',
   '#loopOverlay .pane h4{font-size:12px;padding:6px 12px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}'
  ].join('\n');
  document.head.appendChild(s);
 }

 function boot(){
  // Cleanup stale diff UI if overlay is closed
  new MutationObserver(()=>{
   const ov=$('loopOverlay');
   if(ov&&!ov.classList.contains('show')){
    st=null;const b=$('cwDiffBar');if(b)b.remove();
   }
  }).observe(document.body,{childList:true,subtree:true});

  document.addEventListener('keydown',e=>{
   if(e.key==='Escape'&&$('loopOverlay')&&$('loopOverlay').classList.contains('show')&&!($('dialog')&&$('dialog').open)){
    e.preventDefault();e.stopImmediatePropagation();
    $('loopOverlay').classList.remove('show');
    note('已关闭对比预览，原稿与批注保持不变');
   }
  },true);

  window.__diffReviewApi={
   computePageDiffs,
   enhance,
   setViewMode,
   state:()=>st,
   openOnlyChanged:()=>{if(!st)return;st.onlyChanged=true;st.idx=0;const b=$('btnOnlyChangedPages');if(b)b.classList.add('active');renderPair(true)}
  };
 }
 setTimeout(boot,300);
})();
