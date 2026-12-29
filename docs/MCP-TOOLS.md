# MCP 工具与调用协议

课件工作台通过 [Model Context Protocol（MCP）](https://modelcontextprotocol.io/) 向本地 AI 智能体开放操作能力。MCP 服务脚本位于仓库 `mcp/courseware_workbench_mcp.js`，软件构建后也会复制一份到 `release/mcp/` 并在每次启动时释放到 EXE 同级的 `mcp\` 目录。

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
- **零 npm 依赖**：`courseware_workbench_mcp.js` 只用 Node 内置模块（`http`、`fs`、`path`、`os`、`net`、`child_process` 和 Node 22 起默认开启的全局 `WebSocket`、`fetch`）。因此 `PATH` 里的 `node` 需要是 **Node 22 及以上版本**。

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
| `open_new_workbench_window` | `filePath`, `asTab`, `html` | 新开窗口或标签。默认新开独立窗口；`asTab: true` 在当前窗口新增标签页。传 `filePath` 打开磁盘文件；传 `html` 载入 HTML 源码（默认独立窗口模式下会先把 HTML 写成一个临时 `.html` 文件再打开）。 |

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
| `update_page_html` | `pageIndex` / `pageId`, `html` * | 整页替换某一页的 HTML（自动保留 `data-wb-uid`）。`pageId` 优先于 `pageIndex`，两个都不传默认改**当前页**。支持 `<style>`、`<script>`，但脚本和外链 CDN 样式/图片在**编辑画布**里不会执行或加载（`cleanPreview` 会剥离），要看效果请用 `open_preview`、`capture_screenshot(mode='live')` 或导出后用浏览器打开。 |
| `insert_page` | `afterPageIndex`, `html`, `title`, `intent`, `note` | 在指定页后面插入新页（`afterPageIndex` 从 1 起表示「第几页后面」，0 或负数表示插到最前，不传默认插到最后）。传 `html` 则用这段 HTML 作为新页内容；不传 `html` 时按原页骨架生成一个带 `title` 标题的空白页。 |
| `edit_page` | `pageIndex` / `pageId`, `selector`, `actions` *, `switchTo` | 对指定页内的元素做局部修改。不传 `pageIndex`/`pageId` 默认操作当前页；外层 `selector` 是页内上下文根容器选择器（不传则在整个页根内找），`actions` 每项里的 `selector` 才是具体要改的元素选择器。任一元素没匹配到会整批回滚报错。 |
| `manage_styles` | `action` (`upsert`/`remove`/`list`), `styleId`, `css`, `fontsHref`, `fontsId` | 管理全局自定义 CSS。`action` 不传默认 `upsert`（注意：若此时不传 `css` 会把已有 `mcp-custom` 样式覆盖为空），删除请显式传 `action:'remove'`。外部 `fontsHref` 在预览/导出时加载，编辑画布里不加载。 |
| `manage_page` | `action` *, `pageIndex`, `pageId`, `afterPageIndex`, `fromPage`, `toPage`, `order`, `html`, `name` | 页面结构操作：`duplicate`（克隆页）、`delete`（删除页）、`move`（移动页）、`reorder`（按顺序重排）、`replaceDocument`（整份替换文档）。 |
| `batch` | `steps` *, `stopOnError`, `label` | 批量执行最多 40 步编辑动作（`steps` 每项为 `{tool, args}`，不支持嵌套 `batch`）。`stopOnError` 默认 `true`：任一步失败立即停下并回滚文档 HTML、内存批注和撤销栈（已写入磁盘的文件或已打开的新窗口等外部副作用不回滚）；`stopOnError:false` 跳过失败步骤继续执行剩余步骤。执行结果合并成**一条撤销记录**（按一次 `Ctrl+Z` 全部撤销）。 |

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
- `{"action":"appendScript","code":"..."}` 或 `{"action":"appendScript","src":"https://..."}`：追加 `<script>`（可传 `toHead:true` 放到 `<head>`）。

### 预览、截图与运行验证（AI 自检用）

| 工具 | 参数 | 说明 |
|---|---|---|
| `capture_screenshot` | `mode` (`live`/`canvas`/`window`), `pageIndex`, `selector`, `width`, `height`, `waitMs`, `evalJs`, `html` | 截图并以 MCP 图片内容块（PNG base64）返回。不传 `mode` 默认 `live`（无头浏览器运行页面后截图，支持 `selector` 裁剪、`width`/`height` 视口、`evalJs`、`html` 草稿；`waitMs` 默认 700 ms、上限 15000 ms）。注意：不传 `pageIndex` 且页面是多页长文时会截全页长图，指定 `pageIndex` 则只截该页。`canvas` 截编辑画布（支持 `pageIndex` 和 `selector` 裁剪，仅截画布区域、不含原生标签栏）。`window` 用系统 `PrintWindow` 截取当前标签所在的原生窗口（**包含顶部原生标签栏和窗口标题栏**）。 |
| `eval_in_live` | `expression` *, `pageIndex`, `html`, `width`, `height`, `waitMs` | 在独立无头浏览器里运行页面并执行 JS **表达式**（支持 Promise；多语句请包成 `(function(){...})()` 或 `()=>{}` 形式），返回运行结果与 `console` 报错日志。它在独立沙箱里运行，**不会把 DOM 修改写回你的工作台**。`waitMs` 默认 800 ms、上限 15000 ms。另外该模式会去掉页面原有的 CSP meta，验证环境可能与直接双击导出文件时的 CSP 略有差异。 |
| `open_preview` | `pageIndex`, `runScripts` | 在作者界面上打开「运行预览」剧场（全屏预览，允许脚本与外部资源运行）。 |
| `close_preview` | 无 | 关闭作者界面上的预览剧场，回到编辑器。 |

### 保存、批注与撤销

| 工具 | 参数 | 说明 |
|---|---|---|
| `save_workbench` | `saveAsPath` | 保存课件 HTML 到磁盘（输出包含批注数据块 `<script id="__wbPageNotes">` 和 `__wbMarkupNotes`，保留禁用页，重新导入工作台时批注和禁用状态会恢复）。传 `saveAsPath`（完整绝对路径）时直接以 UTF-8 无 BOM 写入并自动内嵌能解析到的本地图片（相对路径按当前文件目录解析），不弹窗；不传时若已有保存路径（`knownSavePath`）会直接覆盖原路径，只有首次保存无路径时才弹系统「另存为」对话框。 |
| `inline_local_images` | 无 | 把课件里引用的本地图片（绝对路径或相对当前课件目录的路径）转成 `data:` base64 内嵌进 HTML。 |
| `mark_notes_done` | `pageIndex`, `pageIds` | 把页面**文字批注**标记为已完成（不处理图钉/圈画批注）。 |
| `set_page_note` | `note` *, `pageIndex`, `intent` | 给指定页写入文字批注并设置意图（`intent` 仅识别 `modify` / `redesign` / `generate`，其他值归为 `modify`）。 |
| `undo` | 无 | 执行一次撤销（等同于作者按 `Ctrl+Z`）。 |

---

## 接入示例

在客户端的 MCP 配置文件中添加：

```json
{
  "mcpServers": {
    "courseware-workbench": {
      "command": "node",
      "args": ["D:/Tools/课件工作台/mcp/courseware_workbench_mcp.js"]
    }
  }
}
```

**路径与 Node 要求说明**：

- 请使用 **EXE 旁边 `mcp/` 目录**里释放出来的那份脚本（或本仓库 `release/mcp/` 下的），因为它会自动在同目录找 `ports/` 注册表来发现窗口。如果你直接运行源码目录 `mcp/courseware_workbench_mcp.js` 去连别处的 EXE，只能依赖端口扫描（17863–17878），标签多分到更高端口时可能扫不全。
- 确保 `"command": "node"` 指向的 `node` 是 **Node 22 及以上版本**（若客户端因 PATH 找不到 node 或版本过低，把 `command` 写成本机 `node.exe` 的完整路径）。
```

在「设置 → 智能体与 MCP」点「一键接入」会自动生成指向当前 EXE 旁边脚本的正确路径，通常不需要手写上面这段。
