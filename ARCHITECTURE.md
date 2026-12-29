# CourseWeaver Architecture

**English** | [简体中文](#简体中文)

This document describes how CourseWeaver is actually implemented today (v1.8.x). Read it before changing the shell, tab lifecycle, build assembler, or MCP bridge — it will save you hours of guessing.

## 1. High-level shape

CourseWeaver is a single-file Windows executable (`courseweaver.exe`). Its shell is **C# WinForms + Microsoft Edge WebView2**; its UI and editor logic are **HTML + vanilla JavaScript**.

- **No npm, webpack, Vite, or frontend framework**: frontend files are plain `<script>` code concatenated by Python at build time and embedded into the EXE as resources.
- **Compiler**: the system .NET Framework 4.0 `csc.exe` — **C# 5 syntax only** (see [CONTRIBUTING.md](CONTRIBUTING.md)).
- **Runtime extraction locations** (all beside the EXE; never `%LOCALAPPDATA%`):
  - Native loader `WebView2Loader.dll` → `cw_runtime\bin\<version>\`.
  - Editor resources `app.html` and `app.ico` → `cw_runtime\web\<version>_<sha256-12-of-app.html>\`, loaded via `SetVirtualHostNameToFolderMapping` as `https://editor.local/app.html?v=<version>` (WebView2 treats this as a normal `https` origin instead of a restricted `file://` origin).
  - MCP server script → `<exe_dir>\mcp\courseware_workbench_mcp.js` (extracted on startup so client configs always point to a script sitting beside `ports/`).
  - WebView2 browser profile → `WebView2Profiles/win_pid...` inside the user-chosen data folder (`CwDataDir`), or under `%TEMP%\CW_Profile_Ephemeral_*` when no data folder is configured (cleaned up in `Program.Main`'s `finally` block after `Application.Run` exits).

## 2. How the frontend is assembled at build time

`shell/prepare_assets.py` is the only script that assembles frontend assets:

1. Reads `src/base.html` — the base editor HTML skeleton containing the 3-column layout and base functions `detect`, `setupPages`, `render`, `travel`, etc.
2. Replaces or rewrites specific base functions by **string anchors/ranges** (for example the range from `function saveProject(){` to `function help(){`), installing the unified undo stack, snapshot restore, and ASCII default filenames.
3. Reads a **hardcoded list of 21 modules** from `src/app/wb_*.js` and concatenates them into the top-level IIFE of the main `<script>`, **before** `const initial=JSON.parse($('example').textContent);`.
   - Adding a new `wb_foo.js` to `src/app/` does **not** include it automatically — add it to `shell/prepare_assets.py` and to `JS_MODULES` in `shell/build.py`.
4. Escapes literal `</script` as `<\/script` and writes `build/app.html`. It also strips the legacy Cloudflare beacon tag from `src/base.html` with a regex whose match count is asserted to be `1`, and renders `build/app.ico`.

Because all `wb_*.js` modules run inside the **same top-level IIFE closure**, they share lexical bindings:

- `model` (`Document` instance — the real courseware DOM tree is mutated here), `roots` (array of recognized page elements), `here` (current page element), `rule` (pagination selector), `filename` (current display name), `knownSavePath` (associated disk path).
- `past` / `future` (unified undo/redo stacks), `verNow` / `savedVer` (current version counter and save baseline; `verNow !== savedVer` means unsaved changes).
- `preview` (reference to the editing-canvas iframe `#screen` document), `mirror`, and `nativeHost` (the bridge object for talking to C#).

> **Common pitfall**: `nativeHost` is a top-level `const` lexical binding — **it is NOT on `window`** (`window.nativeHost` is `undefined`). Reference `nativeHost` directly inside modules. After mutating `model` or its structure, re-sync `roots` (call `window.__mcpSyncRootsFromDom`).

### Module load order

Later modules wrap functions defined by earlier ones. Order is defined in `prepare_assets.py` (mirrored in `shell/build.py`'s `JS_MODULES`):

```
wb_core → wb_annotations → wb_ui → wb_loop → wb_mcp_client → wb_markup
→ wb_ps_tools → wb_format_tool → wb_tool_arbiter → wb_recent → wb_pro_suite
→ wb_diff_review → wb_locate_page → wb_page_box → wb_thumb_fix → wb_stability
→ wb_mcp_pro → wb_disabled_pages → wb_motion → wb_settings → wb_multiwindow
```

(Exact order is the concatenation list at the end of `shell/prepare_assets.py`.)

**Known cognitive cost**: several core functions are wrapped multiple times. For example, `render` is reassigned/wrapped in `wb_markup.js` and again in `wb_stability.js`; thumbnail `mountMini` is reassigned in `wb_thumb_fix.js` and wrapped again in `wb_stability.js`. Before editing one of these functions, search all `wb_*.js` for reassignments of the same name so you don't bypass outer post-processing or break the chain. Note also that `src/` files run only after passing `node --check` **both individually and after concatenation** — individual files reference shared closure variables like `model` that only resolve when combined.

## 3. Desktop shell and tab architecture (`shell/Program.cs`)

### One tab = one WebView2 instance

`MainForm` keeps `_tabs` (`List<TabItem>`) and `_activeTab`:

- **Each `TabItem` owns its own `WebView2` control.** This is deliberate: each tab has its own `past`/`future` undo closures, in-memory `pageNotes` / `markNotes`, DOM state, scroll position, and zoom. Switching tabs **never serializes or reloads the document**.
- **The tab strip is a native WinForms panel** (`_tabStrip`, a double-buffered panel drawn with GDI+ in `DrawTabStripGraphics`, `Dock = Top` above the WebView). Each tab's close button (`×`) sits at `rc.Right - 34` (20px wide) and the `+` button sits at `lastRight + 18` with a divider line, leaving a 32px visual gap between `×` and `+`.
- **Tab switching (`SwitchToTab`) uses Z-order, not `Visible` toggling**:
  - Non-active tabs stay below; the target tab is brought to top with `SetWindowPos(..., HWND_TOP, ..., SWP_NOACTIVATE)`.
  - `CoreWebView2.Resume()` is called if the target was suspended.
  - Tabs switched away from are suspended via `TrySuspendAsync()` after a 1.2s delay (guarded by `SuspendGeneration` so rapid `Ctrl+Tab` doesn't thrash suspend/resume). This dropped tab-switch latency on a 58-page deck from 80–116 ms to ~12 ms median.
  - `WebView2.Focus()` is skipped while inline rename is active (`_activeRenameBox != null`) so focus doesn't steal focus from the rename box.

### Tearing out and moving tabs between windows (zero-reload moves)

- `TabItem.HostForm` tracks which `MainForm` **currently** owns a tab.
- In-process moves (`ImportLiveWebViewTabAsync` / `ImportLiveWebViewTabAtIndexAsync`) remove the `TabItem` from the source `_tabs`, reparent its `WebView` control into the target `MainForm.Controls`, add it to the target `_tabs` at the requested index, and update `tab.HostForm`. The page and JS context stay alive.
- **All callbacks (`WebMessageReceived`, HTTP bridge handling, title sync) must resolve the host via `tab.HostForm`, never a captured `this` closure.** Otherwise a moved tab's messages would go to its old window.
- `openNewWindowReq` (menu 「标签页 → 新建空白独立窗口」, `Ctrl+N`, tear-out) creates `new MainForm(...).Show()` **in the same process**, sharing `_sharedEnv` (`CoreWebView2Environment`). New windows appear in tens of milliseconds and support OLE drag-and-drop (`DoDragDrop`) of tabs.
- **Cross-process moves** (moving a tab into a window belonging to a different EXE process, e.g. one started with `--new-window` or isolated test profile):
  - Source side calls internal bridge tool `__cwTransferExport` via `CallTabBridgeAsync` (HTTP `/exec`) to get HTML **including annotations** plus `filePath`, `rule`, `here` (page index), `size`, `compact`, and `filename`, then C# (`WriteAdoptJsonForTabAsync`) writes them together with `tabId` into a JSON file under `%TEMP%\CW_TabTransfer\adopt_<guid>.json`.
  - Source sends `WM_COPYDATA` (`adoptInHost`) with that JSON path to the target window's HWND.
  - Target runs `AdoptFromJsonFileAsync` → `AdoptHtmlSeamlessAsync`: creates a background `TabItem` **reusing `keepTabId`** (the original `tabId`), waits for its bridge to be ready, and calls `__cwTransferImport` inside the page closure to import HTML and restore pagination rule, page index (`here`), view size and save path (`knownSavePath`) without flashing foreground tabs. Source then closes its old tab. Registry JSON deletion is PID-guarded so the old process never deletes the new process's port file.
  - Why a closure bridge instead of `ExecuteScriptAsync('toHTML(model)')`: `model` and `toHTML` live inside the IIFE closure and are invisible to top-level `ExecuteScriptAsync`.

### Unique window numbers

- Window display numbers (`_winNum`, shown in the window title as `窗口 N`) are assigned by `WindowNumAllocator` using **exclusive file locks**: `<exe_dir>\mcp\winnum_locks\winnum_<N>.lock` opened with `FileShare.None`. The allocator takes the lowest available integer.
- Each `MainForm` releases only its own lock in `OnClosed` (`ReleaseOne`); if a process is killed, Windows closes the file handles and releases the locks automatically. Numbers are reused by later windows. The lock search covers slots 1–999; beyond that (or if the lock folder is not writable) it falls back to a PID-derived number.

### Launch merging (double-clicking EXE or an HTML file)

- When a new process starts without `--new-window` and without `CW_ALLOW_MULTI_INSTANCE=1`, it calls `FindAnyLiveWorkbenchWindow` to find an existing user window.
  - Windows tagged as test-isolated are excluded by window property, **not by screen coordinates** (secondary monitors can have negative X).
  - Process-name matching recognizes both `courseweaver` (current ASCII executable name) and legacy Chinese process/window names.
- If found, the new process sends an IPC command (`WM_COPYDATA`, `openInHost` or `adoptInHost`) to open the file as a new tab in that window, then exits immediately.
- Tests and debugging must set `CW_ALLOW_MULTI_INSTANCE=1` to opt out.

## 4. MCP bridge routing (tab-accurate)

```
AI Client --stdio (JSON-RPC)--> courseware_workbench_mcp.js (Node.js 22+)
    │
    │ HTTP POST http://127.0.0.1:<tab_port>/exec
    │ body: { tool, args, expectedWindowId: tabId }
    ▼
Per-tab HttpListener in C# (StartBridgeForTab, ports starting at 17863)
    │
    │ Verify tab is open && expectedWindowId == tab.TabId
    ▼
CoreWebView2.PostWebMessageAsString({action:'mcpExec', callId, tool, args})
    │
    ▼
That tab's JS handler -> postMessage({type:'mcpBridgeResult', callId, result})
```

- **Discovery via port registry**: each tab writes `<exe_dir>/mcp/ports/<tabId>.json` containing `windowId` (`tabId`), `winNum`, `port`, `pid`, etc. The MCP server scans this folder and validates liveness via `GET /health`. Files left behind by dead PIDs are ignored.
- **Why you should point MCP config at the EXE-adjacent script**: `courseware_workbench_mcp.js` looks for `ports/` relative to its own directory (plus fallback port scan of `17863`–`17878`). Running the script straight out of a git checkout `mcp/` folder to drive an EXE installed elsewhere falls back to scanning only those 16 ports, which may miss tabs assigned higher ports when many are open.
- **Headless self-check**: `capture_screenshot` (`mode: "live"`) and `eval_in_live` run in a separate headless Edge process (`--headless=new`) spawned by the Node.js server, driven over CDP via built-in `WebSocket` after reading `DevToolsActivePort`. They never touch the author's open window. `mode: "window"` uses C# `PrintWindow` to capture the native window including the native tab strip.
- **Non-interactive save**: `save_workbench` with `saveAsPath` writes directly through C# `writeToPathReq` (UTF-8 without BOM, auto-inlining local images) without showing a dialog.

## 5. Invariants for undo, annotations, and saving

1. **Unified timeline `past` / `future`** — `travel(from, to, undo)` dispatches on 6 `kind` values:
   - `'inc'`: incremental closures (`back`/`forward`), used for continuous typing (closures reference live DOM nodes).
   - `'custom'`: full-document HTML snapshots (`snapshotDoc()` / `restoreSnapshot`) for page replacement, insertion, etc.
   - `'anno'` / `'mark'`: text note and visual markup changes.
   - `'rule'`: pagination rule change (`oldRule`/`newRule`); `'homeSwitch'`: returning to home screen / restoring document state.
   - Dirty check: `verNow !== savedVer` (`isDirty()`); `window.__desktopIsDirty()` in `wb_pro_suite.js` additionally checks unsaved annotation history.
2. **Annotations have two lives**: `pageNotes` and `markNotes` live in JS memory while editing, and `toHTML(model)` does **not** include them. Always pass through `window.__annoSyncOutput(html)` to embed `<script id="__wbPageNotes">` and `__wbMarkupNotes` when exporting or transferring a tab. Forgetting this silently drops annotations.
3. **The editing canvas does not run page scripts**: `cleanPreview` strips `<script>` tags and inline event handlers inside `#screen`, and an injected stylesheet (`neutralCSS`) sets `animation:none!important` and `transition:none!important` so courseware animations cannot interfere with editing. Live scripts run in `#player` (preview theater), in MCP headless runs, or in the exported HTML.

## 6. Known legacy baggage and refactoring directions

If you're looking for high-impact cleanup work:

1. **Deep function-wrapping chains**: `render`, `drawList`, `setupPages`, `play` and others are reassigned by multiple `wb_*.js` files. Consolidating them into a small hook/event list (`beforeRender` / `afterRender`) would remove order-sensitivity bugs.
2. **String-anchor patching in `prepare_assets.py`**: replacing function bodies in `base.html` by string position is brittle when `base.html` formatting changes. It fails loudly at build time (never silently), which helps, but extracting explicit extension hooks into `base.html` would be cleaner long-term.
3. **`Program.cs` size**: tab management, HTTP bridges, native dialogs, download handling, and MCP client config installation all live in one large file. Splitting into `partial class MainForm` files (`TabManager.cs`, `BridgeServer.cs`, `McpClientInstaller.cs`) would keep `build.py` nearly unchanged (pass all `.cs` files to `csc.exe`) while lowering newcomer cognitive load.

---

# 简体中文

[English](#courseweaver-architecture) | **简体中文**

本文描述 CourseWeaver **当前的真实实现**（v1.8.x）。准备改外壳、标签生命周期、资源拼装或 MCP 桥之前，建议先读完本文，能省掉大量摸索时间。

## 1. 整体形态

它是一个 Windows 单文件 EXE（`courseweaver.exe`），外壳是 **C# WinForms + Microsoft Edge WebView2**，界面和编辑器逻辑全部是 **HTML + 原生 JavaScript**。

- **没有 npm、webpack、Vite、前端框架**：前端代码是普通 `<script>`，构建时用 Python 拼成一个大文件，作为资源内嵌进 EXE。
- **编译器**：系统自带的 .NET Framework 4.0 `csc.exe` —— **只支持 C# 5 语法**（详见 [CONTRIBUTING.md](CONTRIBUTING.md)）。
- **运行时解包位置**（都在 EXE 同级目录下，不写 `%LOCALAPPDATA%`）：
  - 原生加载器 `WebView2Loader.dll` → `cw_runtime\bin\<version>\`；
  - 界面资源 `app.html`、`app.ico` → `cw_runtime\web\<version>_<sha256-prefix-12>\`，通过 `SetVirtualHostNameToFolderMapping` 映射为虚拟域名 `https://editor.local/app.html?v=<版本号>` 加载（WebView2 把它当作普通 `https` 站点，而不是有诸多限制的 `file://`）；
  - MCP 脚本 → `<exe_dir>\mcp\courseware_workbench_mcp.js`（每次启动释放，确保客户端配置指向的脚本旁边就有 `ports/` 注册表）；
  - WebView2 浏览器配置目录 → 用户指定数据目录下的 `WebView2Profiles/win_pid...`；未指定数据目录时放在 `%TEMP%\CW_Profile_Ephemeral_*`，正常退出时在 `Program.Main` 的 `finally` 块中清理。

## 2. 构建时前端是怎么拼起来的

`shell/prepare_assets.py` 是唯一负责拼装前端资源的脚本：

1. 读取 `src/base.html`（基础编辑器 HTML 骨架，包含三栏布局、`detect` / `setupPages` / `render` / `travel` 等原生函数）。
2. 按**字符串锚点/区间**替换/改写基底里的部分函数（例如 `function saveProject(){` 到 `function help(){` 区间），装入统一撤销栈、快照恢复逻辑和纯英文默认文件名。
3. 读取**硬编码列表中的 21 个模块** `src/app/wb_*.js`，拼接到主 `<script>` 的顶层 IIFE 内部、`const initial=JSON.parse($('example').textContent);` 这一行**之前**。
   - 往 `src/app/` 新增 `wb_foo.js` **不会**自动被拼进去——必须同时加进 `shell/prepare_assets.py` 和 `shell/build.py` 的 `JS_MODULES`。
4. 把字面 `</script` 转义成 `<\/script`，输出 `build/app.html`。同时用计数断言为 `1` 的正则剔除 `src/base.html` 里遗留的 Cloudflare 统计脚本，并渲染出 `build/app.ico`。

因为所有 `wb_*.js` 都在**同一个顶层闭包**里执行，它们共享词法变量：

- `model`（`Document` 实例，课件真正内容在这棵 DOM 树上改）、`roots`（识别出的页面元素数组）、`here`（当前页元素）、`rule`（分页选择器）、`filename`（当前显示文件名）、`knownSavePath`（关联的磁盘路径）。
- `past` / `future`（统一撤销/重做栈）、`verNow` / `savedVer`（当前版本号与保存基线，`verNow !== savedVer` 即未保存）。
- `preview`（主画布 iframe `#screen` 的引用）、`mirror`，以及 `nativeHost`（与 C# 通信的桥对象）。

> **最容易踩的坑**：`nativeHost` 是顶层 `const` 声明的词法变量，**不在 `window` 上**（写 `window.nativeHost` 得到 `undefined`）。模块里直接用 `nativeHost` 即可。改 `model` 或结构后记得重新对齐 `roots`（调用 `window.__mcpSyncRootsFromDom`）。

### 模块拼接顺序

后加载的模块可以包装先加载的函数。顺序定义在 `prepare_assets.py` 末尾拼接串里（`shell/build.py` 的 `JS_MODULES` 与之保持一致）：

```
wb_core → wb_annotations → wb_ui → wb_loop → wb_mcp_client → wb_markup
→ wb_ps_tools → wb_format_tool → wb_tool_arbiter → wb_recent → wb_pro_suite
→ wb_diff_review → wb_locate_page → wb_page_box → wb_thumb_fix → wb_stability
→ wb_mcp_pro → wb_disabled_pages → wb_motion → wb_settings → wb_multiwindow
```

（精确顺序以 `shell/prepare_assets.py` 末尾的拼接列表为准。）

**已知的认知成本（接手者请注意）**：部分核心函数存在多层包装（包装链）。例如 `render` 被 `wb_markup.js` 和 `wb_stability.js` 先后重赋值包装；缩略图 `mountMini` 在 `wb_thumb_fix.js` 重赋值后又在 `wb_stability.js` 被二次包装。修改这些函数前，先全局搜一下同名函数还有哪些重赋值包装，不要绕过现有链条导致外层后处理失效。另外注意：单模块通过 `node --check` 不代表拼接后也能跑（单模块里引用的 `model` 等变量要拼进同一闭包后才存在），所以 `build.py` 对单模块和拼接后的完整脚本都会做语法检查。

## 3. 桌面外壳与多标签架构（`shell/Program.cs`）

### 一个标签 = 一个独立的 WebView2 实例

`MainForm` 维护 `_tabs`（`List<TabItem>`）和 `_activeTab`：

- **每个 `TabItem` 持有自己的 `WebView2` 控件**。这是有意设计：每个标签有自己的 `past`/`future` 撤销闭包、内存中的 `pageNotes` / `markNotes`、DOM 状态、滚动位置和缩放，切换标签**不需要序列化或重载网页**。
- **标签栏是原生 WinForms 面板** `_tabStrip`（双缓冲面板，用 GDI+ 在 `DrawTabStripGraphics` 里自绘，`Dock=Top` 位于网页上方）。每个标签的关闭按钮 `×` 在 `rc.Right - 34`（宽 20px），`+` 按钮在 `lastRight + 18` 并带一条分隔线，使 `×` 和 `+` 之间留出 **32px 视觉空白隔离带**。
- **标签切换（`SwitchToTab`）切 Z-order 层级，而不是切 `Visible`**：
  - 非激活标签保持在下层，目标标签用 `SetWindowPos(..., HWND_TOP, ..., SWP_NOACTIVATE)` 提到最上。
  - 目标若处于休眠状态则调用 `CoreWebView2.Resume()`。
  - 切走的标签延迟 1.2 秒才调用 `TrySuspendAsync()`（用 `SuspendGeneration` 计数防止用户连续按 `Ctrl+Tab` 时反复休眠/唤醒）。这一改动把 58 页课件的切标签延迟从 80–116 ms 降到了约 12 ms 中位数。
  - 内联重命名期间（`_activeRenameBox != null`）跳过 `WebView2.Focus()`，防止抢焦点导致重命名框刚弹出就关闭。

### 拆出独立窗口与跨窗口移动（零重载搬移）

- `TabItem.HostForm` 记录这个标签**当前**属于哪个 `MainForm`。
- **同进程移动**（`ImportLiveWebViewTabAsync` / `ImportLiveWebViewTabAtIndexAsync`）：把 `TabItem` 从源窗口 `_tabs` 移到目标 `_tabs` 指定位置，把 `WebView` 控件从一个 Form 的 `Controls` 重新挂到另一个 Form 下，并更新 `tab.HostForm`。网页本身和 JS 上下文原封不动。
- **所有事件回调（`WebMessageReceived`、HTTP 桥处理、标题同步）都必须通过 `tab.HostForm` 找当前宿主窗口，不能写死闭包里的 `this`**——否则标签搬到窗口 B 后，消息还会发给窗口 A。
- `openNewWindowReq`（菜单「标签页 → 新建空白独立窗口」、`Ctrl+N`、拖出标签）在**同一进程**内 `new MainForm(...).Show()`，共享 `_sharedEnv`（`CoreWebView2Environment`），几十毫秒即可开窗，并支持 OLE 拖拽（`DoDragDrop`）互传标签。
- **跨进程移动**（目标窗口属于另一个 EXE 进程，例如用 `--new-window` 或独立测试配置启动的实例）：
  - 源端通过 `CallTabBridgeAsync`（HTTP `/exec`）调用标签内部闭包桥工具 `__cwTransferExport` 拿到**带批注的 HTML** 及 `filePath`、`rule`、`here`（页码）、`size`、`compact`、`filename`，再由 C#（`WriteAdoptJsonForTabAsync`）连同 `tabId` 一起写进 `%TEMP%\CW_TabTransfer\adopt_<guid>.json`；
  - 源端通过 `WM_COPYDATA`（`adoptInHost`）把 JSON 路径发给目标窗口句柄；
  - 目标端执行 `AdoptFromJsonFileAsync` → `AdoptHtmlSeamlessAsync`：在后台创建新 `TabItem` 并**复用原 `tabId`**（`keepTabId`），等它的桥就绪后调用页内闭包桥 `__cwTransferImport` 导入 HTML 并恢复分页规则/页码/视图设置，不闪前台标签；随后源端关闭旧标签。注册文件（`ports/*.json`）删除有 PID 校验，旧进程不会误删新进程的端口文件。
  - 为什么不能直接 `ExecuteScriptAsync('toHTML(model)')`：`model` 和 `toHTML` 都在 IIFE 闭包内部，顶层 `ExecuteScriptAsync` 访问不到它们。

### 窗口编号不重号

- 窗口显示编号 `_winNum`（标题栏显示的「窗口 N」）由 `WindowNumAllocator` 用**独占文件锁**分配：以 `FileShare.None` 打开 `<exe_dir>\mcp\winnum_locks\winnum_<N>.lock`，取最小可用整数。
- 每个 `MainForm` 关闭时只释放自己占的那把锁（`OnClosed` 里的 `ReleaseOne`）；进程被强杀时由操作系统关闭句柄自动释放。号码可被后续窗口回收利用。搜索范围是 1–999 号槽位，超过 999 个并发窗口或锁目录不可写时退回基于 PID 的兜底号。

### 启动合并（双击 EXE / 双击 HTML 变成新标签）

- 新进程启动时若没有 `--new-window` 且环境变量 `CW_ALLOW_MULTI_INSTANCE != 1`，会先调 `FindAnyLiveWorkbenchWindow` 查找已运行的用户窗口。
  - 测试隔离窗口按窗口属性排除，**不按屏幕坐标排除**（副屏 X 坐标可能是负数）。
  - 进程名匹配同时认 `courseweaver`（当前纯英文 EXE 名）和旧的中文进程/窗口名。
- 找到后通过 `WM_COPYDATA` 发送 IPC 消息（`openInHost` 或 `adoptInHost`）让宿主进程把文件作为新标签打开，当前启动进程随即退出。
- 测试和调试脚本必须设置 `CW_ALLOW_MULTI_INSTANCE=1` 避免串进用户窗口。

## 4. MCP 桥接路由（精确到标签）

```
AI 客户端 --stdio (JSON-RPC)--> courseware_workbench_mcp.js (Node.js 22+)
    │
    │ HTTP POST http://127.0.0.1:<tab_port>/exec
    │ body: { tool, args, expectedWindowId: tabId }
    ▼
每个标签各自的 HttpListener（StartBridgeForTab，端口从 17863 起自动探测）
    │
    │ 校验标签未关闭 && expectedWindowId == tab.TabId
    ▼
CoreWebView2.PostWebMessageAsString({action:'mcpExec', callId, tool, args})
    │
    ▼
该标签页 JS 处理 -> postMessage({type:'mcpBridgeResult', callId, result})
```

- **端口注册表发现**：每个标签往 `<exe_dir>/mcp/ports/<tabId>.json` 写一个注册文件（含 `windowId = tabId`、`winNum`、`port`、`pid` 等），MCP Server 扫描该目录并用 `GET /health` 验证存活。PID 已不存在的残留文件会被忽略。
- **为什么 MCP 配置要指向 EXE 旁边释放出来的脚本**：`courseware_workbench_mcp.js` 会优先在自己所在目录找 `ports/`，找不到才回退扫描 `17863`–`17878` 端口。如果你直接用 git 仓库 `mcp/` 下的脚本去连装在别处的 EXE，就只能扫这 16 个端口——标签开得多分到更高端口时可能连不上。
- **无头浏览器自检**：`capture_screenshot`（`mode: "live"`）和 `eval_in_live` 由 Node.js 侧另起一个 Edge `--headless=new` 进程（读 `DevToolsActivePort` 后用内置 `WebSocket` 走 CDP 控制），完全不占用作者正在用的窗口。`mode: "window"` 则在 C# 端用 `PrintWindow` 截原生窗口（含顶部原生标签栏）。
- **非交互保存**：`save_workbench` 传了 `saveAsPath` 时通过 C# `writeToPathReq` 直接写盘（UTF-8 无 BOM，自动内嵌本地图片），不弹对话框。

## 5. 撤销、批注与保存的几个不变量

1. **统一时间线 `past` / `future`**：`travel(from, to, undo)` 按 6 种 `kind` 分发：
   - `'inc'`：增量闭包（`back`/`forward`），用于连续打字（闭包引用当时的 DOM 节点）；
   - `'custom'`：整文档 HTML 快照（`snapshotDoc()` / `restoreSnapshot`），用于整页替换、插页等结构变化；
   - `'anno'` / `'mark'`：文字批注 / 圈画图钉变更；
   - `'rule'`：分页规则切换（记录 `oldRule`/`newRule`）；`'homeSwitch'`：返回起始页/恢复文档状态切换。
   - 脏检查看 `verNow !== savedVer`（`isDirty()`）；`wb_pro_suite.js` 里的 `window.__desktopIsDirty()` 还会把未保存的批注历史算进去。
2. **批注有两份状态**：`pageNotes` 和 `markNotes` 编辑时存在 JS 内存里，`toHTML(model)` **不会**自动带上它们！导出或跨进程搬移标签时必须调用 `window.__annoSyncOutput(html)` 嵌入 `<script id="__wbPageNotes">` 和 `__wbMarkupNotes`，否则批注会静默丢失。
3. **编辑画布不执行页面脚本**：`cleanPreview` 会去掉 `#screen` 预览里的 `<script>` 和行内事件属性，并通过注入样式表 `neutralCSS`（`animation:none!important`、`transition:none!important`）禁用动画过渡，防止课件脚本和动画干扰编辑状态。要看脚本效果请用 `#player`（预览剧场）、MCP 无头渲染或导出的 HTML。

## 6. 已知历史包袱与重构方向

如果有精力做重构，这几处收益最大：

1. **函数包装链过深**：`render`、`drawList`、`setupPages`、`play` 等在多个 `wb_*.js` 里被层层重赋值包装，对拼接顺序敏感。长期可以收敛成钩子/事件列表（如 `beforeRender` / `afterRender`），模块只注册回调。
2. **`prepare_assets.py` 字符串锚点替换脆弱**：按字符串位置替换 `base.html` 函数体，一旦 `base.html` 内部格式变动就会找不到锚点（好在构建会显式报错中断，不会静默出错）。长期可以把扩展点抽成 `base.html` 里的正式钩子接口。
3. **`Program.cs` 单文件偏大**：多标签管理、HTTP 桥、原生对话框、下载处理、MCP 客户端配置安装都集中在一个类里。未来可拆成多个 `partial class MainForm` 文件（`TabManager.cs`、`BridgeServer.cs`、`McpClientInstaller.cs`），`build.py` 只需把多个 `.cs` 一起传给 `csc.exe` 即可，能大幅降低新人接手成本。
