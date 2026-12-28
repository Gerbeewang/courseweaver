/* ===================== Desktop Bridge, Fast Unified Undo & Save ===================== */
let knownSavePath='';
let verSeq=1,verNow=1,savedVer=1,histLocked=false;

const nativeHost=(()=>{
 const available=!!(window.chrome&&window.chrome.webview);
 const post=msg=>{if(!available)return false;window.chrome.webview.postMessage(msg);return true};
 const pending=new Map();
 let seq=0;

 function sendReq(type,fields,timeoutMs){
  return new Promise(resolve=>{
   if(!available){resolve(null);return}
   const reqId='r'+(++seq)+'_'+Date.now();
   const timer=setTimeout(()=>{pending.delete(reqId);resolve({ok:false,cancelled:false,error:'操作超时'})},timeoutMs||180000);
   pending.set(reqId,{resolve:val=>{clearTimeout(timer);resolve(val)}});
   post(Object.assign({type,reqId},fields||{}));
  });
 }

 async function writeFile(suggestedName,kind,content,knownPath){
  if(available){
   const r=await sendReq('saveReq',{name:suggestedName,kind,content:content||'',knownPath:knownPath||''},180000);
   if(r)return r;
  }
  const url=URL.createObjectURL(new Blob([content||''],{type:'text/html;charset=UTF-8'}));
  const a=element('a');a.href=url;a.download=suggestedName;document.body.append(a);a.click();a.remove();
  setTimeout(()=>URL.revokeObjectURL(url),45000);
  return {ok:true,cancelled:false,path:'',name:suggestedName};
 }

 window.__desktopOpenContent=(content,name,confirmOverwrite,filePath)=>{
  if(typeof content!=='string')return;
  const open=()=>{try{openHtmlSwitch(content,name||'网页.html',{knownPath:filePath||'',dirty:false,initialClean:true})}catch(e){note(e.message||'文件打开失败')}};
  if(confirmOverwrite!==false&&model)openWithConfirm(open);
  else open();
 };
 if(available){
  window.chrome.webview.addEventListener('message',e=>{
   let raw=e.data,m=raw;
   if(typeof raw==='string'){
    try{m=JSON.parse(raw)}catch(_){return}
    if(typeof m==='string'){try{m=JSON.parse(m)}catch(_){return}}
   }
   if(!m||typeof m!=='object')return;
   if(m.__cwReply){
    const p=pending.get(m.__cwReply);
    if(p){
     pending.delete(m.__cwReply);
     let payload=m.payload;
     if(typeof payload==='string'){try{payload=JSON.parse(payload)}catch(_){}}
     p.resolve(payload);
    }
    return;
   }
   if(m.action==='openHtml')window.__desktopOpenContent(m.content,m.name,m.flag,m.extra||'');
  });
  window.chrome.webview.postMessage({type:'webReady'});
 }
 $('open').addEventListener('click',e=>{
  if(!available)return;
  e.preventDefault();e.stopImmediatePropagation();
  (async()=>{
   const d=await sendReq('pickReq',{},180000);
   if(d&&typeof d.content==='string')window.__desktopOpenContent(d.content,d.name,true,d.path||'');
  })();
 },true);

 window.addEventListener('keydown',e=>{
  const k=(e.key||'').toLowerCase();
  if(e.key==='F5'||(e.ctrlKey&&!e.shiftKey&&(k==='r'||k==='p'))||(e.ctrlKey&&e.shiftKey&&(k==='i'||k==='j'||k==='r'))||e.key==='F12'){e.preventDefault();e.stopImmediatePropagation()}
  if(e.key==='F11'){e.preventDefault();post({type:'toggleFullscreen'})}
 },true);
 document.addEventListener('contextmenu',e=>{
  if(e.target.closest('input,textarea,[contenteditable],#pageMenu,#pages,.pageEntry'))return;
  e.preventDefault();
 },true);
 return {writeFile,post,available};
})();

