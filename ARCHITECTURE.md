# 架构说明（给要改代码的人）

这份文档描述课件工作台**当前的实现**（v1.8.3+）。第一次接触代码前建议先读完本文，能省掉很多摸索的时间。

## 1. 整体形态

它是一个 Windows 单文件 EXE（`courseweaver.exe`），外壳是 **C# WinForms + Microsoft Edge WebView2**，界面和编辑器逻辑全部是 **HTML + 原生 JS**。

- **没有 npm、没有 webpack/vite、没有前端框架**：前端代码是普通 `<script>`，构建时用 Python 拼成一个大文件，内嵌进 EXE 的资源里。
- **C# 编译器用系统自带的 .NET Framework 4.0 `csc.exe`**：只支持 C# 5 语法（详见 CONTRIBUTING.md）。
- **运行时解包位置**（都在 EXE 同级目录下，不写 `%LOCALAPPDATA%`）：
  - 原生加载器 `WebView2Loader.dll` 释放到 `cw_runtimebin\<版本号>\`；
  - 界面资源 `app.html`、`app.ico` 释放到 `cw_runtime\web\<版本号>_<app.html的SHA256前12位>\`，通过 `SetVirtualHostNameToFolderMapping` 映射为虚拟域名 `https://editor.local/app.html?v=<版本号>` 加载（WebView2 把它当作普通 https 站点，而不是有诸多限制的 `file://`）；
  - MCP 脚本释放到 EXE 同级的 `mcp\courseware_workbench_mcp.js`。
  - WebView2 的浏览器配置文件放在用户指定的数据目录下（`WebView2Profiles/win_pid...`），未指定时放在系统临时目录（`%TEMP%` 下的 `CW_Profile_Ephemeral_*` 或 `CW_SessTemp`，整个进程退出后清理）。

## 2. 构建时前端是怎么拼起来的

`shell/prepare_assets.py` 是唯一负责拼装前端资源的脚本：

1. 读取 `src/base.html`（基础编辑器 HTML 骨架，包含三栏布局、原生 `detect`/`setupPages`/`render`/`travel` 等函数）。
2. 按字符串锚点（如 `function saveProject(){` 到 `function help(){` 区间）替换/改写基底里的部分原生函数，加入统一撤销栈、快照恢复等逻辑。
3. 读取**硬编码列表**中的 21 个 `src/app/` 模块（在 `prepare_assets.py` 中逐个变量读取，最后拼接到主 `<script>` 的顶层 IIFE 内部、`const initial = JSON.parse($('example').textContent);` 这一行**之前**）。注意：往 `src/app/` 新增 `wb_xxx.js` 不会自动被拼进去，必须同时在 `prepare_assets.py` 和 `shell/build.py` 的 `JS_MODULES` 里加上。
4. 把 `<script>` 里的字面 `</script` 转义为 `<\/script`，输出 `build/app.html`。

因为所有 `wb_*.js` 都在**同一个顶层闭包**里执行，它们共享词法变量：

- `model`（`Document` 实例，课件真正内容在这棵 DOM 树上改）、`roots`（识别出的页面元素数组）、`here`（当前页元素）、`rule`（分页选择器）。
- `past` / `future`（统一撤销/重做栈）、`verNow` / `savedVer`（当前版本号与保存基线，`verNow !== savedVer` 即未保存）。
- `preview`（主画布 iframe `#screen` 的 DOM 引用）、`mirror`（主画布里复制的预览文档）。

> **最容易踩的坑**：`nativeHost` 是顶层 `const` 声明的词法变量，**不在 `window` 上**（写 `window.nativeHost` 得到 `undefined`）。模块里直接用 `nativeHost` 即可。改 `model` 或结构后记得重新对齐 `roots`（`window.__mcpSyncRootsFromDom` 就是做这件事的）。

### 模块拼接顺序（后加载的模块可以包装先加载的函数）

当前顺序（硬编码在 `prepare_assets.py` 模块读取段和末尾拼接串中，同时 `shell/build.py` 的 `JS_MODULES` 也需保持一致）：

```
wb_core → wb_annotations → wb_ui → wb_loop → wb_mcp_client → wb_markup
→ wb_ps_tools → wb_format_tool → wb_tool_arbiter → wb_recent → wb_pro_suite
→ wb_diff_review → wb_locate_page → wb_page_box → wb_thumb_fix → wb_stability
→ wb_mcp_pro → wb_disabled_pages → wb_motion → wb_settings → wb_multiwindow
```

