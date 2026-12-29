# Changelog

**English** | [简体中文](#简体中文)

CourseWeaver (open-source repository `courseweaver`) follows semantic versioning (`MAJOR.MINOR.PATCH`). Entries are listed newest first.

## 1.8.6 (2026-12-29)

### Fixes
- **MCP `open_new_workbench_window(html=...)` no longer writes a temp `.html` file to your project folder** — HTML is now passed directly in memory into the new window.
- **MCP headless browser profiles on `%TEMP%` (C: drive) are now cleaned up**: exiting the MCP server deletes its `cw_mcp_headless_*` profile folders, and each startup sweeps stale ones older than 24 hours.
- Removed the stale, unimplemented `includeScripts` mention from the `save_workbench` MCP tool description.
- **Fixed an MCP server hang on stdin close**: an `.unref()` on the 8-second fallback exit timer combined with a ref'd polling interval could keep the Node process alive indefinitely after the client disconnected. Removed `.unref()` so the server reliably exits and runs cleanup.

### Improvements
- **All software-generated file and folder names are now pure ASCII**: default document names (`untitled.html`, `sample.html`), save/export defaults (`_courseware.html`, `_edited.html`, `<name>_clean.html`), AI loop exports (`<name>_ai_task_r<N>.html`, `_ai_r<N>.html`, `ai_response.html`, `ai_pasted.html`), AI-built pages (`ai_courseware.html`), MCP config exports (`courseware-mcp-config.json`), and markup screenshot packs (`<name>_shots\page_01.png` + `README.txt`), as well as exported notes Markdown (`<name>_notes.md`). Even the example path shown to AI inside MCP prompts (`saveAsPath="D:/Courseware/output.html"`) is ASCII. UI labels and dialog text remain in Chinese.
- **Self-export filters updated**: both the in-page AI revision watcher and the C# folder watcher now ignore the new `_ai_task_r` naming pattern (while still ignoring legacy `_AI任务_` files), so newly exported task files never get mistaken for AI revisions.
- **All documentation is now bilingual (English first, complete Chinese second)**: `README.md`, `CONTRIBUTING.md`, `ARCHITECTURE.md`, `CHANGELOG.md`, `THIRD-PARTY-NOTICES.md`, and `docs/MCP-TOOLS.md`, with English-first instructions and non-ASCII-free example paths (`D:/Tools/CourseWeaver/...`). Added a Chinese↔English UI label cheat sheet to README for international users.
- Fixed two small documentation typos (`cw_runtime\bin\` path and a stray code fence in `docs/MCP-TOOLS.md`), updated `ARCHITECTURE.md` descriptions to match the exact code paths, and corrected README button positions and labels via reader testing.

## 1.8.5 (2026-12-29)

### Improvements
- **Safety gap between tab `+` and `×`**: the close button `×` is inset 14px further inside its tab and the new-tab button `+` is shifted 18px outward, with a light divider line between them. There is now **32px of pure empty space** between the visual edges of `×` and `+` (~56px center-to-center). Clicking in between does neither action, eliminating accidental tab closes.
- **Pure-ASCII artifact filenames**: the compiled executable is `courseweaver.exe` (replacing the legacy non-ASCII EXE filename), and release archives contain `courseweaver.exe` + `README.txt` only, avoiding non-ASCII path/encoding issues in command lines, scripts, and cross-platform tools. The app UI and window title still display 「课件工作台」.

## 1.8.4 (2026-12-29)

### Fixes (found during pre-open-source consistency review)
- Fixed MCP `capture_screenshot(mode="window")` failing with "unknown screenshot mode" — it now captures the full native window via `PrintWindow`, including the native tab strip.
- Fixed `batch` rollback losing in-memory unsaved text notes and pin/markup annotations on failure. Also made `stopOnError: false` actually skip failed steps and continue, merging everything into a single undo record.
- Fixed `open_new_workbench_window` ignoring the `html` argument in default standalone-window mode.
- Fixed `insert_page` inserting at page 2 instead of page 1 when `afterPageIndex: 0` was passed.
- Fixed `inline_local_images` failing on relative image paths when the current file's directory wasn't supplied to the resolver.
- Added the missing `Ctrl+N` shortcut binding so it actually opens a standalone window. Temporary browser profile directories are now cleaned up on process exit.
- Fixed `Ctrl + mouse wheel` on blank canvas areas not zooming the canvas (`wb_format_tool.js` intercepted the wheel event before checking whether text zoom applied; now it only intercepts when actually zooming text).
- Cross-process tab moves now preserve `tabId` and transfer HTML + annotations via the internal closure bridge (`__cwTransferExport` / `__cwTransferImport`, fixing an empty-HTML export bug caused by `toHTML` living inside the IIFE closure). AI identity binding (`tabId`) stays continuous after moving.

### Engineering & build cleanup (open-source readiness)
- Reorganized into `src/` (frontend modules + base HTML), `shell/` (C# shell and build scripts), `mcp/` (single source of truth for the MCP server), `tests/` (tests and synthetic fixtures), and `tools/` (SDK download helper).
- Committed `src/base.html` with the third-party Cloudflare analytics snippet removed (the build also strips it defensively). Builds no longer depend on a local `Downloads` path.
- WebView2 SDK is now downloaded from Microsoft's official NuGet feed on first build by `tools/setup_sdk.py` rather than committing Microsoft binaries to git. Added `THIRD-PARTY-NOTICES.md`.
- Built-in smoke test now uses a pure Python stdlib WebSocket implementation (`shell/mini_ws.py`), so building from a fresh `git clone` requires zero `pip install`.

## 1.8.3 (2026-12-29)

### Added
- **Tab renaming**: double-click a tab to edit in place (`Enter` confirms, `Esc` cancels, clicking elsewhere saves), also available from the tab right-click menu and the top 「标签页」 menu. Custom names affect only the displayed label, not the file on disk, and are reported to MCP `list_windows`.

### Improvements
- Tab switching now changes Z-order directly with delayed background suspension instead of toggling visibility — no white flash on 58-page decks, median switch latency dropped from ~80–116 ms to ~12 ms.
- New standalone windows (top menu) and torn-out tabs are now created **in the same process**: moving tabs between any two windows is pure in-memory reparenting — no page reload, `Ctrl+Z` history fully preserved.
- Drag a tab onto the desktop to tear it out into its own window, drag it onto another CourseWeaver tab strip to merge, or use right-click 「移动到其他窗口」 to send it to a chosen window.
- Tab strip `+` button restyled as a clean transparent icon without a boxy background block.

### Fixes
- Fixed the inline rename box closing immediately after double-click because a deferred focus switch stole focus back to the web page.
- Fixed a newly created tab's name getting overwritten with 「新标签页」 by a not-yet-loaded blank page title.
- Fixed AI window-activation commands bringing the original window to front instead of the window a tab had moved to.

## 1.8.0 (2026-12-29)

- Introduced browser-style multi-tab architecture: each tab has its own `WebView2` instance, naturally isolating notes, markup, scroll position, zoom, and undo stacks.
- Fixed multiple independent windows all showing 「窗口 1」: window numbers are now assigned by a cross-process allocator using exclusive file locks — globally unique, recycled on close.

## 1.7.2 (2026-12-28)

- Unified layout rules for all dialogs, dropdown menus, and context menus:
  - Fixed dialog headers and footer buttons scrolling out of view with long content (header/footer are now fixed; only the content area scrolls).
  - Fixed dropdown menu text not wrapping and overflowing its card with icons.
  - Fixed right-side buttons in the AI diff-review toolbar being cut off in narrow windows.

## 1.7.1 (2026-12-28)

- Fixed the bottom button in 「设置 → 智能体与 MCP」 being half-covered by the footer 「完成」 button area.
- Added auto-detection and one-click setup for **WorkBuddy**: writes `~/.workbuddy/mcp.json` and generates the matching trust approval hash (`~/.workbuddy/mcp-approvals.json`) so WorkBuddy actually launches it.
- Added Claude Code, CodeBuddy, and Gemini / Antigravity client detection and one-click setup; MCP config now resolves `node` to an absolute path on the local machine.

## 1.7.0 (2026-12-27)

- Multi-window independent operation + strict MCP routing: when multiple windows are open, unbound AI calls are rejected. If the bound window closes, subsequent calls return `targetWindowClosed` and **never** silently fall back to another window. Added `list_windows`, `set_target_window`, `activate_target_window` and related tools.

## 1.6.x (2026-12-27)

- **MCP Pro v2**: completed the 25 MCP tools (fine-grained DOM editing, atomic batch rollback, headless live screenshots, script-enabled preview theater, auto-inlining local images, etc.).
- **Unified Settings center**: persistent top-bar 「设置」 entry consolidating MCP setup, motion & preview options, and storage location.
- **Protecting C: drive space**: data storage folder is chosen by the user on first launch; when unset, no autosaves, caches, or recent-file records are written to `C:`.
- Fixed repeated blank-page creation; unified export button label to 「导出给AI」; removed the 「本地运行」 badge.

## 1.5.x (2026-12-26 – 2026-12-27)

- Unified app-styled exit save confirmation dialog replacing the default grey system message box.
- Motion system, responsive interaction improvements, canvas pagination jitter fixes, and faithful `.scene` layout rendering for native `#stage` courseware (matching thumbnail/main-canvas proportions and preserving cover `--plate` backgrounds).

---

# 简体中文

[English](#changelog) | **简体中文**

项目开源发布名为 **CourseWeaver · 课件工作台**（仓库 `courseweaver`）。

本项目采用语义化版本号（`主版本.次版本.修订号`）。以下记录按时间倒序列出主要变更。

## 1.8.6（2026-12-29）

### 修复
- **MCP `open_new_workbench_window(html=...)` 不再往你的项目文件夹写临时 `.html` 文件**——改为在内存中直接把 HTML 传给新窗口。
- **MCP 无头浏览器在 `%TEMP%`（C 盘）的配置目录现在会自动清理**：退出 MCP 服务时删除对应的 `cw_mcp_headless_*` 目录，每次启动时还会顺带清扫超过 24 小时的历史残留目录。
- 清理 `save_workbench` 工具说明里未实现的 `includeScripts` 参数描述，避免误导 AI。
- **修复 MCP 客户端断开后进程卡死不退出**：stdin 关闭后的 8 秒兜底退出定时器写了 `.unref()`，而旁边的轮询定时器又是 ref 状态，导致只要 `pendingCalls` 非零进程就永远挂起。去掉 `.unref()` 保证必退并执行清理。

### 改进
- **软件自动生成的文件与目录名全部改为纯英文（ASCII）**：默认文档名（`untitled.html`、`sample.html`）、保存/导出默认名（`_courseware.html`、`_edited.html`、`base_clean.html`）、AI 修改循环导出（`base_ai_task_r<N>.html`、`_ai_r<N>.html`、`ai_response.html`、`ai_pasted.html`）、AI 搭建页默认名（`ai_courseware.html`）、MCP 配置导出（`courseware-mcp-config.json`）以及圈选截图包（`<原名>_shots\page_01.png` + `README.txt`）和批注单导出（`base_notes.md`）。连给 AI 的 MCP 提示词里示例的保存路径也改成了纯英文（`saveAsPath="D:/Courseware/output.html"`），引导 AI 默认输出英文路径。软件界面文字和对话框提示仍保持中文。
- **同步更新自导出文件过滤逻辑**：网页端 AI 修改稿监听和 C# 目录监听都会忽略新的 `_ai_task_r` 命名（同时继续兼容忽略旧 `_AI任务_` 文件），确保刚导出的任务包绝不会被误判成 AI 返回稿。
- **全部文档改为中英双语（英文在前，完整中文在后）**：涵盖 `README.md`、`CONTRIBUTING.md`、`ARCHITECTURE.md`、`CHANGELOG.md`、`THIRD-PARTY-NOTICES.md` 和 `docs/MCP-TOOLS.md`。英文部分面向海外开发者编写，所有示例路径均为纯英文（如 `D:/Tools/CourseWeaver/...`），README 新增中英按钮对照速查表。
- 顺手修复两处文档笔误（`cw_runtime\bin\` 路径少写一个反斜杠、`docs/MCP-TOOLS.md` 末尾多一个代码围栏），并把 `ARCHITECTURE.md` 中关于跨进程移动标签的描述更新为当前真实的闭包桥实现。

## 1.8.5（2026-12-29）

### 改进
- **标签栏「+」与「×」拉开安全间距**：关闭按钮 `×` 往标签内部多缩进 14px，新建标签按钮 `+` 往外移 18px 并加了一条浅分隔线。两者视觉边缘之间留出 **32px 纯空白隔离带**（中心距扩大到约 56px），点中间区域既不关闭也不新建标签，彻底解决误点 `×` 关标签的问题。
- **所有构建与发布产物路径改为纯英文文件名**：编译产物 EXE 统一命名为 `courseweaver.exe`（替代此前内测使用的中文 EXE 名），发布压缩包改为 `courseweaver.exe` + `README.txt`（替代中文文件名说明），避免命令行、脚本和跨平台工具出现中文路径编码问题。软件界面与窗口标题仍显示中文「课件工作台」。

## 1.8.4（2026-12-29）

### 修复（开源整理前的代码一致性核查中发现）
- 修复 MCP `capture_screenshot(mode="window")` 调用报错「未知截图 mode」的问题：现在通过系统窗口截图（`PrintWindow`）返回完整原生窗口图像（包含顶部原生标签栏）。
- 修复 `batch` 批量操作失败回滚时会丢失内存中未保存文字批注和图钉批注的问题；同时让 `stopOnError: false` 参数真正生效（跳过失败步骤继续执行后续步骤，结果合并为一次撤销）。
- 修复 `open_new_workbench_window` 默认打开独立窗口时传入 `html` 参数被忽略的问题。
- 修复 `insert_page` 传 `afterPageIndex: 0` 时插到第 2 页而不是最前面的问题。
- 修复 `inline_local_images` 未传入当前文件目录导致相对路径图片解析失败的问题。
- 补上 `Ctrl+N` 快捷键绑定，使其确实打开独立窗口；进程退出时清理临时浏览器配置目录。
- 修复「点在页面空白处按 Ctrl+滚轮」不缩放画布的问题（`wb_format_tool.js` 在判断是否缩放文字前就拦截了滚轮事件，改为只在缩放文字时拦截）。
- 跨进程移动标签时保留原 `tabId`，并用标签内部闭包桥（`__cwTransferExport` / `__cwTransferImport`）传递 HTML 与批注（修复此前用 `ExecuteScriptAsync('toHTML(model)')` 因 IIFE 闭包隔离导致导出为空、移入失败的问题），移动后 AI 对已绑定标签的身份识别保持连续。

### 工程与构建整理（开源准备）
- 目录整理为 `src/`（前端模块与基底 HTML）、`shell/`（C# 外壳与构建脚本）、`mcp/`（MCP 服务唯一源文件）、`tests/`（测试与合成样本）、`tools/`（SDK 下载工具）。
- `src/base.html` 纳入仓库并去掉原始文件里被第三方平台注入的 Cloudflare 统计脚本（构建脚本亦会自动剔除），构建不再依赖本机 Downloads 路径。
- WebView2 SDK 改为首次构建由 `tools/setup_sdk.py` 从微软官方 NuGet 自动下载，不再将微软二进制包提交进 Git；补充 `THIRD-PARTY-NOTICES.md` 完整版权声明。
- 构建自带的冒烟测试改为纯 Python 标准库实现 WebSocket 通信（`shell/mini_ws.py`），从零 clone 构建不需要 `pip install`。

## 1.8.3（2026-12-29）

### 新增
- 标签页重命名：双击标签就地编辑（`Enter` 确认、`Esc` 取消、点击别处保存），也支持标签右键菜单和顶部「标签页」下拉菜单。自定义名只影响标签显示，不修改磁盘文件名，并会同步给 MCP `list_windows`。

### 改进
- 标签切换改为直接切换窗口层级（Z-order）配合后台延迟休眠：切换 58 页的大课件时不再白闪，实测中位响应时间从约 80–116 ms 降到约 12 ms。
- 「新建独立窗口」（顶部菜单）和「拆出标签为独立窗口」改为在同一进程内创建窗口，标签在任意两个窗口之间移入/移回都是纯内存搬移——网页不重新加载、`Ctrl+Z` 撤销历史完整保留。
- 支持把标签拖到桌面撕出成独立窗口、拖到另一个工作台的标签栏合并、右键「移动到其他窗口」一键移入指定窗口。
- 标签栏 `+` 按钮改为透明图标样式，去掉多余的背景色块。

### 修复
- 修复双击标签弹出重命名输入框后，被延迟执行的焦点切换抢回网页导致输入框立即关闭的问题。
- 修复刚新建标签时，尚未加载完的空白页面标题把标签名覆盖成「新标签页」的问题。
- 修复标签移动到别的窗口后，AI 调用激活窗口指令置顶了原窗口而非新窗口的问题。

## 1.8.0（2026-12-29）

- 引入浏览器式多标签架构：每个标签使用独立的 WebView2 实例，批注、图钉、滚动位置、缩放和撤销栈天然互相隔离。
- 修复多个独立窗口全都显示「窗口 1」的问题：改为基于独占文件锁的跨进程编号分配器，窗口编号全局唯一，关闭窗口后编号可回收利用。

## 1.7.2（2026-12-28）

- 统一所有对话框、下拉菜单、右键菜单的布局规则：
  - 修复普通对话框内容过长时标题栏和底部按钮跟着内容一起滚出视野的问题（改为标题/底栏固定、仅内容区滚动）。
  - 修复「新窗口」「另存为」下拉菜单文字不换行导致图标和文字溢出卡片边界的问题。
  - 修复「AI 对比审阅」顶栏在窄窗口下右侧按钮被裁掉的问题。

## 1.7.1（2026-12-28）

- 修复「设置 → 智能体与 MCP」底部「打开文件所在文件夹」按钮被底部「完成」按钮区域遮挡一半的问题。
- 支持自动检测并一键接入 **WorkBuddy**：写入 `~/.workbuddy/mcp.json` 并按其算法同步生成信任授权哈希（写入 `~/.workbuddy/mcp-approvals.json`），避免「已写入但不启动」。
- 新增 Claude Code、CodeBuddy、Gemini / Antigravity 客户端检测与一键接入；MCP 配置中的 Node 命令改为解析本机绝对路径。

## 1.7.0（2026-12-27）

- 多窗口独立运行 + MCP 严格路由：多个窗口同时打开时，AI 未绑定目标会被拒绝执行；绑定的窗口关闭后报错停下（`targetWindowClosed`），绝不回退改投其他窗口；新增 `list_windows`、`set_target_window`、`activate_target_window` 等工具。

## 1.6.x（2026-12-27）

- **MCP Pro v2**：完善 25 个 MCP 工具（精细 DOM 编辑、批量原子回滚、无头实时截图、动态预览保留脚本、自动内嵌本地图片等）。
- **统一设置中心**：顶部新增常驻「设置」入口，集中管理 MCP 接入、动效与预览、存储目录。
- **保护 C 盘空间**：数据存储目录改由用户首次运行时指定；未设置时不写自动备份、缓存和最近记录到 C 盘。
- 连续新建多张空白页修复；导出按钮统一更名为「导出给AI」；移除「本地运行」角标。

## 1.5.x（2026-12-26 ~ 2026-12-27）

- 统一应用内风格的退出保存确认弹窗，替代系统原生灰色对话框。
- 动效系统与响应式交互改进、画布翻页抖动优化、原生 `#stage` 类课件的 `.scene` 排版忠实渲染（缩略图与主画布比例一致、封面 `--plate` 背景保留）。
