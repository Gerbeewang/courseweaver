/* ===================== 统一动效系统（Apple 级：一套曲线/节奏、解释状态变化、可打断、只动合成属性、尊重减少动态） ===================== */
(()=>{
 if(window.__cwMotionLoaded)return;
 window.__cwMotionLoaded=true;

 // Inject canonical motion tokens & rules at end of documentElement (highest cascade order for these rules only)
 const style=document.createElement('style');
 style.id='__cwMotionSystem';
 style.textContent=`
  :root{
   /* ONE motion language — no module should invent its own curves/durations */
   --cw-ease-out:cubic-bezier(0.22,1,0.36,1);
   --cw-ease-in:cubic-bezier(0.4,0,1,1);
   --cw-ease-std:cubic-bezier(0.4,0,0.2,1);
   --cw-t-press:80ms;
   --cw-t-instant:100ms;
   --cw-t-fast:140ms;
   --cw-t-base:200ms;
   --cw-t-slow:280ms;
   --cw-spring:cubic-bezier(0.2,0.9,0.25,1);
  }

  /* 1. Press feedback: instant response on press, gentle spring-back on release (buttons only, never inputs/dialogs) */
  body:not(.home) header button:not(:disabled),
  body:not(.home) .center>.bar button:not(:disabled),
  #markupBar button:not(:disabled),
  #pageMenu button:not(:disabled),
  #saveMoreDropdown button:not(:disabled),
  .wbTabs button:not(:disabled),
  .ovFilter:not(:disabled),
  .ovMiniBtn:not(:disabled){
   transition:transform var(--cw-t-press) var(--cw-ease-out),
              background-color var(--cw-t-fast) var(--cw-ease-std),
              border-color var(--cw-t-fast) var(--cw-ease-std),
              color var(--cw-t-fast) var(--cw-ease-std),
              box-shadow var(--cw-t-fast) var(--cw-ease-std);
   will-change:auto;
  }
  body:not(.home) header button:not(:disabled):active,
  body:not(.home) .center>.bar button:not(:disabled):active,
  #markupBar button:not(:disabled):active{
   transform:scale(0.965);
  }

  /* 2. Tool active state & tab active state: color crossfade instead of flash */
  #markupBar button.isArbiterActive,#markupBar button.isArbiterBrush{transition:background-color var(--cw-t-base) var(--cw-ease-std),color var(--cw-t-base) var(--cw-ease-std),border-color var(--cw-t-base) var(--cw-ease-std),transform var(--cw-t-press) var(--cw-ease-out)}
  #wbTabs button,.wbTabs button{transition:background-color var(--cw-t-fast) var(--cw-ease-std),color var(--cw-t-fast) var(--cw-ease-std),box-shadow var(--cw-t-fast) var(--cw-ease-std),transform var(--cw-t-press) var(--cw-ease-out)}
  #saveMoreDropdown .smItem{transition:background-color var(--cw-t-fast) var(--cw-ease-std),transform var(--cw-t-press) var(--cw-ease-out)}
  .ovRow,.wbNoteItem,.recItem,.stepItem,.mcpStep{transition:background-color var(--cw-t-fast) var(--cw-ease-std),border-color var(--cw-t-fast) var(--cw-ease-std),box-shadow var(--cw-t-fast) var(--cw-ease-std),transform var(--cw-t-press) var(--cw-ease-out)}

  /* 3. Dialogs & native backdrop: native discrete transition (enter + exit, interruptible, zero JS close-delay races) */
  @media (prefers-reduced-motion:no-preference){
   dialog{
    transition:opacity var(--cw-t-base) var(--cw-ease-out),
               transform var(--cw-t-base) var(--cw-ease-out),
               overlay var(--cw-t-slow) var(--cw-ease-out) allow-discrete,
               display var(--cw-t-slow) var(--cw-ease-out) allow-discrete;
   }
   dialog:not([open]){opacity:0;transform:translateY(8px) scale(0.985)}
   dialog[open]{opacity:1;transform:translateY(0) scale(1)}
   @starting-style{dialog[open]{opacity:0;transform:translateY(10px) scale(0.985)}}

   dialog::backdrop{
    transition:opacity var(--cw-t-base) var(--cw-ease-out),
               overlay var(--cw-t-slow) var(--cw-ease-out) allow-discrete,
               display var(--cw-t-slow) var(--cw-ease-out) allow-discrete;
   }
   dialog:not([open])::backdrop{opacity:0}
   dialog[open]::backdrop{opacity:1}
   @starting-style{dialog[open]::backdrop{opacity:0}}

   /* Fullscreen preview theater: fade + subtle zoom so user knows it covers the workspace */
   #player{
    transition:opacity var(--cw-t-base) var(--cw-ease-out),
               transform var(--cw-t-slow) var(--cw-ease-out),
               overlay var(--cw-t-slow) var(--cw-ease-out) allow-discrete,
               display var(--cw-t-slow) var(--cw-ease-out) allow-discrete;
   }
   #player:not([open]){opacity:0;transform:scale(0.99)}
   #player[open]{opacity:1;transform:scale(1)}
   @starting-style{#player[open]{opacity:0;transform:scale(0.99)}}

   /* 4. Right-click menu & save dropdown: come from trigger direction, leave cleanly */
   #pageMenu{
    transition:opacity var(--cw-t-fast) var(--cw-ease-out),
               transform var(--cw-t-fast) var(--cw-ease-out),
               display var(--cw-t-fast) var(--cw-ease-out) allow-discrete;
   }
   #pageMenu[hidden]{display:none;opacity:0;transform:translateY(-4px) scale(0.985)}
   #pageMenu:not([hidden]){opacity:1;transform:translateY(0) scale(1)}
   @starting-style{#pageMenu:not([hidden]){opacity:0;transform:translateY(-5px) scale(0.985)}}

   #menuShade{transition:opacity var(--cw-t-fast) var(--cw-ease-out),display var(--cw-t-fast) var(--cw-ease-out) allow-discrete}
   #menuShade[hidden]{opacity:0}
   #menuShade:not([hidden]){opacity:1}

   #saveMoreDropdown{
    transition:opacity var(--cw-t-fast) var(--cw-ease-out),
               transform var(--cw-t-fast) var(--cw-ease-out),
               display var(--cw-t-fast) var(--cw-ease-out) allow-discrete;
   }
   #saveMoreDropdown:not(.open){display:none!important;opacity:0;transform:translateY(-4px) scale(0.985)}
   #saveMoreDropdown.open{display:block!important;opacity:1;transform:translateY(0) scale(1)}
   @starting-style{#saveMoreDropdown.open{opacity:0;transform:translateY(-5px) scale(0.985)}}

   /* 5. Status toast #notice: enter from bottom, leave back to bottom (single position anchor, opacity+translate only) */
   #notice{
    transition:opacity var(--cw-t-base) var(--cw-ease-out),
               transform var(--cw-t-base) var(--cw-ease-out),
               display var(--cw-t-base) var(--cw-ease-out) allow-discrete;
   }
   #notice[hidden]{display:none;opacity:0;transform:translate(-50%,8px)}
   #notice:not([hidden]){opacity:1;transform:translate(-50%,0)}
   @starting-style{#notice:not([hidden]){opacity:0;transform:translate(-50%,8px)}}

   /* 6. Right panel tab switch & overview switch: soft 3px settle (class-driven, auto-removed on end) */
   .cw-panel-enter{animation:cwPanelIn var(--cw-t-fast) var(--cw-ease-out)}
   @keyframes cwPanelIn{from{opacity:0;transform:translateY(3px)}to{opacity:1;transform:translateY(0)}}

   /* 7. Page number tick & status text crossfade */
   #position.cw-num-tick{animation:cwNumTick var(--cw-t-fast) var(--cw-ease-out)}
   @keyframes cwNumTick{0%{opacity:.35;transform:translateY(3px)}100%{opacity:1;transform:translateY(0)}}
   #status{transition:color var(--cw-t-base) var(--cw-ease-std),background-color var(--cw-t-base) var(--cw-ease-std)}
   #position{display:inline-block;min-width:52px;text-align:center}

   /* 8. Floating canvas page pill (explains where you landed after switching page; never blocks input) */
   #cwPagePill{
    position:fixed;z-index:2147482000;pointer-events:none;
    padding:5px 12px;border-radius:999px;
    font:600 12px/1.2 -apple-system,BlinkMacSystemFont,"Segoe UI","Microsoft YaHei",sans-serif;
    letter-spacing:.2px;
    background:rgba(20,42,38,.86);color:#f3fbf8;
    box-shadow:0 4px 16px rgba(8,32,27,.18);
    backdrop-filter:blur(8px);-webkit-backdrop-filter:blur(8px);
    opacity:0;transform:translate(-50%,6px) scale(.97);
    transition:opacity var(--cw-t-base) var(--cw-ease-out),transform var(--cw-t-base) var(--cw-ease-out);
   }
   #cwPagePill.cw-show{opacity:1;transform:translate(-50%,0) scale(1)}

   /* 9. Subtle optical crossfade on canvas frame wrapper only during page change (class removed on animationend so no lasting compositor layer cost) */
   #screen.cw-canvas-fade{animation:cwCanvasFade var(--cw-t-fast) var(--cw-ease-out)}
   @keyframes cwCanvasFade{0%{opacity:.55}100%{opacity:1}}

   /* 10. Global load progress hairline (pure transform sweep, GPU composited) */
   #cwLoadBar{
    position:fixed;left:0;right:0;top:0;height:2px;z-index:2147483000;pointer-events:none;overflow:hidden;
    opacity:0;transition:opacity var(--cw-t-fast) var(--cw-ease-out);
   }
   #cwLoadBar.cw-on{opacity:1}
   #cwLoadBar>i{
    display:block;height:100%;width:38%;
    background:linear-gradient(90deg,rgba(7,105,89,0),#0b8c76 45%,#1ec8a5 75%,rgba(30,200,165,0));
    transform:translateX(-110%);
    animation:cwLoadSweep 1.15s var(--cw-ease-std) infinite;
   }
   @keyframes cwLoadSweep{0%{transform:translateX(-110%)}100%{transform:translateX(360%)}}

   /* 11. Loop incoming banner & draft banner & evidence toast smooth entrance */
   #loopIncomingBanner,#cwDraftBanner,#__evShotToast,#loopBar{
    transition:opacity var(--cw-t-base) var(--cw-ease-out),transform var(--cw-t-base) var(--cw-ease-out);
   }
  }

  /* Dark-mode friendly pill/banner adjustments (does not recolor the whole light editor, keeps overlays legible) */
  @media (prefers-color-scheme:dark){
   #cwPagePill{background:rgba(15,23,42,.9);color:#f1f5f9;box-shadow:0 4px 18px rgba(0,0,0,.35)}
  }

  /* Narrow window: dialog enters without large offsets (prevents overflow feel) */
  @media (max-width:560px){
   dialog:not([open]){transform:scale(0.98)}
   @starting-style{dialog[open]{transform:scale(0.98)}}
  }

  html.cw-motion-off *, html.cw-motion-off *::before, html.cw-motion-off *::after{animation:none!important;transition:none!important}
  /* Respect system Reduce Motion globally & authoritatively */
  @media (prefers-reduced-motion:reduce){
   *,*::before,*::after{animation-duration:.001ms!important;animation-iteration-count:1!important;transition-duration:.001ms!important;transition-delay:0ms!important;scroll-behavior:auto!important}
   #cwLoadBar{display:none!important}
  }
 `;
 (document.documentElement||document.head).appendChild(style);

 // Manual override support (e.g. settings toggle can force reduce motion)
 let forceReduced=false;
 window.addEventListener('message',()=>{}); // no-op keep clean

 // ---------- Page number tick on #position change ----------
 let lastPosText=null;
 const posEl=document.getElementById('position');
 if(posEl){
  new MutationObserver(()=>{
   const t=posEl.textContent;
   if(t===lastPosText)return;
   const hadValue=lastPosText!==null; // don't animate initial mount
   lastPosText=t;
   if(!hadValue||forceReduced)return;
   posEl.classList.remove('cw-num-tick');
   void posEl.offsetWidth;
   posEl.classList.add('cw-num-tick');
  }).observe(posEl,{childList:true,characterData:true,subtree:true});
 }

 // ---------- Page pill + canvas optical crossfade on page switch ----------
 let pillEl=null,pillTimer=null;
 function showPagePill(pageIdx,total){
  if(forceReduced)return;
  try{
   const scr=document.getElementById('screen');
   if(!scr||!scr.isConnected)return;
   // Add optical crossfade on iframe element itself (GPU opacity only, removed on end)
   scr.classList.remove('cw-canvas-fade');
   void scr.offsetWidth;
   scr.classList.add('cw-canvas-fade');
   clearTimeout(scr.__cwFadeTimer);
   scr.__cwFadeTimer=setTimeout(()=>{try{scr.classList.remove('cw-canvas-fade')}catch(_){}},170);

   // Position pill at top-center of visible canvas area (inside #space bounds)
   const space=document.getElementById('space');
   const r=(space||scr).getBoundingClientRect();
   if(!pillEl){
    pillEl=document.createElement('div');pillEl.id='cwPagePill';pillEl.setAttribute('aria-hidden','true');
    document.body.appendChild(pillEl);
   }
   pillEl.textContent='第 '+(pageIdx+1)+' 页'+(total?'  ·  共 '+total+' 页':'');
   pillEl.style.left=Math.round(r.left+r.width/2)+'px';
   pillEl.style.top=Math.round(r.top+14)+'px';
   pillEl.classList.add('cw-show');
   clearTimeout(pillTimer);
   pillTimer=setTimeout(()=>{try{if(pillEl)pillEl.classList.remove('cw-show')}catch(_){}},1050);
  }catch(_){}
 }

 // Observe #position changes to show the page pill whenever user switches pages (click card, back/next, arrow keys, locate)
 if(posEl){
  let prevPageNum=null;
  new MutationObserver(()=>{
   const txt=(posEl.textContent||'').trim();
   const m=txt.match(/^(\d+)\s*\/\s*(\d+)/);
   if(!m)return;
   const cur=parseInt(m[1],10);
   if(prevPageNum!==null&&cur!==prevPageNum){showPagePill(cur-1,parseInt(m[2],10))}
   prevPageNum=cur;
  }).observe(posEl,{childList:true,characterData:true,subtree:true});
 }

 // ---------- Right panel content crossfade on tab switch (watch body class wbNotesMode / wbAllOvMode & #wbTabs active) ----------
 function pulsePanel(el){
  if(forceReduced||!el)return;
  el.classList.remove('cw-panel-enter');
  void el.offsetWidth;
  el.classList.add('cw-panel-enter');
 }
 document.addEventListener('click',e=>{
  const t=e.target&&e.target.closest?e.target.closest('#tabObjEdit,#tabPageNotes,#tabAllNotes'):null;
  if(!t)return;
  setTimeout(()=>{
   if(document.body.classList.contains('wbAllOvMode'))pulsePanel(document.getElementById('wbAllNotesPanel'));
   else if(document.body.classList.contains('wbNotesMode'))pulsePanel(document.getElementById('wbNotesPanel'));
   else pulsePanel(document.getElementById('panel'));
  },15);
 },false);

 // ---------- Global load progress bar (show during heavy loads e.g. dynamic render / big file open) ----------
 let barEl=null,barTimer=null;
 function setLoading(on,autoHideMs){
  if(forceReduced)return;
  if(!barEl){
   barEl=document.createElement('div');barEl.id='cwLoadBar';barEl.innerHTML='<i></i>';document.body.appendChild(barEl);
  }
  clearTimeout(barTimer);
  if(on){
   barEl.classList.add('cw-on');
   if(autoHideMs)barTimer=setTimeout(()=>setLoading(false),autoHideMs);
  }else{
   barEl.classList.remove('cw-on');
  }
 }
 // Auto-detect model switch -> brief progress bar while canvas mounts
 let lastModelRef=(typeof model!=='undefined')?model:null;
 let checkTimer=setInterval(()=>{
  try{
   if(typeof model!=='undefined'&&model!==lastModelRef){
    lastModelRef=model;
    if(model){setLoading(true);setTimeout(()=>setLoading(false),450)}
   }
  }catch(_){}
 },250);
 setTimeout(()=>clearInterval(checkTimer),20000); // only monitor first 20s of startup/open

 // API for manual control & tests
 window.__motionApi={
  setReducedMotion(on){forceReduced=!!on;if(on){document.documentElement.classList.add('cw-motion-off')}else{document.documentElement.classList.remove('cw-motion-off')}},
  isReducedMotion(){return forceReduced||window.matchMedia('(prefers-reduced-motion: reduce)').matches},
  showPagePill,
  setLoading,
 };
})();