**已知的认知成本（接手者请注意）**：部分核心函数存在多层包装（包装链），例如 `render` 被 `wb_markup.js`（`:836`）和 `wb_stability.js`（`:608`）先后重赋值包装；`mountMini` 缩略图函数在 `wb_thumb_fix.js` 重赋值后又在 `wb_stability.js`（`:625`）被二次包装。修改这些函数前，先全局搜一下同名函数还有哪些包装，不要绕过现有链条直接改最内层导致外层的后处理失效。

## 3. 桌面外壳与多标签架构（`shell/Program.cs`）

### 标签 = 独立的 WebView2 实例

`MainForm` 里维护 `_tabs`（`List<TabItem>`）和 `_activeTab`：

- **每个 `TabItem` 持有自己的 `WebView2` 控件**。这是有意设计：每个标签的 `past/future` 撤销闭包、`pageNotes`/`markNotes`（批注平时存在内存 Map/数组里）、DOM 状态、`scroll` 和缩放天然隔离，切换标签时**不需要序列化和重载网页**。
- **标签栏是原生 WinForms 面板** `_tabStrip`（自绘 GDI+，位于窗口最上方 `Dock=Top`）。注意：用 CDP 的 `Page.captureScreenshot` 截不到这个原生标签栏（它只截网页内容），要看整个窗口得用 Win32 `PrintWindow` 或屏幕截图。
- **标签切换（`SwitchToTab`）用 Z-order 切换而不是隐藏**：
  - 把所有非激活标签保留在层级下方，把目标标签提到最上面（`SetWindowPos(..., HWND_TOP, ..., SWP_NOACTIVATE)`）。
  - 切换目标若处于休眠状态则调用 `CoreWebView2.Resume()`。
  - 切走的标签延迟 1.2 秒后才调用 `TrySuspendAsync()`（防止用户连续按 `Ctrl+Tab` 反复休眠唤醒）。这一改动把 58 页课件的切标签延迟从 80–116 ms 降到了约 12 ms。

### 拆出独立窗口与跨窗口移动（零重载搬移）

- `TabItem.HostForm` 记录这个标签**当前**属于哪个 `MainForm`。
- 同进程内移动标签（`ImportLiveWebViewTabAsync` / `ImportLiveWebViewTabAtIndexAsync`）只是把 `TabItem` 从源窗口的 `_tabs` 移到目标窗口的 `_tabs`，把 `WebView` 控件从一个 Form 的 `Controls` 移除再 Add 到另一个 Form，并更新 `tab.HostForm`。
- 所有事件回调（`WebMessageReceived`、`TabAcceptLoop`、标题同步）**都必须通过 `tab.HostForm` 找当前宿主窗口**，不能写死闭包里的 `this`——否则标签搬到窗口 B 后，它的消息还会发给窗口 A。
- `openNewWindowReq`（顶部「标签页 → 新建空白独立窗口」菜单、快捷键 `Ctrl+N`）在**同一进程**内直接 `new MainForm(...).Show()`。共享同一个 `CoreWebView2Environment`（`_sharedEnv`），所以新开独立窗口只要几十毫秒，且支持 OLE 拖拽互传标签（`DoDragDrop`）。
- 跨进程移动（例如和 `--new-window` 启动的另一个独立进程合并）才走兜底方案：导出 HTML（经 `__annoSyncOutput` 嵌入批注）写入临时 JSON 文件 → 目标进程后台建新标签加载并 `restoreSnapshot` 恢复页码/分页规则 → 成功后关闭源标签。

### 窗口编号不重号

- 窗口显示编号 `_winNum` 由 `WindowNumAllocator` 通过**独占文件锁**（`<EXE_dir>/mcp/winnum_locks/winnum_<N>.lock`，`FileShare.None`）分配最小空闲整数。
- 每个 `MainForm` 关掉时只释放自己占的那个文件锁（`OnClosed` 里 `ReleaseOne`），进程被强杀时由操作系统释放句柄。正常并发规模下编号不会重复，空出来的号码还能被新窗口接着用（上限搜索 999 个锁位，极端情况下超过 999 个同时窗口或锁目录无权限时才走 PID 兜底号）。

### 启动合并（双击 EXE / 双击 HTML 变成新标签）

