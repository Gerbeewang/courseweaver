/* ===================== 缩略图显示修复 v5：与主画布共用同一测量与渲染管线 ===================== */
(()=>{
 if(window.__thumbFixApplied)return;
 window.__thumbFixApplied=true;

 function injectThumbCss(){
  if(document.getElementById('__thumbFixCss'))return;
  const st=document.createElement('style');
  st.id='__thumbFixCss';
  st.textContent=[
   '#pages .pageCard.thumb{grid-template-columns:23px minmax(0,1fr)!important;grid-template-rows:auto auto!important;align-items:start!important;align-content:start!important}',
   '#pages .pageCard.thumb .mini{grid-area:1/2!important;display:block!important;position:relative!important;overflow:hidden!important;align-self:start!important;justify-self:start!important;aspect-ratio:auto!important;border-radius:4px;max-width:none!important;margin:0!important;background:#fff}',
   '#pages .pageCard.thumb .mini>iframe{position:absolute!important;top:0!important;left:0!important;margin:0!important;border:0!important;max-width:none!important;max-height:none!important;transform-origin:0 0!important;display:block!important;background:#fff}',
   '.left .row h2{white-space:nowrap!important;display:flex;align-items:center;gap:6px;flex:none}',
   '.left .row h2 .sub{font-size:12px;white-space:nowrap;color:#59776f;font-weight:400}',
   '.left>.movebar{flex:none!important}',
   '#pages{flex:1 1 0!important;min-height:0!important}'
  ].join('\n');
  document.head.appendChild(st);
 }
 injectThumbCss();

 function col2Width(host){
  const card=host.closest('.pageCard')||host.parentElement;
  if(!card)return Math.max(80,host.clientWidth||140);
  const cr=card.getBoundingClientRect();
  if(cr.width<20)return 0;
  const cs=window.getComputedStyle(card);
  const padL=parseFloat(cs.paddingLeft)||0, padR=parseFloat(cs.paddingRight)||0;
  const col1=parseFloat(cs.gridTemplateColumns.split(' ')[0])||23;
  const gap=parseFloat(cs.columnGap||cs.gridColumnGap)||8;
  const borderX=Math.max(0,card.offsetWidth-cr.width);
  return Math.round((cr.width - borderX - padL - padR - col1 - gap)*10)/10;
 }

 const BOX_RATIO=16/9;
 function fitFrame(host,frame,tw,th,W,H){
  const sc=Math.min(tw/W,th/H);
  const ox=Math.max(0,Math.round((tw-W*sc)/2*100)/100);
  const oy=Math.max(0,Math.round((th-H*sc)/2*100)/100);
  frame.style.width=Math.round(W)+'px';
  frame.style.height=Math.round(H)+'px';
  frame.style.left=ox+'px';
  frame.style.top=oy+'px';
  frame.style.transform='scale('+sc+')';
 }

 function refitHostBox(host){
  const tw=col2Width(host);
  if(tw<20)return null;
  const th=Math.round(tw/BOX_RATIO);
  host.style.setProperty('width',tw+'px','important');
  host.style.setProperty('height',th+'px','important');
  host.style.setProperty('aspect-ratio','auto','important');
  return {tw,th};
 }

 mountMini=function(host){
  if(!host||!host.isConnected||typeof model==='undefined'||!model||!host.pageNode)return;
  if(typeof compact!=='undefined'&&compact)return;
  const source=host.pageNode;
  const box=refitHostBox(host);
  if(!box)return;
  const {tw,th}=box;

  let frame=host.querySelector('iframe');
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
  }
  const doc=frame.contentDocument;
  if(!doc||!doc.body)return;

  const isNative=(source&&source.closest&&source.closest('#stage'));
  let natural=(typeof cwNaturalBoxOf==='function')?cwNaturalBoxOf(source):null;
  if(isNative)natural={W:1600,H:900};
  if(!natural)natural={W:1600,H:900};
  const W=natural.W, H=natural.H;

  const sig=(typeof __cwSigOfNode==='function'?__cwSigOfNode(source):'')+'|'+(source.innerHTML.length||0);
  if(frame.__cwReady==='1'&&frame.__cwSig===sig&&doc.body.childElementCount>0){
   fitFrame(host,frame,tw,th,W,H);
   return;
  }

  try{
   frame.style.width=W+'px';
   frame.style.height=H+'px';
   frame.style.transform='none';
   frame.style.left='0px';frame.style.top='0px';

   const built=(typeof __cwBuildCleanTree==='function')?__cwBuildCleanTree(source):null;
   if(built){
    __cwMountTreeInto(doc,built);
    const pageEl=__cwFindClonedPageEl(doc,source);
    if(isNative&&typeof __cwRenderNativeStageSlide==='function'){
     __cwRenderNativeStageSlide(doc,pageEl,source);
    }else{
     __cwNormalizePageFrame(doc,pageEl,W,H);
    }
    if(source===model.body&&model.body.style&&model.body.style.background){
     pageEl.style.setProperty('background',model.body.style.background,'important');
    }
   }

   frame.__cwSig=sig;
   frame.__cwReady='1';
   fitFrame(host,frame,tw,th,W,H);

   if(typeof resolveAssetsInDocAsync==='function'){
    setTimeout(()=>{try{if(frame.isConnected)resolveAssetsInDocAsync(doc,doc.body)}catch(_){}},120);
   }
  }catch(_){}
 };

 window.addEventListener('resize',()=>{
  clearTimeout(window.__cwThumbRefitT);
  window.__cwThumbRefitT=setTimeout(()=>{
   document.querySelectorAll('#pages .mini').forEach(h=>{
    const box=refitHostBox(h);if(!box)return;
    const f=h.querySelector('iframe');
    if(f&&f.__cwReady==='1'){
     const nat=(typeof cwNaturalBoxOf==='function'&&h.pageNode)?cwNaturalBoxOf(h.pageNode):null;
     fitFrame(h,f,box.tw,box.th,nat?nat.W:1600,nat?nat.H:900);
    }
   });
  },80);
 },{passive:true});

 setInterval(()=>{
  if(typeof model==='undefined'||!model||(typeof compact!=='undefined'&&compact))return;
  document.querySelectorAll('#pages .mini').forEach(host=>{
   const r=host.getBoundingClientRect();
   if(r.bottom>0&&r.top<window.innerHeight)mountMini(host);
  });
 },2000);

 window.__thumbFixApi={
  sweep:()=>{},
  mountVisible:()=>{document.querySelectorAll('#pages .mini').forEach(h=>{const f=h.querySelector('iframe');if(f)f.__cwReady='0';mountMini(h)});return document.querySelectorAll('#pages .mini').length},
  mountAll:()=>window.__thumbFixApi.mountVisible(),
  refreshAll:()=>window.__thumbFixApi.mountVisible()
 };
})();