/* ---------- Snapshot helper (only used for big document-level operations, never per-keystroke) ---------- */
function snapshotDoc(){
 if(!model)return {home:true,filePath:knownSavePath||'',savedVer:savedVer,ts:Date.now()};
 return {
  html:toHTML(model),
  rule:rule||'auto',
  here:Math.max(0,roots.indexOf(here)),
  size:$('size').value||'auto',
  compact:!!compact,
  filename:filename||'网页.html',
  filePath:knownSavePath||'',
  savedVer:savedVer,
  verBefore:verNow,
  extraNotes:(window.__annoSnapshotExtra?window.__annoSnapshotExtra():''),
  ts:Date.now()
 };
}
function isDirty(){return model?verNow!==savedVer:false}
function markSavedBaseline(path){
 if(!model)return;
 if(path)knownSavePath=path;
 savedVer=verNow;update();
}
function initCleanHistoryForDoc(dirtyNow){
 past=[];future=[];changed=verNow;
 savedVer=dirtyNow?(verNow-1):verNow;
 update();
}

function restoreSnapshot(snap){
 if(!snap)return;
 finishText(false);pageGesture?.cancel();
 if(snap.extraNotes&&window.__annoRestoreExtra){try{window.__annoRestoreExtra(snap.extraNotes)}catch(e){}}
 if(snap.home||!snap.html){
  model=null;selected=null;roots=[];here=null;
  marked.clear();items=[];replica.clear();previewPeers.clear();cardMap.clear();fullMap=frameSource=cacheDoc=oldCanvas=lastSelect=null;
  backgrounds.clear();baseStyle='';styleList=[];allowPlay=false;codeDriven=false;deck=false;
  miniIO.disconnect();$('pages').replaceChildren();$('fields').replaceChildren();$('objects').replaceChildren();
  if(mirror){mirror.body.replaceChildren();mirror.head.querySelectorAll('style').forEach(el=>el.remove())}
  document.body.className='home';document.title='课件工作台';
  knownSavePath=snap.filePath||'';
  if(snap.savedVer!==undefined)savedVer=snap.savedVer;
  $('status').textContent='';
  return;
 }
 const keepPath=knownSavePath;
 loadHtmlCore(snap.html,snap.filename,false,false,{selector:snap.rule||'auto',size:snap.size||'auto',_allowDynamicPrompt:false,noAutoRender:true,deferRender:true});
 document.body.classList.remove('home');
 filename=snap.filename||filename;
 $('filename').textContent=filename;$('filename').title=filename;document.title=filename+' · 课件工作台';
 knownSavePath=snap.filePath||keepPath||'';
 compact=!!snap.compact;
 const idx=Math.min(Math.max(0,snap.here||0),roots.length-1);
 here=roots[idx]||model.body;selected=null;
 $('size').value=['auto','wide','desktop','phone'].includes(snap.size)?snap.size:'auto';
 inspectDocument();resize();resetList();render();drawList(true);
 $('runDynamic').hidden=!hasDynamicScripts(model);
 if(snap.savedVer!==undefined)savedVer=snap.savedVer;
 update();
}

// Open or create a new document on the SAME undo timeline (Ctrl+Z goes back to the previous document).
function openHtmlSwitch(raw,name,opts){
 opts=opts||{};
 if(!model){
  loadHtmlInternal(raw,name,false,{keepHistory:false,initialDirty:opts.dirty!==undefined?opts.dirty:false,_allowDynamicPrompt:!!opts.prompt});
  if(opts.knownPath)knownSavePath=opts.knownPath;
  if(opts.initialClean){savedVer=verNow;update()}
  if(opts.prompt) maybeOfferDynamicPrompt();
  return;
 }
 const before=snapshotDoc();
 before.savedVer=savedVer;before.knownPath=knownSavePath;before.verBefore=verNow;
 const keepPast=past.slice();
 loadHtmlInternal(raw,name,false,{keepHistory:false,initialDirty:true,_allowDynamicPrompt:false,noAutoRender:true});
 past.length=0;past.push(...keepPast);future=[];
 const vBefore=before.verBefore,vAfter=++verSeq;
 verNow=vAfter;changed=vAfter;
 knownSavePath='';
 const kp=opts.knownPath||'';
 if(kp)knownSavePath=kp;
 const after=snapshotDoc();after.verBefore=vBefore;after.savedVer=savedVer;after.knownPath=kp;
 past.push({kind:'custom',label:opts.label||'打开文档',beforeSnap:before,afterSnap:after,vBefore,vAfter,savedVerBefore:before.savedVer,savedVerAfter:savedVer});
 applyPerfAndRefresh();
 update();
 if(opts.prompt)maybeOfferDynamicPrompt();
}

