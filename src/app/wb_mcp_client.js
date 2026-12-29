/* ===================== MCP Bridge Client (供本地智能体通过 MCP 直接接管工作台) ===================== */
(()=>{
 let mcpRunning=false,mcpPort=0;

 function postToHost(obj){if(window.chrome&&window.chrome.webview)window.chrome.webview.postMessage(obj)}

 async function startMcpBridge(){
  if(!window.chrome||!window.chrome.webview)return;
  return new Promise(resolve=>{
   const reqId='mcpStart_'+Date.now();
   const h=e=>{
    let m=e.data;if(typeof m==='string'){try{m=JSON.parse(m)}catch(_){return}if(typeof m==='string'){try{m=JSON.parse(m)}catch(_){return}}}
    if(m&&m.__cwReply===reqId){
     window.chrome.webview.removeEventListener('message',h);
     let p=m.payload;if(typeof p==='string'){try{p=JSON.parse(p)}catch(_){}}
     mcpRunning=!!(p&&p.ok);mcpPort=(p&&p.port)||0;
     updateMcpBadge();
     resolve(mcpRunning);
    }
   };
   window.chrome.webview.addEventListener('message',h);
   window.chrome.webview.postMessage({type:'mcpBridgeStart',reqId,port:17863});
  });
 }

 function updateMcpBadge(){
  const el=$('wbMcpStatusText');
  if(el){
   el.textContent=mcpRunning?('已开启 · 端口 '+mcpPort+'（本地智能体可直接接管）'):'未开启';
   el.style.color=mcpRunning?'#096859':'#8a7a55';
  }
 }
 window.__updateMcpBadge=updateMcpBadge;

 // Execute MCP tool calls on the live workbench model (all mutating tools go through record/snapshot undo stack -> Ctrl+Z works!)
 async function execTool(tool,args){
  args=args||{};
  // Delegate fine-grained / batch / screenshot / live-preview tools to Pro MCP module
  if(typeof window.__mcpProExec==='function'&&window.__mcpProBypass!==tool){
   try{
    const proRes=await window.__mcpProExec(tool,args);
    if(proRes!==undefined)return proRes;
   }catch(proErr){
    return {ok:false,error:'MCP Pro 工具异常：'+String(proErr&&proErr.message||proErr)};
   }
  }
  // Dynamic tools that are added on pro side via bridge names
  if(['get_mcp_install_info','edit_page','manage_styles','manage_page','batch','open_preview','close_preview'].includes(tool))return {ok:false,error:'MCP Pro 模块未就绪'};
  switch(tool){
   case 'get_workbench_status':
    return {
     ok:true,
     isHome:!model,
     fileName:filename||null,
     pageCount:model?roots.length:0,
     currentPageIndex:model?roots.indexOf(here)+1:0,
     isDirty:model?isDirty():false,
     hasUndo:past.length>0,
     hasRedo:future.length>0,
     mcpPort:mcpPort,
     documentInstruction:(window.__annoGetDocInstruction?window.__annoGetDocInstruction():''),
     workflowHint:'你可以先用 list_pages 查看每页批注，再用 get_page_html 读取某页源码，修改后调用 update_page_html 替换（作者界面会实时更新且可 Ctrl+Z 撤销），或者用 insert_page 在指定位置插入新页，完成后调用 mark_notes_done 把已处理的批注标为完成，并 save_workbench 保存。'
    };

   case 'list_pages':{
    if(!model)return {ok:false,error:'工作台当前没有打开课件'};
    const list=[];
    const arr=window.__annoStructuredList?window.__annoStructuredList():[];
    arr.forEach((m,idx)=>{
     const n=roots[idx];
     const tag=m.pageTag|| (n&&n.tagName?n.tagName.toLowerCase():'div');
     list.push({
      pageIndex:idx+1,
      pageId:m.pageId,
      title:pageTitle(n),
      tag:tag,
      selectorClass:typeof n.className==='string'?n.className:'',
      intent:m.intent,
      pendingNotes:m.activeNotes,
      markupNotes:(window.__markupApi?window.__markupApi.getNotes().filter(mk=>!mk.done&&mk.pageUid===n.getAttribute('data-wb-uid')).map(mk=>({id:mk.id,kind:mk.kind,text:mk.text,targetElements:(mk.hitElements||[]).map(h=>h.text).slice(0,4)})):[]),
      isCurrent:here===n,
      charCount:(n.outerHTML||'').length,
     });
    });
    return {ok:true,fileName:filename,pageCount:list.length,documentInstruction:window.__annoGetDocInstruction?window.__annoGetDocInstruction():'',pages:list};
   }

   case 'get_page_html':{
    if(!model)return {ok:false,error:'工作台当前没有打开课件'};
    const idx=resolvePageIndex(args);
    if(idx<0||idx>=roots.length)return {ok:false,error:'页码超出范围（共 '+roots.length+' 页）'};
    const n=roots[idx];
    // Navigate to this page so author sees it
    navigate(n);
    // Return outerHTML of that page element
    const wrap=model.createElement('div');wrap.appendChild(n.cloneNode(true));
    const meta=(window.__annoStructuredList?window.__annoStructuredList():[])[idx];
    return {
     ok:true,
     pageIndex:idx+1,
     pageId:n.getAttribute('data-wb-uid')||'',
     title:pageTitle(n),
     intent:meta?meta.intent:'keep',
     pendingNotes:meta?meta.activeNotes:[],
     documentInstruction:window.__annoGetDocInstruction?window.__annoGetDocInstruction():'',
     html:n.outerHTML,
     note:'修改后用 update_page_html 传回这一页的完整 HTML（不要包含 <html>/<body> 外层包裹）。不要修改 data-wb-uid 属性，否则该页批注将丢失关联。'
    };
   }

   case 'update_page_html':{
    if(!model)return {ok:false,error:'工作台当前没有打开课件'};
    const idx=resolvePageIndex(args);
    if(idx<0||idx>=roots.length)return {ok:false,error:'页码超出范围（共 '+roots.length+' 页）'};
    if(typeof args.html!=='string'||!args.html.trim())return {ok:false,error:'html 参数不能为空'};

    // Strip any outer html/body wrappers if agent mistakenly sent full page
    let fragHtml=args.html.trim();
    const codeMatch=fragHtml.match(/```(?:html)?\s*([\s\S]*?)```/i);
    if(codeMatch)fragHtml=codeMatch[1].trim();

    const oldNode=roots[idx];
    const wrap=model.createElement('div');
    // If agent passed full document, extract the matching page from it by index or uid
    if(/<html[\s>]/i.test(fragHtml)){
     const fullDoc=new DOMParser().parseFromString(fragHtml,'text/html');
     const detected=detect(fullDoc,rule||'auto').list;
     if(detected.length>idx)fragHtml=detected[idx].outerHTML;
     else return {ok:false,error:'传入的完整 HTML 中识别出的页数少于目标页码 '+ (idx+1) +'，请只传该页的 HTML 片段'};
    }
    wrap.innerHTML=fragHtml;
    let newNode=wrap.firstElementChild;
    if(!newNode){return {ok:false,error:'解析后没有有效的 HTML 元素'}}

    // Preserve identity attributes & class if missing
    const uid=oldNode.getAttribute('data-wb-uid');
    if(uid)newNode.setAttribute('data-wb-uid',uid);
    if(!newNode.getAttribute('data-p')&&oldNode.hasAttribute('data-p'))newNode.setAttribute('data-p',oldNode.getAttribute('data-p'));

    const preSnap=snapshotDoc();
    const parent=oldNode.parentNode;
    parent.replaceChild(newNode,oldNode);
    if(typeof window.__mcpSyncRootsFromDom==='function')window.__mcpSyncRootsFromDom(newNode,idx);else{roots[idx]=newNode;here=newNode}
    const afterSnap=snapshotDoc();
    const prevVer=verNow,vAfter=++verSeq;verNow=vAfter;changed=vAfter;future=[];
    past.push({kind:'custom',label:'替换页面内容',beforeSnap:preSnap,afterSnap,vBefore:prevVer,vAfter,savedVerBefore:savedVer,savedVerAfter:savedVer});
    if(past.length>150)past.shift();
    clearCards();drawList(true);render(true);update();
    note('智能体已修改第 '+(idx+1)+' 页（可 Ctrl+Z 撤销）');
    return {ok:true,pageIndex:idx+1,message:'已更新第 '+(idx+1)+' 页并显示在工作台中'};
   }

   case 'insert_page':{
    if(!model)return {ok:false,error:'工作台当前没有打开课件'};
    const rawAfter=args.afterPageIndex!==undefined?(+args.afterPageIndex):(roots.length);
    const pos=rawAfter<=0?-1:Math.min(roots.length-1,rawAfter-1);
    const refNode=pos>=0?roots[pos]:roots[0];
    if(!refNode)return {ok:false,error:'当前没有可插入位置的页面'};
    let newNode;
    if(typeof args.html==='string'&&args.html.trim()){
     const wrap=model.createElement('div');wrap.innerHTML=args.html.trim();
     newNode=wrap.firstElementChild;
    }
    if(!newNode){
     newNode=refNode.cloneNode(false);
     const h=model.createElement('h2');h.textContent=args.title||'新生成页面';
     const p=model.createElement('p');p.textContent='智能体新增页面';
     newNode.append(h,p);
    }
    if(newNode.removeAttribute)newNode.removeAttribute('data-wb-uid');
    const targetIndex=pos+1; // 0 means very first
    const preSnap=snapshotDoc();
    if(pos<0)refNode.parentNode.insertBefore(newNode,refNode);
    else refNode.after(newNode);
    if(args.intent||args.note){
     if(window.__mcpSetPageNote)window.__mcpSetPageNote(newNode,args.intent||'modify',args.note||'');
    }
    if(typeof window.__mcpSyncRootsFromDom==='function')window.__mcpSyncRootsFromDom(newNode,targetIndex);else{roots.splice(targetIndex,0,newNode);here=newNode}
    const afterSnap=snapshotDoc();
    const prevVer=verNow,vAfter=++verSeq;verNow=vAfter;changed=vAfter;future=[];
    past.push({kind:'custom',label:'插入页面',beforeSnap:preSnap,afterSnap,vBefore:prevVer,vAfter,savedVerBefore:savedVer,savedVerAfter:savedVer});
    if(past.length>150)past.shift();
    clearCards();drawList(true);render(true);update();
    note('智能体插入了新页面（第 '+(targetIndex+1)+' 页）');
    return {ok:true,pageIndex:targetIndex+1,message:'已插入新页到第 '+(targetIndex+1)+' 页'};
   }

  case 'mark_notes_done':{
    if(!model)return {ok:false,error:'工作台当前没有打开课件'};
    let count=0;
    if(typeof args.pageIndex==='number'){
     const idx=resolvePageIndex(args);
     if(idx>=0&&idx<roots.length){
      const n=roots[idx];
      count+=(window.__mcpMarkNotesDoneOnNode?window.__mcpMarkNotesDoneOnNode(n):0);
     }
    }else{
     // Mark all dispatched/active notes done (or only those explicitly completed)
     count+=(window.__mcpMarkAllNotesDone?window.__mcpMarkAllNotesDone(args.pageIds||null):0);
    }
    update();drawList();
    return {ok:true,completedCount:count,message:'已标记完成 '+count+' 条批注'};
   }

   case 'set_page_note':{
    if(!model)return {ok:false,error:'工作台当前没有打开课件'};
    const idx=resolvePageIndex(args);
    if(idx<0||idx>=roots.length)return {ok:false,error:'页码超出范围'};
    if(window.__mcpSetPageNote)window.__mcpSetPageNote(roots[idx],args.intent||'modify',args.note||'');
    update();drawList();
    return {ok:true,message:'已设置第 '+(idx+1)+' 页批注'};
   }

   case 'set_active_page':
   case 'navigate_to_page':{
    if(!model)return {ok:false,error:'工作台当前没有打开课件'};
    const idx=resolvePageIndex(args);
    if(idx<0||idx>=roots.length)return {ok:false,error:'页码超出范围'};
    navigate(roots[idx]);
    return {ok:true,currentPage:idx+1};
   }

   case 'undo':{
    doUndo();
    return {ok:true,currentUndoable:past.length>0};
   }

   case 'save_workbench':{
    const ok=await saveDocument(false);
    return {ok,message:ok?'已保存课件 HTML':'保存被取消或失败（若是首次保存需要用户在弹窗中选择位置）'};
   }

   case 'get_whole_html':{
    if(!model)return {ok:false,error:'工作台当前没有打开课件'};
    return {ok:true,fileName:filename,html:toHTML(model)};
   }
  }
  return {ok:false,error:'未知工具: '+tool};
 }

 function resolvePageIndex(args){
  if(args.pageIndex!==undefined&&args.pageIndex!==null)return parseInt(args.pageIndex,10)-1;
  if(args.pageId&&model){
   const found=roots.findIndex(n=>n.getAttribute('data-wb-uid')===args.pageId);
   return found;
  }
  return model?roots.indexOf(here):-1;
 }

 // Handle commands from C# local HTTP bridge
 if(window.chrome&&window.chrome.webview){
  window.chrome.webview.addEventListener('message',e=>{
   let raw=e.data,m=raw;
   if(typeof raw==='string'){try{m=JSON.parse(raw)}catch(_){return}if(typeof m==='string'){try{m=JSON.parse(m)}catch(_){return}}}
   if(m&&m.action==='mcpExec'&&m.callId){
    (async()=>{
     let res;
     try{
      res=await execTool(m.tool,m.args||{});
     }catch(err){
      res={ok:false,error:String(err&&err.stack||err)};
     }
     window.chrome.webview.postMessage({type:'mcpBridgeResult',callId:m.callId,result:JSON.stringify(res)});
    })();
   }
  });
 }

 // Auto-start MCP bridge when workbench loads
 startMcpBridge().then(()=>updateMcpBadge());
 window.__mcpExecBridge=execTool;
 window.__mcpClient={
  start:startMcpBridge,
  isRunning:()=>mcpRunning,
  port:()=>mcpPort,
  execTool, // exposed for testing
 };
})();
