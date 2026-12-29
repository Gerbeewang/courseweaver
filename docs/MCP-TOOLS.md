# MCP Tools and Protocol

**English** | [简体中文](#简体中文)

CourseWeaver exposes editing capabilities to local AI agents through the [Model Context Protocol (MCP)](https://modelcontextprotocol.io/). The server script lives in the repository at `mcp/courseware_workbench_mcp.js`, is copied to `release/mcp/` at build time, and is extracted to `mcp\courseware_workbench_mcp.js` **next to `courseweaver.exe`** on every app launch.

## How it works

```
AI client (stdio JSON-RPC)
        │
        ▼
courseware_workbench_mcp.js  (Node.js 22+ process, zero npm dependencies)
        │  HTTP 127.0.0.1:<port>/exec  (carries expectedWindowId)
        ▼
Per-tab HttpListener inside courseweaver.exe (ports auto-assigned starting at 17863)
        │
        ▼
That tab's own WebView2 instance (runs JS to modify the courseware)
```

Key design points:

- **Every tab has its own HTTP port**: even 5 tabs inside the same window each have their own `HttpListener`. C# checks `expectedWindowId` against `tab.TabId` and rejects mismatches.
- **Headless Chromium self-verification**: `capture_screenshot` (`mode="live"`, the default) and `eval_in_live` don't touch your open editor window — the MCP server launches a background headless Edge browser, runs the page's scripts for real, and returns screenshots or JS results to the AI.
- **Zero npm dependencies**: `courseware_workbench_mcp.js` uses only Node built-ins (`http`, `fs`, `path`, `os`, `net`, `child_process`) and Node's built-in global `WebSocket` / `fetch` (available without flags in **Node 22+**). Make sure `node` on your client's `PATH` is **Node 22 or newer**.

## Target binding rules (preventing edits to the wrong tab)

When multiple tabs or CourseWeaver windows are open:

1. **Unbound state**: document read/write tools return `{ ok: false, needTargetWindow: true }` together with the list of available targets. The AI never guesses which tab to modify.
2. **Binding**: call `set_target_window` with `windowId` (recommended — this is the tab's `tabId`) or `port`.
3. **Single-target auto-connect**: if only one tab exists on the machine, it connects automatically without requiring an explicit bind.
4. **After a tab closes**: once the bound tab is closed by the user, all requests targeting it return `targetWindowClosed: true`. They **never** fall back or switch to another tab.

---

## Tool reference (25 tools)

Parameters marked with `*` are required.

### Window & tab management

| Tool | Parameters | Description |
|---|---|---|
| `list_windows` | none | Lists all editable targets (each tab and each standalone window counts as one item). Returns `windowId`, `tabId`, `winNum`, `tabIndex`, `tabLabel`, `customTitle`, `fileName`, `pageCount`, `currentPage`, `isDirty`, `port`, `isActiveTab`, etc. |
| `set_target_window` | `windowId`, `port` (one of the two) | Binds all subsequent operations to a specific tab. |
| `activate_target_window` | `windowId` (optional, defaults to current bound target) | Brings the target tab to front and raises its host window on the user's screen. |
| `open_new_workbench_window` | `filePath`, `asTab`, `html` | Opens a new window or tab. By default opens a standalone window; pass `asTab: true` to add a tab in the current window. Pass `filePath` to open a file from disk, or `html` to load HTML source (in standalone-window mode the HTML is loaded into the new window in memory — no temporary `.html` file is written to disk). |

### Status, page reading & navigation

| Tool | Parameters | Description |
|---|---|---|
| `get_workbench_status` | none | Returns current file name, page count, current page index, unsaved flag, MCP port, etc. |
| `list_pages` | none | Lists every page's index, title, `data-wb-uid`, intent, pending text notes, and pending pin/markup notes. |
| `get_page_html` | `pageIndex` or `pageId` | Reads full HTML of a given page and switches the workbench to it. If both are omitted, defaults to the **page currently being viewed** (don't accidentally edit the wrong page). |
| `get_whole_html` | none | Returns the standalone HTML string of the entire document. |
| `navigate_to_page` | `pageIndex` * | Navigates to a page (1-based index). |
| `set_active_page` | `pageIndex` * | Alias of `navigate_to_page`; navigates and scrolls into view. |

### Building content & styling

| Tool | Parameters | Description |
|---|---|---|
| `update_page_html` | `pageIndex` / `pageId`, `html` * | Replaces a whole page's HTML (preserving `data-wb-uid`). `pageId` takes precedence over `pageIndex`; if neither is given, modifies the **current page**. Supports `<style>` and `<script>` markup, but scripts and external CDN styles/images do **not** run/load on the **editing canvas** (`cleanPreview` strips them). Use `open_preview`, `capture_screenshot(mode="live")`, or open the exported file in a browser to see their effect. |
| `insert_page` | `afterPageIndex`, `html`, `title`, `intent`, `note` | Inserts a new page after a given page (`afterPageIndex` is 1-based "after page N"; `0` or negative inserts at the very front; omitted defaults to the end). If `html` is given, uses it as the page content; otherwise generates a blank page skeleton with `title`. |
| `edit_page` | `pageIndex` / `pageId`, `selector`, `actions` *, `switchTo` | Applies targeted element edits inside a page. Omitting `pageIndex`/`pageId` targets the current page. The outer `selector` is a context-root selector within the page (defaults to the whole page root); each action's own `selector` picks the specific elements to change. If any target selector matches nothing, the whole batch rolls back with an error. |
| `manage_styles` | `action` (`upsert`/`remove`/`list`), `styleId`, `css`, `fontsHref`, `fontsId` | Manages global custom CSS. `action` defaults to `upsert` (note: calling `upsert` without `css` overwrites existing `mcp-custom` styles with empty — pass `action: 'remove'` explicitly to remove). External `fontsHref` loads in preview/export, not in the editing canvas. |
| `manage_page` | `action` *, `pageIndex`, `pageId`, `afterPageIndex`, `fromPage`, `toPage`, `order`, `html`, `name` | Page-structure operations: `duplicate` (clone page), `delete` (delete page), `move` (move page), `reorder` (reorder by list), `replaceDocument` (replace the entire document). |
| `batch` | `steps` *, `stopOnError`, `label` | Runs up to 40 edit steps in sequence (`steps` items are `{tool, args}`; nested `batch` is not allowed). `stopOnError` defaults to `true`: on failure, stops immediately and rolls back document HTML, in-memory notes and the undo stack (external side effects like files already written to disk or newly opened windows are not rolled back). `stopOnError: false` skips failed steps and continues. Results merge into **one undo record** (a single `Ctrl+Z` undoes the batch). |

**Supported `action` types in `edit_page`'s `actions` array** (each item is a JSON object):

- `{"action":"setHtml","selector":"...","html":"..."}` — replaces inner HTML of matched elements;
- `{"action":"replaceHtml","selector":"...","html":"..."}` — replaces matched elements themselves (cannot replace the page root);
- `{"action":"insertHtml","selector":"...","html":"...","position":"beforeend|afterbegin|beforebegin|afterend"}` — inserts HTML (default position `beforeend`);
- `{"action":"setText","selector":"...","text":"..."}` — sets text content;
- `{"action":"setAttr","selector":"...","attr":"...","value":"..."}` / `{"action":"removeAttr","selector":"...","attr":"..."}` — sets / removes an attribute;
- `{"action":"setStyle","selector":"...","styles":{"font-size":"36px","color":"#0f3d3e"},"important":true}` — sets inline CSS (`styles` is a key-value map; `important` defaults to `true`);
- `{"action":"addClass","selector":"...","className":"active highlight"}` / `{"action":"removeClass","selector":"...","className":"..."}` — adds / removes CSS classes;
- `{"action":"remove","selector":"..."}` — removes elements (cannot remove the page root);
- `{"action":"appendStyleTag","css":"...","styleId":"optional-id"}` — appends a `<style>` tag to `<head>`;
- `{"action":"appendScript","code":"..."}` or `{"action":"appendScript","src":"https://..."}` — appends a `<script>` (pass `toHead: true` to place it in `<head>`).

### Preview, screenshots & runtime verification (for AI self-checking)

| Tool | Parameters | Description |
|---|---|---|
| `capture_screenshot` | `mode` (`live`/`canvas`/`window`), `pageIndex`, `selector`, `width`, `height`, `waitMs`, `evalJs`, `html` | Captures a screenshot and returns it as an MCP image content block (base64 PNG). Defaults to `mode: "live"` (headless browser runs page scripts and captures; supports `selector` crop, `width`/`height` viewport, `evalJs`, draft `html`; `waitMs` default 700 ms, max 15000 ms). Note: if `pageIndex` is omitted on a multi-page continuous document, it captures a full-length page screenshot; pass `pageIndex` to capture just that slide. `canvas` captures the editing canvas (`pageIndex` and `selector` supported; excludes native tab bar). `window` switches the host window to the bound tab and captures that native window via `PrintWindow` (**includes native tab strip and title bar**). Note: `canvas` and `window` resolve through the bridge target binding, so with multiple tabs open you must `set_target_window` first (unlike `list_windows`). |
| `eval_in_live` | `expression` *, `pageIndex`, `html`, `width`, `height`, `waitMs` | Runs the page in a separate headless browser and evaluates a JS **expression** (Promises supported; wrap multi-statement code as `(function(){...})()` or an IIFE arrow function). Returns the result and `console` error logs. Runs in an isolated sandbox — **DOM changes do NOT write back to your workbench**. `waitMs` default 800 ms, max 15000 ms. Also strips CSP `<meta>` tags for testing, so CSP behavior may differ slightly from opening the exported file directly. |
| `open_preview` | `pageIndex`, `runScripts` | Opens the full-screen preview theater on the author's screen (scripts and external resources allowed). |
| `close_preview` | none | Closes the preview theater on the author's screen and returns to the editor. |

### Saving, annotations & undo

| Tool | Parameters | Description |
|---|---|---|
| `save_workbench` | `saveAsPath` | Saves courseware HTML to disk (includes annotation blocks `<script id="__wbPageNotes">` and `__wbMarkupNotes` and keeps disabled pages, so notes and disabled states restore on re-import). When `saveAsPath` (absolute path) is passed, writes UTF-8 without BOM directly and auto-inlines resolvable local images (relative paths resolved against current file's directory) without dialogs. When omitted, saves directly to `knownSavePath` if already set, and only opens the system Save As dialog on first save with no path. |
| `inline_local_images` | none | Converts local images referenced by the document (absolute paths, or paths relative to the current courseware folder) into inline `data:` base64 URLs. |
| `mark_notes_done` | `pageIndex`, `pageIds` | Marks **text notes** on target pages as done (does not touch pin/markup annotations). |
| `set_page_note` | `note` *, `pageIndex`, `intent` | Appends a text note on a given page (existing notes are kept; `intent` is updated) and sets its intent (`intent` recognizes only `modify`, `redesign`, or `generate`; anything else maps to `modify`). |
| `undo` | none | Performs one undo (equivalent to the user pressing `Ctrl+Z`). |

---

## Client configuration example

Add to your MCP client's configuration file:

```json
{
  "mcpServers": {
    "courseware-workbench": {
      "command": "node",
      "args": ["D:/Tools/CourseWeaver/mcp/courseware_workbench_mcp.js"]
    }
  }
}
```

**Path & Node notes**:
- Point `args` at the script inside the **`mcp/` folder next to `courseweaver.exe`** (or `release/mcp/` in this repo), because it discovers open windows through `ports/` in its own directory. If you run `mcp/courseware_workbench_mcp.js` from a source checkout to connect to an EXE located elsewhere, it has to fall back to port scanning (ports 17863–17878) and may miss tabs assigned higher ports.
- Make sure `"command": "node"` resolves to **Node 22 or newer** (if your client can't find `node` on `PATH` or uses an older bundled Node, set `"command"` to the full path of your `node.exe`, e.g. `C:/Program Files/nodejs/node.exe`).
- Clicking **「一键接入」** in CourseWeaver's 「设置 → 智能体与 MCP」 panel generates the correct config pointing to the script beside your current EXE automatically — you normally don't need to write this JSON by hand.

---

# 简体中文

[English](#mcp-tools-and-protocol) | **简体中文**

CourseWeaver 通过 [Model Context Protocol（MCP）](https://modelcontextprotocol.io/) 向本地 AI 智能体开放操作能力。MCP 服务脚本位于仓库 `mcp/courseware_workbench_mcp.js`，软件构建后会复制一份到 `release/mcp/`，并在每次启动时释放到 **EXE 同级的 `mcp\` 目录**。

## 工作原理

```
AI 客户端 (stdio JSON-RPC)
        │
        ▼
courseware_workbench_mcp.js  (Node.js 进程，零第三方依赖)
        │  HTTP 127.0.0.1:<port>/exec  (携带 expectedWindowId)
        ▼
courseweaver.exe 里每个标签页各自的 HttpListener (端口 17863 起自动分配)
        │
        ▼
该标签页自己的 WebView2 实例 (执行 JS 操作课件)
```

几个关键设计：

- **每个标签页独立通信端口**：哪怕同一个窗口开了 5 个标签，每个标签也有自己的 HTTP 监听器。C# 端会核对 `expectedWindowId`（即标签的 `tabId`），不一致直接拒绝执行。
- **无头 Chromium 自验截图**：`capture_screenshot`（`mode="live"`，默认）和 `eval_in_live` 不占用你的工作台窗口，而是 MCP Server 自己在后台拉起一个 Edge 无头浏览器真实运行页面 JS 后截图或执行 JS，再把图片返回给 AI。
- **零 npm 依赖**：`courseware_workbench_mcp.js` 只用 Node 内置模块（`http`、`fs`、`path`、`os`、`net`、`child_process`）和 Node 内置的全局 `WebSocket`、`fetch`（Node 22 起无需参数默认开启）。因此 `PATH` 里的 `node` 需要是 **Node 22 及以上版本**。

## 目标选择规则（避免改错窗口/标签）

当电脑上同时开着多个标签页或多个工作台窗口时：

1. **未绑定状态**：任何读写课件的操作都会返回 `{ ok: false, needTargetWindow: true }`，并附上当前所有可选目标列表。这样 AI 不会瞎猜改错文件。
2. **绑定方式**：调用 `set_target_window`，传 `windowId`（推荐，即 `tabId`）或 `port`。
3. **唯一目标自动连接**：如果当前只有一个标签页，未绑定时会自动连接它，省去一步。
4. **标签关闭后**：一旦绑定的标签被作者关闭，后续所有针对它的请求都会返回 `targetWindowClosed: true`，**绝不会自动切换或回退到其他标签**。

---

## 工具清单（共 25 个）

说明：参数名后带 `*` 表示必填参数。

### 窗口与标签管理

| 工具 | 参数 | 说明 |
|---|---|---|
| `list_windows` | 无 | 列出所有可编辑目标（每个标签、每个独立窗口各算一项）。返回 `windowId`、`tabId`、`winNum`、`tabIndex`、`tabLabel`、`customTitle`、`fileName`、`pageCount`、`currentPage`、`isDirty`、`port`、`isActiveTab` 等。 |
| `set_target_window` | `windowId`, `port`（二选一） | 绑定后续所有操作的目标标签。 |
| `activate_target_window` | `windowId`（可选，默认当前绑定目标） | 把目标标签切换到前台，并把所在窗口置顶显示到作者屏幕上。 |
| `open_new_workbench_window` | `filePath`, `asTab`, `html` | 新开窗口或标签。默认新开独立窗口；`asTab: true` 在当前窗口新增标签页。传 `filePath` 打开磁盘文件；传 `html` 直接以内存方式载入 HTML 源码（独立窗口模式下也直接在内存中加载进新窗口，不会在磁盘写临时 `.html` 文件）。 |

### 状态、页面读取与导航

| 工具 | 参数 | 说明 |
|---|---|---|
| `get_workbench_status` | 无 | 返回当前文件名、页数、当前页索引、是否未保存、MCP 端口等。 |
| `list_pages` | 无 | 列出所有页的序号、标题、`data-wb-uid`、批注意图、未完成文字批注和定点图钉批注。 |
| `get_page_html` | `pageIndex` 或 `pageId` | 读取指定页的完整 HTML，并让工作台跳到该页。两个都不传时默认取**当前正在查看的页**（注意别误改当前页）。 |
| `get_whole_html` | 无 | 获取整份课件的独立 HTML 字符串。 |
| `navigate_to_page` | `pageIndex` * | 跳转到第几页（1 起始）。 |
| `set_active_page` | `pageIndex` * | `navigate_to_page` 的别名，跳页并滚动到可见位置。 |

### 内容搭建与样式修改

| 工具 | 参数 | 说明 |
|---|---|---|
| `update_page_html` | `pageIndex` / `pageId`, `html` * | 整页替换某一页的 HTML（自动保留 `data-wb-uid`）。`pageId` 优先于 `pageIndex`，两个都不传默认改**当前页**。支持 `<style>`、`<script>` 标签本身，但脚本和外链 CDN 样式/图片在**编辑画布**里不会执行或加载（`cleanPreview` 会剥离），要看效果请用 `open_preview`、`capture_screenshot(mode="live")` 或导出后用浏览器打开。 |
| `insert_page` | `afterPageIndex`, `html`, `title`, `intent`, `note` | 在指定页后面插入新页（`afterPageIndex` 从 1 起表示「第几页后面」，0 或负数表示插到最前，不传默认插到最后）。传 `html` 则用这段 HTML 作为新页内容；不传 `html` 时按原页骨架生成一个带 `title` 标题的空白页。 |
| `edit_page` | `pageIndex` / `pageId`, `selector`, `actions` *, `switchTo` | 对指定页内的元素做局部修改。不传 `pageIndex`/`pageId` 默认操作当前页；外层 `selector` 是页内上下文根容器选择器（不传则在整个页根内找），`actions` 每项里的 `selector` 才是具体要改的元素选择器。任一元素没匹配到会整批回滚报错。 |
| `manage_styles` | `action` (`upsert`/`remove`/`list`), `styleId`, `css`, `fontsHref`, `fontsId` | 管理全局自定义 CSS。`action` 不传默认 `upsert`（注意：若此时不传 `css` 会把已有 `mcp-custom` 样式覆盖为空），删除请显式传 `action: 'remove'`。外部 `fontsHref` 在预览/导出时加载，编辑画布里不加载。 |
| `manage_page` | `action` *, `pageIndex`, `pageId`, `afterPageIndex`, `fromPage`, `toPage`, `order`, `html`, `name` | 页面结构操作：`duplicate`（克隆页）、`delete`（删除页）、`move`（移动页）、`reorder`（按顺序重排）、`replaceDocument`（整份替换文档）。 |
| `batch` | `steps` *, `stopOnError`, `label` | 批量执行最多 40 步编辑动作（`steps` 每项为 `{tool, args}`，不支持嵌套 `batch`）。`stopOnError` 默认 `true`：任一步失败立即停下并回滚文档 HTML、内存批注和撤销栈（已写入磁盘的文件或已打开的新窗口等外部副作用不回滚）；`stopOnError: false` 跳过失败步骤继续执行剩余步骤。执行结果合并成**一条撤销记录**（按一次 `Ctrl+Z` 全部撤销）。 |

**`edit_page` 的 `actions` 支持的动作类型**（每项是一个 JSON 对象）：

- `{"action":"setHtml","selector":"...","html":"..."}`：替换选中元素的内部 HTML；
- `{"action":"replaceHtml","selector":"...","html":"..."}`：用新 HTML 替换选中元素本身（不能替换页面根元素）；
- `{"action":"insertHtml","selector":"...","html":"...","position":"beforeend|afterbegin|beforebegin|afterend"}`：插入 HTML，默认插到内部末尾；
- `{"action":"setText","selector":"...","text":"..."}`：改文字；
- `{"action":"setAttr","selector":"...","attr":"...","value":"..."}` / `{"action":"removeAttr","selector":"...","attr":"..."}`：改属性 / 删属性；
- `{"action":"setStyle","selector":"...","styles":{"font-size":"36px","color":"#0f3d3e"},"important":true}`：设置内联 CSS 样式（`styles` 传键值对，`important` 默认 true）；
- `{"action":"addClass","selector":"...","className":"active highlight"}` / `{"action":"removeClass","selector":"...","className":"..."}`：增删 CSS 类；
- `{"action":"remove","selector":"..."}`：删除元素（不允许删页面根元素）；
- `{"action":"appendStyleTag","css":"...","styleId":"可选id"}`：向 `<head>` 追加 `<style>`；
- `{"action":"appendScript","code":"..."}` 或 `{"action":"appendScript","src":"https://..."}`：追加 `<script>`（可传 `toHead: true` 放到 `<head>`）。

### 预览、截图与运行验证（AI 自检用）

| 工具 | 参数 | 说明 |
|---|---|---|
| `capture_screenshot` | `mode` (`live`/`canvas`/`window`), `pageIndex`, `selector`, `width`, `height`, `waitMs`, `evalJs`, `html` | 截图并以 MCP 图片内容块（PNG base64）返回。不传 `mode` 默认 `live`（无头浏览器运行页面后截图，支持 `selector` 裁剪、`width`/`height` 视口、`evalJs`、`html` 草稿；`waitMs` 默认 700 ms、上限 15000 ms）。注意：不传 `pageIndex` 且页面是多页长文时会截全页长图，指定 `pageIndex` 则只截该页。`canvas` 截编辑画布（支持 `pageIndex` 和 `selector` 裁剪，仅截画布区域、不含原生标签栏）。`window` 会先把宿主窗口切换到当前绑定的标签，再用系统 `PrintWindow` 截取该原生窗口（**包含顶部原生标签栏和窗口标题栏**）。注意：`canvas` 和 `window` 都会先解析目标绑定，多标签时未绑定会被拒绝，需先 `set_target_window`（`list_windows` 除外）。 |
| `eval_in_live` | `expression` *, `pageIndex`, `html`, `width`, `height`, `waitMs` | 在独立无头浏览器里运行页面并执行 JS **表达式**（支持 Promise；多语句请包成 `(function(){...})()` 形式），返回运行结果与 `console` 报错日志。它在独立沙箱里运行，**不会把 DOM 修改写回你的工作台**。`waitMs` 默认 800 ms、上限 15000 ms。另外该模式会去掉页面原有的 CSP meta，验证环境可能与直接双击导出文件时的 CSP 略有差异。 |
| `open_preview` | `pageIndex`, `runScripts` | 在作者界面上打开「运行预览」剧场（全屏预览，允许脚本与外部资源运行）。 |
| `close_preview` | 无 | 关闭作者界面上的预览剧场，回到编辑器。 |

### 保存、批注与撤销

| 工具 | 参数 | 说明 |
|---|---|---|
| `save_workbench` | `saveAsPath` | 保存课件 HTML 到磁盘（输出包含批注数据块 `<script id="__wbPageNotes">` 和 `__wbMarkupNotes`，保留禁用页，重新导入工作台时批注和禁用状态会恢复）。传 `saveAsPath`（完整绝对路径）时直接以 UTF-8 无 BOM 写入并自动内嵌能解析到的本地图片（相对路径按当前文件目录解析），不弹窗；不传时若已有保存路径（`knownSavePath`）会直接覆盖原路径，只有首次保存无路径时才弹系统「另存为」对话框。 |
| `inline_local_images` | 无 | 把课件里引用的本地图片（绝对路径或相对当前课件目录的路径）转成 `data:` base64 内嵌进 HTML。 |
| `mark_notes_done` | `pageIndex`, `pageIds` | 把页面**文字批注**标记为已完成（不处理图钉/圈画批注）。 |
| `set_page_note` | `note` *, `pageIndex`, `intent` | 给指定页**追加**一条文字批注（不覆盖该页已有批注）并更新其意图（`intent` 仅识别 `modify` / `redesign` / `generate`，其他值归为 `modify`）。 |
| `undo` | 无 | 执行一次撤销（等同于作者按 `Ctrl+Z`）。 |

---

## 接入示例

在客户端的 MCP 配置文件中添加：

```json
{
  "mcpServers": {
    "courseware-workbench": {
      "command": "node",
      "args": ["D:/Tools/CourseWeaver/mcp/courseware_workbench_mcp.js"]
    }
  }
}
```

**路径与 Node 要求说明**：

- 请使用 **EXE 旁边 `mcp/` 目录**里释放出来的那份脚本（或本仓库 `release/mcp/` 下的），因为它会自动在自己同目录找 `ports/` 注册表来发现窗口。如果你直接运行源码目录 `mcp/courseware_workbench_mcp.js` 去连别处的 EXE，只能依赖端口扫描（17863–17878），标签多分到更高端口时可能扫不全。
- 确保 `"command": "node"` 指向的 `node` 是 **Node 22 及以上版本**（若客户端因 PATH 找不到 node 或版本过低，把 `command` 写成本机 `node.exe` 的完整路径，例如 `C:/Program Files/nodejs/node.exe`）。
- 在「设置 → 智能体与 MCP」点「一键接入」会自动生成指向当前 EXE 旁边脚本的正确路径，通常不需要手写上面这段 JSON。