- 默认（无 `--new-window` 且环境变量 `CW_ALLOW_MULTI_INSTANCE != 1`）启动新进程时，会先通过 `FindAnyLiveWorkbenchWindow` 查找已运行的用户窗口（排除带 `CW_TEST_ISOLATED` 属性的测试窗口，**不按屏幕坐标排除**，因为副屏 X 坐标可能为负数）。
- 找到后通过 `WM_COPYDATA` 发送 `openInHost` 消息给宿主进程开新标签，然后当前启动进程直接退出。
- 测试脚本必须设置 `CW_ALLOW_MULTI_INSTANCE=1` 来隔离。

## 4. MCP 桥接路由（精确到标签）

```
AI Client --stdio--> courseware_workbench_mcp.js (Node.js)
    │
    │ HTTP POST http://127.0.0.1:<tab_port>/exec
    │ body: { tool, args, expectedWindowId: tabId }
    ▼
TabItem 自己的 HttpListener（StartBridgeForTab，端口从 17863 起自动探测空闲）
    │
    │ 校验 tab 未关闭 && expectedWindowId == tab.TabId
    ▼
CoreWebView2.PostWebMessageAsString({action:'mcpExec', callId, tool, args})
    │
    ▼
该标签页 JS 执行 -> postMessage({type:'mcpBridgeResult', callId, result})
```

- **注册表发现**：每个标签往 `<EXE_dir>/mcp/ports/<tabId>.json` 写一个注册文件（含 `windowId = tabId`、`winNum`、`port`、`pid` 等），MCP Server 扫描这个目录并用 `/health` 存活验证。
- **无头浏览器自检**：`capture_screenshot`（`mode="live"`）和 `eval_in_live` 在 Node 侧通过 Edge `--headless=new` 独立运行（读取 `DevToolsActivePort` 后用内置 WebSocket 走 CDP），不经过 C# 窗口。
- **非交互保存**：`save_workbench` 传 `saveAsPath` 时在 `wb_mcp_pro.js` 中通过 C# `writeToPathReq` 直接写文件，不走保存对话框。

## 5. 撤销、批注与保存的几个不变量

1. **统一时间线 `past` / `future`**：
   - `kind:'inc'`：增量闭包（`back`/`forward`），适用于连续打字等操作。注意闭包引用当时的 DOM 节点。
   - `kind:'custom'`：全量 HTML 快照（`snapshotDoc()` / `restoreSnapshot`），用于整页替换、插页、分页规则变更等结构变化。
   - `kind:'anno'` / `kind:'mark'`：文字批注 / 图钉圈画批注变更。
   - `kind:'rule'`：分页规则切换（`wb_stability.js` 记录 `oldRule/newRule`）；`kind:'homeSwitch'`：返回起始页与恢复文档切换。
   `travel(from,to,undo)` 根据这 6 种 `kind` 分发处理。
   - `verNow !== savedVer` 代表有未保存修改；`isDirty()` 和 `wb_pro_suite.js` 的 `window.__desktopIsDirty()` 都基于这个判断（后者还会把未保存的批注历史算进去）。
2. **批注存储的两面性**：`pageNotes` 和 `markNotes` 在编辑时存在 JS 内存里，`toHTML(model)` **不会**自动把它们写进 HTML！必须调用 `window.__annoSyncOutput(html)` 才会嵌入 `<script id="__wbPageNotes">` 和 `__wbMarkupNotes`。导出和跨进程转移标签时务必过这一层。
3. **编辑画布不跑脚本**：`#screen` 里的预览（`cleanPreview`）会禁用 `<script>` 和动画，防止课件脚本篡改编辑状态。要看脚本效果用 `#player`（预览剧场）、MCP 无头渲染或导出后的 HTML。

## 6. 已知历史包袱与改进方向

如果后续有精力重构，这几处最值得下手：

1. **函数包装链过深**：`render`、`drawList`、`setupPages`、`play` 等在多个 `wb_*.js` 里被层层包装。后续可以收敛成单一的事件总线或钩子列表（`beforeRender` / `afterRender`），每个模块只注册回调，不再重赋值全局函数。
2. **`prepare_assets.py` 字符串锚点替换脆弱**：它用字符串位置替换 `base.html` 里的函数体，一旦 `base.html` 内部格式改动会导致锚点找不到而中断构建（构建会主动报错，不会静默出错）。长期可以把基底里的钩子抽成正式接口。
3. **`Program.cs` 单文件偏大**：多标签管理、MCP 桥接、原生对话框、资源下载解析、设置与 MCP 客户端写入都集中在一个类里。未来可拆成 `TabManager.cs`、`BridgeServer.cs`、`McpClientInstaller.cs` 等分部类（`partial class MainForm`），保持 `build.py` 只需把多个 `.cs` 一起传给 `csc.exe` 即可。