function pushBigSnapshot(beforeSnap,label){
 if(histLocked||!beforeSnap)return;
 const afterSnap=snapshotDoc();
 if(beforeSnap.home===afterSnap.home&&beforeSnap.html===afterSnap.html&&beforeSnap.rule===afterSnap.rule&&beforeSnap.filePath===afterSnap.filePath)return;
 const prevVer=(beforeSnap.verBefore!==undefined?beforeSnap.verBefore:verNow),vAfter=++verSeq;
 verNow=vAfter;changed=vAfter;future=[];
 beforeSnap.savedVer=savedVer;afterSnap.savedVer=savedVer;
 past.push({kind:'custom',label:label||'',beforeSnap,afterSnap,vBefore:prevVer,vAfter,savedVerBefore:savedVer,savedVerAfter:savedVer});
 if(past.length>150)past.shift();
 update();
}

function travelCustom(step,undo){
 const target=undo?step.beforeSnap:step.afterSnap;
 histLocked=true;
 try{restoreSnapshot(target)}finally{histLocked=false}
 verNow=undo?step.vBefore:step.vAfter;changed=verNow;
 if(undo&&step.savedVerBefore!==undefined)savedVer=step.savedVerBefore;
 if(!undo&&step.savedVerAfter!==undefined)savedVer=step.savedVerAfter;
 if(target&&target.knownPath!==undefined)knownSavePath=target.knownPath;
}


