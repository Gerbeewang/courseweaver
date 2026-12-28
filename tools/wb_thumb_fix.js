/* ===================== 缩略图显示修复 v2：严格铺满不变形 / 尺寸实时跟随外框 ===================== */
(()=>{
 if(typeof mountMini!=='function'||window.__thumbFixApplied)return;
 window.__thumbFixApplied=true;

 // Master CSS: lock .mini to aspect ratio and NEVER let CSS Grid stretch it away from its box
 function injectThumbCss(){
  if(document.getElementById('__thumbFixCss'))return;
  const st=document.createElement('style');
  st.id='__thumbFixCss';
  st.textContent=[
   '#pages .mini, #pages .pageCard .mini{aspect-ratio:16/9!important;height:auto!important;max-height:none!important;min-height:0!important;align-self:start!important;justify-self:stretch!important;width:100%!important;overflow:hidden!important;position:relative!important;flex:none!important}',
   '#pages .pageCard.thumb{align-items:start!important}',
   '#pages .mini iframe.miniFrame{position:absolute!important;margin:0!important;border:0!important;max-width:none!important;max-height:none!important;transform-origin:0 0!important;background:#fff!important;display:block!important}'
  ].join('\n');
  document.head.appendChild(st);
 }
 injectThumbCss();

 function applyFrameScale(host, frame, W, H){
  if(!host||!frame||!W||!H)return;
  const hw=host.clientWidth, hh=host.clientHeight;
  if(hw<10||hh<10)return;
  const scale=Math.min(hw/W, hh/H);
  const ox=Math.max(0, Math.round((hw - W*scale)/2*100)/100);
  const oy=Math.max(0, Math.round((hh - H*scale)/2*100)/100);
  frame.style.width = W + 'px';
  frame.style.height = H + 'px';
  frame.style.left = ox + 'px';
  frame.style.top = oy + 'px';
  frame.style.transform = 'scale(' + scale + ')';
 }

 // ResizeObserver per host: whenever host size changes for ANY reason (selection, grid row stretch, sidebar resize, zoom), re-fit iframe immediately
 const hostRO = new ResizeObserver(entries=>{
  for(const entry of entries){
   const host = entry.target;
   const frame = host.querySelector('iframe.miniFrame');
   const W = parseFloat(host.dataset.dimW||'0'), H = parseFloat(host.dataset.dimH||'0');
   if(frame && W>0 && H>0){
    applyFrameScale(host, frame, W, H);
   }
  }
 });

 mountMini = function(host){
  if(!host||!host.isConnected||typeof model==='undefined'||!model)return;
  const source=host.pageNode;
  if(!source)return;

  let frame=host.querySelector('iframe.miniFrame');
  if(!frame){
   host.replaceChildren();
   frame=document.createElement('iframe');
   frame.className='miniFrame';
   frame.setAttribute('sandbox','allow-same-origin');
   frame.tabIndex=-1;
   frame.setAttribute('aria-hidden','true');
   frame.inert=true;
   frame.title='页面缩略图';
   host.appendChild(frame);
   host.dataset.dimW='';
   host.dataset.dimH='';
  }
  try{hostRO.observe(host)}catch(_){}

  const doc=frame.contentDocument;
  if(!doc)return;

  // Content signature: skip expensive DOM rebuild if identical and already ready — BUT ALWAYS re-fit scale below!
  const sig=(source.outerHTML.length)+'|'+(source.textContent||'').length+'|'+(source.getAttribute('style')||'');
  const alreadyReady=(frame.dataset.sig===sig && frame.dataset.ready==='1' && doc.body.children.length>0);

  if(alreadyReady){
   const W=parseFloat(host.dataset.dimW||'0'), H=parseFloat(host.dataset.dimH||'0');
   if(W>0&&H>0)applyFrameScale(host,frame,W,H);
   return;
  }

  const bClone=model.body.cloneNode(false);
  let target=source.cloneNode(true);
  if(typeof activate==='function')activate(target);

  if(source===model.body){
   for(const c of source.childNodes)bClone.appendChild(c.cloneNode(true));
  }else{
   let content=target;
   for(let p=source.parentElement;p&&p!==model.body;p=p.parentElement){
    const shell=p.cloneNode(false);
    shell.removeAttribute('id');
    shell.classList.add('__miniShell');
    shell.appendChild(content);
    content=shell;
   }
   bClone.appendChild(content);
  }

  if(typeof cleanPreview==='function')cleanPreview(bClone);
  bClone.querySelectorAll('aside.notes,.notes,.speaker-notes,header.toolbar,a.skip').forEach(n=>n.remove());

  doc.documentElement.className=model.documentElement.className||'';
  for(const attr of ['data-theme','style']){
   const v=model.documentElement.getAttribute(attr);
   if(v!==null)doc.documentElement.setAttribute(attr,v);else doc.documentElement.removeAttribute(attr);
  }
  doc.body.className=model.body.className||'';

  const miniCss=[
   'html,body{margin:0!important;padding:0!important;overflow:hidden!important;background:#fff!important;position:static!important;width:auto!important;height:auto!important;transform:none!important;min-height:0!important;max-height:none!important}',
   'body,body *.__miniShell{position:static!important;left:0!important;top:0!important;right:auto!important;bottom:auto!important;margin:0!important;padding:0!important;width:auto!important;height:auto!important;max-width:none!important;min-width:0!important;min-height:0!important;transform:none!important;border:0!important;box-shadow:none!important;background:transparent!important;overflow:visible!important;display:block!important;opacity:1!important;visibility:visible!important;pointer-events:none!important}',
   '.reveal,.rv,.fragment{opacity:1!important;visibility:visible!important;transform:none!important}',
   '.tab-panel.current{opacity:1!important;visibility:visible!important}',
   '.tab-panel:not(.current){display:none!important}'
  ].join('\n');

  doc.head.replaceChildren();
  const base=(typeof baseStyle!=='undefined'&&baseStyle)?baseStyle:'';
  const neut=(typeof neutralCSS!=='undefined'&&neutralCSS)?neutralCSS:'';
  const st=doc.createElement('style');
  st.textContent=base+'\n'+neut+'\n'+miniCss;
  doc.head.appendChild(st);

  doc.body.replaceChildren(...Array.from(bClone.childNodes).map(n=>doc.adoptNode(n)));

  let pageEl=null;
  try{
   const nonShell=Array.from(doc.body.querySelectorAll('*')).filter(e=>!e.classList.contains('__miniShell'));
   const firstCls=(source.className&&typeof source.className==='string')?source.className.trim().split(/\s+/)[0]:'';
   pageEl=nonShell.find(e=>e.tagName===source.tagName&&firstCls&&e.classList.contains(firstCls))||nonShell[0]||doc.body;
  }catch(_){pageEl=doc.body}

  const placePage=()=>{
   if(!pageEl)return;
   try{
    pageEl.style.setProperty('position','relative','important');
    pageEl.style.setProperty('left','0','important');
    pageEl.style.setProperty('top','0','important');
    pageEl.style.setProperty('margin','0','important');
    pageEl.style.setProperty('visibility','visible','important');
    pageEl.style.setProperty('opacity','1','important');
    pageEl.style.setProperty('display','block','important');
    pageEl.style.setProperty('transform','none','important');
   }catch(_){}
  };

  const finalize=(cacheSig)=>{
   try{
    placePage();
    let realW=0,realH=0;
    if(pageEl&&pageEl!==doc.body){
     const r=pageEl.getBoundingClientRect();
     realW=r.width||pageEl.offsetWidth||0;
     realH=r.height||pageEl.offsetHeight||0;
     if(realW<200||realH<120){
      const cs=doc.defaultView.getComputedStyle(pageEl);
      realW=parseFloat(cs.width)||realW;
      realH=parseFloat(cs.height)||realH;
     }
    }
    if(!(realW>=200&&realH>=120)){
     realW=1280;
     if(pageEl&&pageEl!==doc.body){pageEl.style.setProperty('width','1280px','important');pageEl.style.setProperty('height','auto','important');pageEl.style.setProperty('min-height','720px','important');}
     realH=Math.min(2400,Math.max(720,(pageEl||doc.body).getBoundingClientRect().height||doc.body.scrollHeight||720));
    }
    const W=Math.round(realW), H=Math.round(realH);
    host.dataset.dimW=String(W);
    host.dataset.dimH=String(H);
    // Lock host aspect ratio to the slide's true ratio (16:9 for 1920x1080) and apply via inline important so nothing overrides
    host.style.setProperty('aspect-ratio', W+'/'+H, 'important');
    host.style.setProperty('height', 'auto', 'important');
    host.style.setProperty('max-height', 'none', 'important');
    applyFrameScale(host,frame,W,H);
    if(cacheSig){
     frame.dataset.sig=sig;
     frame.dataset.ready='1';
    }
   }catch(_){}
  };

  finalize(true);
  setTimeout(()=>finalize(true),160);
  setTimeout(()=>finalize(true),480);
  if(doc.fonts&&doc.fonts.ready)doc.fonts.ready.then(()=>setTimeout(()=>finalize(true),30)).catch(()=>{});
 };

 // Periodic lightweight sweep ONLY re-fits scale on cached frames (does NOT re-parse DOM) to guarantee zero stale scale
 function sweepVisible(){
  if(typeof model==='undefined'||!model||(typeof compact!=='undefined'&&compact))return;
  document.querySelectorAll('#pages .mini').forEach(host=>{
   const r=host.getBoundingClientRect();
   if(r.bottom>0&&r.top<window.innerHeight&&r.height>0){
    mountMini(host);
   }
  });
 }
 setInterval(sweepVisible,2500);

 function ensureMainPreviewFix(){
  try{
   const scr=document.getElementById('screen');
   const d=scr&&scr.contentDocument;
   if(!d||!d.head)return;
   let st=d.getElementById('__wbRevealFix');
   if(!st){
    st=d.createElement('style');st.id='__wbRevealFix';
    st.textContent='.reveal{opacity:1!important;visibility:visible!important} aside.notes{display:none!important}';
    d.head.appendChild(st);
   }
  }catch(_){}
 }
 setInterval(ensureMainPreviewFix,1500);
 if(typeof render==='function'&&!window.__thumbRenderHooked){
  window.__thumbRenderHooked=true;
  const origRender=render;
  render=function(){
   const r=origRender.apply(this,arguments);
   setTimeout(ensureMainPreviewFix,30);
   return r;
  };
 }
 window.__thumbFixApi={
  sweep:sweepVisible,
  mountVisible:()=>{sweepVisible();return document.querySelectorAll('#pages .miniFrame').length},
  mountAll:()=>{let n=0;document.querySelectorAll('#pages .mini').forEach(el=>{mountMini(el);n++});return n},
  refreshAll:()=>{document.querySelectorAll('#pages .mini').forEach(h=>{h.querySelectorAll('iframe').forEach(f=>{delete f.dataset.ready;delete f.dataset.sig});mountMini(h)});return document.querySelectorAll('#pages .mini').length}
 };
})();