async function saveDocument(asCopy=false){
 if(!model){note('请先打开或新建一个网页');return false}
 finishText(true);
 const kind=asCopy?'saveas':'save';
 const known=asCopy?'':knownSavePath;
 let html=toHTML(model);
 if(window.__annoSyncOutput){try{html=window.__annoSyncOutput(html)}catch(e){}}
 const res=await nativeHost.writeFile(filename,kind,html,known);
 if(res&&res.ok){
  markSavedBaseline(res.path||knownSavePath);
  example=false;update();
  note('已保存到：'+(res.path||res.name)+'（仍可 Ctrl+Z 撤销，再按 Ctrl+S 保存）');
  return true;
 }
 if(res&&res.cancelled){note('已取消保存');return false}
 note('保存失败：'+((res&&res.error)||'未知错误'));
 return false;
}
async function saveWorkbenchCopy(){
 if(!model)return false;
 finishText(true);
 try{
  let hForShell=toHTML(model);if(window.__annoSyncOutput){try{hForShell=window.__annoSyncOutput(hForShell)}catch(e){}}
  const state={html:hForShell,name:filename,selector:rule,page:roots.indexOf(here),size:$('size').value,compact,sample:false,extraNotes:window.__annoSnapshotExtra?window.__annoSnapshotExtra():''};
  const code=wrapProject(state);
  const outName=filename.replace(/\.html?$/i,'').replace(/[\\/:*?"<>|]/g,'_')+'_课件.html';
  const res=await nativeHost.writeFile(outName,'project',code,'');
  if(res&&res.ok){
   markSavedBaseline(res.path||knownSavePath);
   note('已保存可继续编辑的课件文件：'+(res.path||res.name));
   return true;
  }
  if(res&&res.cancelled){note('已取消保存');return false}
  note('保存失败：'+((res&&res.error)||'未知错误'));
  return false;
 }catch(e){note('保存失败：'+(e.message||'未知错误'));return false}
}
function exportHtmlDialog(){
 if(!model)return;
 finishText(true);
 let filenameInput,allow;
 const box=ask('导出 HTML 副本','导出一份网页文件到指定位置。导出后仍保留全部撤销记录。','选择位置并导出',()=>{
  let name=filenameInput.value.trim().replace(/[\\/:*?"<>|]/g,'_');
  if(!name)throw Error('请填写文件名。');if(!/\.html?$/i.test(name))name+='.html';
  // 导出网页副本：自动剔除已【禁用此页】的页面（不影响原工作区与 Ctrl+S 保存）
  let exportDoc=model;
  try{
   const hasDisabled=Array.from(model.querySelectorAll('[data-wb-disabled="1"]')).length>0;
   if(hasDisabled){
    exportDoc=model.cloneNode(true);
    exportDoc.querySelectorAll('[data-wb-disabled="1"]').forEach(el=>el.remove());
    exportDoc.querySelectorAll('[data-wb-disabled]').forEach(el=>el.removeAttribute('data-wb-disabled'));
   }
  }catch(_){}
  let html=toHTML(exportDoc,true,allow.checked||!codeDriven);
  // Remove any data-wb-disabled attributes left on other pages in clean copy
  try{html=html.replace(/\sdata-wb-disabled="[^"]*"/g,'')}catch(_){}
  if(window.__annoSyncOutput){try{html=window.__annoSyncOutput(html)}catch(e){}}
  nativeHost.writeFile(name,'export',html,'').then(res=>{
   if(res&&res.ok)note('已导出到：'+(res.path||res.name));
   else if(res&&res.cancelled)note('已取消导出');
   else note('导出失败：'+((res&&res.error)||''));
  });
 });
 const field=inputField('文件名',filename.replace(/\.html?$/i,'')+'_已编辑.html',()=>{});filenameInput=field.lastChild;
 const label=element('label','','check');allow=element('input');allow.type='checkbox';allow.checked=allowPlay;label.append(allow,'保留原脚本运行，启用动画和互动');
 box.append(field);
 if(codeDriven)box.append(label,element('p','仅对可信文件勾选。'+(deck?'这份课件需要脚本才能翻页和互动。不勾选时将导出静态长页。':'不勾选时将禁用脚本，动态内容和翻页可能失效。'),'tip note'));
}
function openWithConfirm(fn){
 if(!model){fn();return}
 const doIt=()=>{try{fn()}catch(e){note(e.message||'打开失败')}update()};
 if(isDirty()){
  ask('打开新文件？','当前修改还没保存。你可以先保存，或直接打开（之后按 Ctrl+Z 可退回当前文档）。','打开（可撤销）',doIt);
  $('actions').prepend(button('先保存再打开',()=>{dialog.close();saveDocument(false).then(ok=>{if(ok)doIt()})}));
 }else doIt();
}

/* ---- Dynamic render (JS-generated content -> editable HTML, keeps SVG SMIL animations) ---- */
function hasDynamicScripts(doc){
 if(!doc)return false;
 return toArray(doc.scripts).some(s=>{const t=(s.type||'').toLowerCase();return (t!=='application/json'&&t!=='application/ld+json'&&(s.textContent||'').trim().length>0)||!!s.src});
}
function staticVisibleLength(doc){
 const c=doc.body.cloneNode(true);c.querySelectorAll('script,style,noscript,template').forEach(x=>x.remove());
 return (c.textContent||'').replace(/\s+/g,'').length;
}
function runDynamicScripts(raw,options={}){
 return new Promise(resolve=>{
  const frame=document.createElement('iframe');
  frame.style.cssText='position:fixed;left:-99999px;top:0;width:1366px;height:900px;visibility:hidden;pointer-events:none;border:0';
  frame.setAttribute('sandbox','allow-scripts allow-same-origin');
  frame.setAttribute('referrerpolicy','no-referrer');
  const csp='default-src \'none\'; script-src \'unsafe-inline\' \'unsafe-eval\'; style-src \'unsafe-inline\'; img-src data: blob:; font-src data:; media-src data: blob:; connect-src \'none\'; form-action \'none\'; base-uri \'none\'';
  let settled=false;
  const cleanup=val=>{if(settled)return;settled=true;clearTimeout(hardTimer);frame.remove();resolve(val)};
  const hardTimer=setTimeout(()=>cleanup(null),12000);
  const injectCsp=html=>{
   if(/<meta[^>]+http-equiv=["']?Content-Security-Policy/i.test(html))return html;
   if(/<head[^>]*>/i.test(html))return html.replace(/<head[^>]*>/i,m=>m+'<meta http-equiv="Content-Security-Policy" content="'+csp+'">');
   return '<!doctype html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="'+csp+'"></head><body>'+html+'</body></html>';
  };
  frame.onload=async()=>{
   if(settled||frame.__done)return;frame.__done=true;
   await new Promise(r=>setTimeout(r,options.delay||1300));
   try{
    const d=frame.contentDocument;
    if(!d||!d.documentElement){cleanup(null);return}
    const clone=new DOMParser().parseFromString(d.documentElement.outerHTML,'text/html');
    clone.querySelectorAll('script').forEach(s=>s.remove());
    cleanup({html:'<!doctype html>\n'+clone.documentElement.outerHTML});
   }catch(e){cleanup(null)}
  };
  frame.srcdoc=injectCsp(raw);
  document.body.appendChild(frame);
 });
}
async function runDynamicRenderOn(raw,name){
 note('正在运行脚本并生成完整页面内容…');
 const beforeSnap=model?snapshotDoc():null;
 const result=await runDynamicScripts(raw,{});
 if(!result||!result.html){note('动态渲染未完成，页面保持不变');return}
 loadHtmlInternal(result.html,name||filename,false,{selector:'body',size:$('size').value,keepHistory:!!beforeSnap,keepKnownPath:true,_allowDynamicPrompt:false});
 if(beforeSnap)pushBigSnapshot(beforeSnap,'渲染后编辑');else markSavedBaseline('');
 // Default pause heavy SVG animations after render so editing is instant (user can resume via ▶ 播放动画). Export keeps animations.
 setTimeout(()=>{
  if(model&&typeof setSvgAnimationsPaused==='function'&&model.querySelectorAll('animate,animateMotion,animateTransform').length>60){
   if(window.__pauseCanvasAnims)window.__pauseCanvasAnims(true);else setSvgAnimationsPaused(true);
   note('已固化动态内容（已自动暂停画布动画保证编辑流畅，点上方「▶ 播放动画」可随时观看；导出文件动画照常） · Ctrl+Z 可撤销');
  }else{
   note('已固化动态内容，脚本已移除 · 可 Ctrl+Z 撤销');
  }
 },80);
}
$('runDynamic').addEventListener('click',()=>{
 if(!model)return;
 const currentHtml=toHTML(model),fname=filename;
 ask('运行脚本生成完整内容','将在安全隔离环境中运行本页脚本（不联网），把脚本生成的表格、卡片、图表、SVG 固化成真实可编辑内容并移除脚本。生成后按 Ctrl+Z 可随时撤销。','开始生成并编辑',()=>{
  runDynamicRenderOn(currentHtml,fname);
 });
});

function applyPerfAndRefresh(){
 // On heavy SVG-animation documents, use compact page list (avoids spawning multiple full-SVG SMIL iframe instances)
 if(model&&model.querySelectorAll('animate, animateMotion, animateTransform').length>80){
  compact=true;
  icon($('density'),compact?'stack':'list');
  $('density').title='大型动画页面：已默认紧凑列表以保证流畅';
 }
}
function maybeOfferDynamicPrompt(){
 if(!model)return;
 if(!hasDynamicScripts(model))return;
 const staticLen=staticVisibleLength(model);
 const scriptChars=toArray(model.scripts).reduce((a,s)=>a+(s.textContent||'').length,0);
 if(staticLen<900&&scriptChars>3000){
  const rawHtml=toHTML(model),fname=filename;
  ask('检测到动态生成的网页','这份网页的内容由脚本生成。先点「渲染后编辑」把内容加载出来再改，画面才完整。','渲染后编辑（推荐）',()=>{
   runDynamicRenderOn(rawHtml,fname);
  });
  if($('actions').firstElementChild)$('actions').firstElementChild.textContent='暂不渲染，直接编辑';
 }
}


/* Hook addPage so newly inserted pages are marked 「待 AI 生成」 and open notes panel */
const __origAddPageForAnno=addPage;
addPage=function(copy=false,anchor=here){
 __origAddPageForAnno.apply(this,arguments);
 // After addPage(), `here` is the new page when copy=false.
 if(!copy&&model&&here&&anchor){
  try{
   if(typeof window.__markNewPageForGeneration==='function'){
    window.__markNewPageForGeneration(here);
    note('已插入新页并标记为「待 AI 生成」 · 在右侧批注框写下要生成的内容，Ctrl+Z 可撤销插入');
   }
  }catch(e){}
 }
};
