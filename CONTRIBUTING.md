# Contributing to CourseWeaver

**English** | [简体中文](#简体中文)

Thanks for considering a contribution! This guide covers the toolchain, how to debug the UI, where features live, testing, and the language constraints that are easy to trip over.

## Environment requirements

- **Windows 10 / 11 (64-bit)**.
- **Python 3.8+**: build scripts use the standard library only. Never run `pip install` to build the EXE. (If `python` launches the Microsoft Store, use `py -3` or disable the App Execution Alias.)
- **Node.js 22+**: used by the build for `node --check`, and required at runtime for the MCP server (uses built-in global `WebSocket` and `fetch`).
- **.NET Framework 4.x**: uses Windows' built-in `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`. Visual Studio is not required.
- **WebView2 Runtime**: needed to run the app and its smoke test.
- **Running the Python tests in `tests/`**: these use `websocket-client` (plus Pillow for screenshot pixel checks in 3 suites — both are listed in `requirements-dev.txt`). The build itself needs neither:

  ```bash
  pip install -r requirements-dev.txt
  ```

## Building

Run from the repository root:

```bash
# Full build: assemble assets -> JS syntax gates -> C# compile -> launch EXE for smoke test
python shell/build.py

# Compile only (faster iteration; useful under RDP / locked sessions where rendering is blocked)
python shell/build.py --no-smoke
```

The output is `release/courseweaver.exe` (pure ASCII file name). The `build/` folder holds intermediate files (`app.html`, `app.ico`, `version.res`). Both `build/` and `release/` are gitignored.

- **Never edit `build/app.html` directly** — it is regenerated on every build. Edit `src/` sources and rebuild.
- `shell/` holds the C# shell and build scripts. `tools/` holds auxiliary developer tools such as `tools/setup_sdk.py`, which downloads the WebView2 SDK from Microsoft's NuGet feed into `tools/sdk/` (cached `.nupkg` in `tools/.nuget_cache/`). Neither `tools/sdk/` nor `tools/.nuget_cache/` is committed to git.

## Debugging the frontend (Chrome DevTools over CDP)

The frontend is plain HTML/JS running inside WebView2, so you can debug it with regular Chrome DevTools:

PowerShell (from repo root):

```powershell
$env:CW_ALLOW_MULTI_INSTANCE="1"
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS="--remote-debugging-port=9222"
.\release\courseweaver.exe
```

Git Bash (from repo root):

```bash
CW_ALLOW_MULTI_INSTANCE=1 WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS="--remote-debugging-port=9222" ./release/courseweaver.exe
```

Why `CW_ALLOW_MULTI_INSTANCE=1`: by default CourseWeaver forwards newly launched instances into an existing window as a new tab. Setting this variable forces your debug process to start standalone so it never merges into a window you're actively using.

To connect:
1. Open `http://127.0.0.1:9222` in Chrome or Edge and click the `app.html` entry to get full DevTools (Elements, Console, Sources, Network).
2. With multiple tabs open, `http://127.0.0.1:9222/json` lists one target per tab.

Note: CDP `Page.captureScreenshot` only captures WebView2 content. The top tab strip is a native WinForms control — to capture it, use Win32 `PrintWindow` or a normal screenshot.

## Where to edit what

**Changes to `src/` are NOT read from disk at runtime.** They are embedded into the EXE at build time. After editing `src/`, rerun `python shell/build.py`.

| What you want to change | Where to edit |
|---|---|
| Native window, tabs/windows & reparenting, file dialogs, per-tab HTTP MCP bridge | `shell/Program.cs` |
| Base editor HTML skeleton (3-column layout, native button labels such as 「打开」「预览」, base `detect` / `setupPages`) | `src/base.html` (**read Warning 1 below first**) |
| Top green 「导出给AI」 button (`#exportForAiBtn`) & AI revision loop | `src/app/wb_loop.js` (logic/button creation), `src/app/wb_markup.js` (label/icon styling) |
| 「设置分页」 dialog and pagination logic | `pagination()` patch in `shell/prepare_assets.py` |
| Settings center (MCP one-click client setup, motion, storage folder) | `src/app/wb_settings.js` |
| Top 「标签页」 dropdown menu and extra tab shortcuts | `src/app/wb_multiwindow.js` |
| Save, desktop bridge, exit confirmation dialog, export copy dialog | `src/app/wb_core.js` |
| Text notes panel & embedding notes into exported HTML | `src/app/wb_annotations.js` |
| Pins, rectangles, ellipses, lasso & markup toolbar | `src/app/wb_markup.js`, `src/app/wb_tool_arbiter.js`, `src/app/wb_ps_tools.js` |
| MCP server tool list, JSON schemas (25 tools) and stdio/HTTP routing | `mcp/courseware_workbench_mcp.js` (`const TOOLS = [...]` near top, `handleToolCall`) |
| In-page execution of MCP tools | `src/app/wb_mcp_pro.js` (`window.__mcpProExec` and main tools) and `src/app/wb_mcp_client.js` (`execTool` basic tools) |

### Important rules

1. **Search `shell/prepare_assets.py` before editing `src/base.html`.** `prepare_assets.py` patches `base.html` by replacing specific string anchors/ranges (e.g. `saveProject`, `pagination`, `help`, default filenames). If your edit falls inside a replaced span, the build will either fail with `Patch anchor mismatch` or overwrite your edit. Edit the replacement template in `prepare_assets.py` in that case.
2. **Adding a new `src/app/wb_*.js` file is NOT automatic.** Both `shell/prepare_assets.py` (module read list + concatenation order) and `shell/build.py` (`JS_MODULES` list used for `node --check`) hardcode the 21 module filenames. Add yours to both.
3. **Adding or changing an MCP tool usually touches 4 places**:
   - `mcp/courseware_workbench_mcp.js`: add name + JSON schema to `TOOLS`, and handle it in `handleToolCall` if it needs special routing (generic tools are forwarded to the tab automatically).
   - `src/app/wb_mcp_pro.js` (or `wb_mcp_client.js`): implement the page-side handler in `window.__mcpProExec` / `execTool` and record undo snapshots (`kind: 'custom'` via `snapshotDoc()` or the batch merge mechanism).
   - `docs/MCP-TOOLS.md`: update **both** the English and Chinese sections.
   - `README.md` (and tests if behavior changes): keep both language sections in sync.
4. **Keep all docs bilingual.** Every `.md` file in this repository has an English version first and a complete Chinese version in the same file. Any user-facing documentation change must update both halves in the same commit.
5. **All generated file and folder names must be ASCII.** Default names for new documents, exports, config JSON, screenshot folders, and MCP temporary files must not contain non-ASCII characters. UI labels and message text can remain Chinese. Watch out for self-export filters (`_ai_task_r` prefix/suffix in `wb_loop.js` and `Program.cs`) when renaming AI task exports.

## Language and runtime constraints

1. **C# 5 syntax ONLY** (`build.py` invokes .NET Framework 4.0 `csc.exe` with a fixed reference set):
   - **Not supported**: `?.` (null-conditional), `$"..."` string interpolation, `out var x`, `using var`, tuple deconstruction, switch expressions — stick to classic C# 5 syntax (`??` null coalescing and lambdas are fine).
   - Async return types: use `System.Threading.Tasks.Task` (or `using System.Threading.Tasks;`).
   - Referenced assemblies are only `System.dll`, `System.Core.dll`, `System.Drawing.dll`, `System.Windows.Forms.dll`, `System.Web.Extensions.dll` plus the WebView2 DLLs. **`System.Net.Http.dll` is NOT referenced** — use `System.Net.HttpWebRequest`, not `HttpClient`. **`SemaphoreSlim` is unavailable** (`System.Threading.dll` not referenced) — use `lock` / `Monitor`. **`Marshal.PtrToStringUTF8` does not exist in .NET 4.0**.
2. **Embedded `</script` in JS strings**: never put a literal `</script>` inside frontend JS strings that go into `app.html` — `prepare_assets.py`'s `esc_js()` escapes it to `<\/script`.
3. **User data location rule**: new user data files (autosaves, recent files, caches) must go through `CwDataDir` in `shell/Program.cs` and respect the user's data folder choice in 「设置 → 存储与备份」. When the user has not chosen a folder, do **not** write autosaves or recent files to `C:` or `%LOCALAPPDATA%`. Only runtime-required `cw_runtime\`, `mcp\`, and `cw_data_dir.txt` live beside the EXE.
4. **Every document mutation must be undoable**: for programmatic or MCP edits, push a snapshot (`snapshotDoc()` + `kind: 'custom'`) or use the batch merge mechanism in `wb_mcp_pro.js`. Never bypass the undo stack.
5. **`version.txt` encoding**: `shell/version.txt` is compiled by `rc.exe` and **must be saved with a UTF-8 BOM**. `build.py` passes `/i` include paths so `app.ico` and `app.manifest` resolve, and fails the build on `rc.exe` errors.

## Running tests

Recommended way — use the sequential runner, which handles `cw_data_dir.txt` backup/restore and port spacing:

```bash
pip install -r requirements-dev.txt
python shell/build.py
python tests/run_all.py          # core suites (8 suites)
python tests/run_all.py --all    # all suites (16 suites: multi-window, drag, smoothness, MCP)
```

Individual suites can also be run directly:

```bash
python -I tests/test_core_regression.py              # core editing, pagination, disabled pages, clean export
python -I tests/test_boundaries.py                   # 30 boundary HTML recognition & rendering cases
python -I tests/test_motion_ux.py                    # animations, reduced motion, narrow viewport overflow
python -I tests/test_all_dialogs_layout.py           # dialogs/menus layout, resolution & 175% DPI checks
python -I tests/test_exit_dialog.py                  # exit confirmation and save flow
python -I tests/test_browser_tabs.py                 # tabs, tear-out, merge, unique window numbers
python -I tests/test_tab_rename_and_flow.py          # tab rename, cross-window move without reload, undo preserved
python -I tests/test_win_numbers_and_keys.py         # window number allocation/reuse and shortcuts
python -I tests/test_tab_spacing_ascii.py            # '+' vs '×' safety gap and ASCII exe auto-merge behavior
python -I tests/test_multiwindow_routing.py          # multi-window strict MCP target binding
python -I tests/test_devils_advocate_cross.py        # cross-window edge-case guards
python -I tests/test_mcp_pro.py                      # MCP tool chain and atomic batch rollback
python -I tests/test_mcp_dialog_workbuddy.py         # settings panel and WorkBuddy trust-hash writing
python -I tests/test_mcp_atomic_and_fixes.py         # batch rollback note retention, window screenshots
python -I tests/test_settings_and_blank_pages.py     # settings sections and blank page creation
```

Test hygiene notes:
- Test scripts set `CW_ALLOW_MULTI_INSTANCE=1` and use isolated temporary `--user-data-dir` profiles. Many write `NONE` to `release/cw_data_dir.txt` during the run so the first-run storage card does not appear, then restore it on exit. (`run_all.py` also backs up and restores it.)
- Tests drive windows via CDP. Most park their test windows offscreen (`x=-2600`). Don't manually click test windows while a suite is running — and `test_tab_spacing_ascii.py` sends Win32 `WM_LBUTTONDOWN`/`WM_LBUTTONUP` messages directly to the native strip HWND (no reliance on OS foreground focus). That suite also calls `taskkill /IM courseweaver.exe /F` in cleanup, so don't run it while you have unsaved work in another CourseWeaver window.
- Kill leftover test `courseweaver.exe` and `node` (MCP server) processes if a suite times out — otherwise they hold debug ports, window-number lock files, or lock `release/mcp/courseware_workbench_mcp.js`.
- Test fixtures live in `tests/fixtures/` and are synthetic (no personal documents).

## Commit conventions

Use Conventional Commits: `type(scope): summary` (e.g. `fix(canvas): fix blank space on narrow screens`, `feat(tabs): support double-click rename`).

Before committing:
1. `python shell/build.py` passes.
2. Relevant test suites pass.
3. `git status` contains no `build/`, `release/`, `tools/sdk/`, `tools/.nuget_cache/`, or temporary `_*.py` patch scripts.
4. Both language halves of any touched `.md` file are updated.

---

# 简体中文

[English](#contributing-to-courseweaver) | **简体中文**

感谢你考虑为 CourseWeaver 贡献代码！这份指南介绍工具链、调试方法、代码位置索引、测试方式和容易踩坑的语言限制。

## 环境要求

- **Windows 10 / 11（64 位）**。
- **Python 3.8+**：构建脚本只用标准库。编译 EXE **绝对不需要** `pip install`。（如果 `python` 打开微软商店，请改用 `py -3` 或关闭应用执行别名。）
- **Node.js 22+**：构建时用于 `node --check` 语法检查；MCP 服务运行需要它（依赖内置全局 `WebSocket` 和 `fetch`）。
- **.NET Framework 4.x**：直接用 Windows 自带的 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，不需要装 Visual Studio。
- **WebView2 Runtime**：运行软件和冒烟测试需要。
- **跑 `tests/` 下的自动化测试时**：测试脚本用到 `websocket-client` 和 Pillow（截图校验），两者都已写进 `requirements-dev.txt`。这些只有测试需要，构建不需要：

  ```bash
  pip install -r requirements-dev.txt
  ```

## 构建

在仓库根目录执行：

```bash
# 完整构建：拼资源 → JS 语法检查 → C# 编译 → 启动 EXE 做冒烟测试
python shell/build.py

# 只编译，不跑冒烟测试（迭代更快；适合远程桌面或锁屏下窗口无法渲染的环境）
python shell/build.py --no-smoke
```

产物为 `release/courseweaver.exe`（纯英文文件名）。`build/` 放中间文件（`app.html`、`app.ico`、`version.res`）。`build/` 和 `release/` 都在 `.gitignore` 中。

- **不要直接改 `build/app.html`**——每次构建都会重新生成。改前端请改 `src/` 里的源文件再重新构建。
- `shell/` 放 C# 外壳源码和构建脚本；`tools/` 放外围开发工具（如 `tools/setup_sdk.py` 从微软官方 NuGet 下载 WebView2 SDK 到 `tools/sdk/`，下载缓存放在 `tools/.nuget_cache/`）。`tools/sdk/` 和 `tools/.nuget_cache/` 都不入库。

## 调试界面（Chrome DevTools 远程调试）

前端是跑在 WebView2 里的普通 HTML/JS，可以直接用 Chrome/Edge 的 DevTools 调试：

PowerShell（在仓库根目录执行）：

```powershell
$env:CW_ALLOW_MULTI_INSTANCE="1"
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS="--remote-debugging-port=9222"
.\release\courseweaver.exe
```

Git Bash（在仓库根目录执行）：

```bash
CW_ALLOW_MULTI_INSTANCE=1 WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS="--remote-debugging-port=9222" ./release/courseweaver.exe
```

为什么要加 `CW_ALLOW_MULTI_INSTANCE=1`：默认情况下软件会把新启动的 EXE 合并进已有窗口变成新标签。加上这个变量，调试进程才会作为独立进程启动，不会串进你正在使用的窗口。

连接方法：
1. 用 Chrome 或 Edge 打开 `http://127.0.0.1:9222`，点击 `app.html` 链接即可打开完整的 DevTools（Elements、Console、Sources、Network 都能用）。
2. 多标签时，`http://127.0.0.1:9222/json` 会列出每个标签页各自的调试目标。

注意：CDP 的 `Page.captureScreenshot` 只能截到网页内容，截不到窗口顶部的原生 WinForms 标签栏 `_tabStrip`。要截标签栏请用 Win32 `PrintWindow` 或系统截图。

## 改代码去哪里找文件

**软件运行时不读磁盘上的 `src/`**，而是读编译进 EXE 的资源。改了 `src/` 后必须重新运行 `python shell/build.py`。

| 想改什么 | 去哪里改 |
|---|---|
| 原生窗口、多标签/多窗口搬移、系统文件对话框、每个标签独立的 HTTP MCP 桥 | `shell/Program.cs` |
| 基础界面骨架（三栏 HTML、「打开」「预览」等原生按钮文字、原生 `detect` / `setupPages`） | `src/base.html`（**先看下面的重要提醒第 1 条**） |
| 顶部绿色「导出给AI」按钮（`#exportForAiBtn`）与 AI 修改稿对比循环 | `src/app/wb_loop.js`（逻辑与按钮创建）、`src/app/wb_markup.js`（文字与图标样式） |
| 「设置分页」弹窗与分页逻辑 | `shell/prepare_assets.py` 里的 `pagination()` 补丁 |
| 设置中心（MCP 一键接入、动效、存储目录） | `src/app/wb_settings.js` |
| 顶部「标签页」下拉菜单与标签快捷键 | `src/app/wb_multiwindow.js` |
| 保存、桌面桥、退出确认弹窗、导出副本对话框 | `src/app/wb_core.js` |
| 文字批注面板、把批注嵌入导出的 HTML | `src/app/wb_annotations.js` |
| 图钉、矩形、椭圆、自由圈画笔与标注工具条 | `src/app/wb_markup.js`、`src/app/wb_tool_arbiter.js`、`src/app/wb_ps_tools.js` |
| MCP 服务对外工具列表、参数 JSON schema（25 个工具）与 stdio/HTTP 路由 | `mcp/courseware_workbench_mcp.js`（顶部 `const TOOLS = [...]`、`handleToolCall`） |
| MCP 工具在网页内的具体执行逻辑 | `src/app/wb_mcp_pro.js`（`window.__mcpProExec` 等主力工具）、`src/app/wb_mcp_client.js`（`execTool` 基础工具） |

### 重要提醒

1. **改 `src/base.html` 前先搜一下 `shell/prepare_assets.py`**：`prepare_assets.py` 会在拼装时用字符串锚点/区间替换 `base.html` 里的特定代码（例如 `saveProject`、`pagination`、`help`、默认文件名等）。如果你改的内容正好在被替换的区间里，构建脚本会报 `Patch anchor mismatch` 或直接把你的修改覆盖掉。这种情况下应该去改 `prepare_assets.py` 里的替换模板。
2. **在 `src/app/` 新建 `wb_*.js` 不会自动被拼进去**：模块列表是硬编码的 21 个文件名，必须同时加到 `shell/prepare_assets.py`（读取列表 + 末尾拼接顺序）和 `shell/build.py`（`JS_MODULES`，用于 `node --check`）。
3. **新增或修改一个 MCP 工具通常要动 4 个地方**：
   - `mcp/courseware_workbench_mcp.js`：在 `TOOLS` 里加工具名和 JSON schema；如需特殊路由在 `handleToolCall` 里加分支（普通工具会自动转发给标签页执行）。
   - `src/app/wb_mcp_pro.js`（或 `wb_mcp_client.js`）：在 `window.__mcpProExec` / `execTool` 里写具体修改逻辑，并用快照记录撤销（`snapshotDoc()` + `kind: 'custom'`，或批量合并机制）。
   - `docs/MCP-TOOLS.md`：**英文部分和中文部分同步更新**。
   - `README.md` 与相关测试：中英文两处保持一致。
4. **所有文档必须保持中英双语**：仓库里每份 `.md` 都是同文件内「英文在前 + 完整中文在后」。修改面向用户或开发者的文档时，同一次提交里必须把两半都改掉。
5. **所有自动生成的文件/文件夹名必须是纯 ASCII**：新建文档、导出文件、配置 JSON、截图目录、MCP 临时文件的默认命名都不能含中文或其他非 ASCII 字符（软件界面文案和提示语仍可用中文）。改「导出给 AI」任务包命名时，记得同步改 `wb_loop.js` 和 `Program.cs` 里用来忽略自己导出文件的过滤条件（`_ai_task_r`）。

## 语言与运行环境限制

1. **C# 只能用 C# 5 语法**（`build.py` 调用 .NET Framework 4.0 的 `csc.exe`，且引用集固定）：
   - **不要用**：`?.`、`$"..."` 字符串插值、`out var x`、`using var`、元组解构、switch 表达式等新语法，老老实实用经典 C# 5 写法最稳。
   - 异步返回类型写 `System.Threading.Tasks.Task`（或顶部 `using System.Threading.Tasks;` 后用 `Task`）。
   - 编译引用只有 `System`、`System.Core`、`System.Drawing`、`System.Windows.Forms`、`System.Web.Extensions` 和 WebView2 DLL。**没有引用 `System.Net.Http.dll`**——HTTP 请求请用 `System.Net.HttpWebRequest`，不要用 `HttpClient`。**`SemaphoreSlim` 不可用**（`System.Threading.dll` 未引用），请用 `lock` / `Monitor`。.NET 4.0 也没有 `Marshal.PtrToStringUTF8`。
2. **前端 JS 字符串里不能有字面 `</script`**：会被嵌进 HTML，需写成 `<\/script`（`prepare_assets.py` 的 `esc_js()` 会自动转义）。
3. **用户数据存放位置规则**：新增的用户数据文件（自动备份、最近记录、缓存）必须走 `shell/Program.cs` 里的 `CwDataDir`，尊重用户在「设置 → 存储与备份」里的选择。用户未指定数据目录时，**不要**往 C 盘或 `%LOCALAPPDATA%` 写自动备份和最近记录。只有运行时必需的 `cw_runtime\`、`mcp\` 和 `cw_data_dir.txt` 放在 EXE 同级目录。
4. **所有修改文档的操作都必须可撤销**：程序或 MCP 内部改文档，请压入快照（`snapshotDoc()` + `kind:'custom'`）或使用 `wb_mcp_pro.js` 的批量合并机制，不要绕过撤销栈。
5. **`version.txt` 编码要求**：`shell/version.txt` 由 `rc.exe` 编译，**必须带 UTF-8 BOM 保存**。`build.py` 调 `rc.exe` 时传了 `/i` 包含目录以定位 `app.ico` 和 `app.manifest`，`rc.exe` 出错会直接导致构建失败。

## 运行测试

推荐用测试运行器串行执行（自动备份和恢复 `cw_data_dir.txt`、错开调试端口）：

```bash
pip install -r requirements-dev.txt
python shell/build.py
python tests/run_all.py          # 核心测试集（8 套）
python tests/run_all.py --all    # 全量测试集（16 套，含多进程、拖拽与 MCP 测试）
```

也可以单独运行某一个脚本：

```bash
python -I tests/test_core_regression.py              # 核心编辑、分页、禁用页、纯净导出
python -I tests/test_boundaries.py                   # 30 种边界 HTML 识别与渲染
python -I tests/test_motion_ux.py                    # 动效、减少动态、窄屏溢出
python -I tests/test_all_dialogs_layout.py           # 弹窗/菜单布局、分辨率与 175% DPI 检查
python -I tests/test_exit_dialog.py                  # 退出确认弹窗与保存流程
python -I tests/test_browser_tabs.py                 # 多标签、拆出、合并、编号唯一
python -I tests/test_tab_rename_and_flow.py          # 标签重命名、跨窗口零重载移动、撤销保留
python -I tests/test_win_numbers_and_keys.py         # 窗口编号分配回收、快捷键
python -I tests/test_tab_spacing_ascii.py            # 「+」与「×」安全间距、ASCII EXE 合并行为
python -I tests/test_multiwindow_routing.py          # 多窗口与 MCP 严格绑定
python -I tests/test_devils_advocate_cross.py        # 跨边界误操作防护
python -I tests/test_mcp_pro.py                      # MCP 工具链与原子批量回滚
python -I tests/test_mcp_dialog_workbuddy.py         # 设置面板与 WorkBuddy 信任哈希写入
python -I tests/test_mcp_atomic_and_fixes.py         # 批量回滚批注保留、窗口截图等专项
python -I tests/test_settings_and_blank_pages.py     # 设置分区与新建空白页
```

测试注意事项：
- 测试脚本都会设置 `CW_ALLOW_MULTI_INSTANCE=1` 并使用独立的临时 `--user-data-dir`。很多测试运行期间会把 `release/cw_data_dir.txt` 临时写成 `NONE`（防止弹首次存储位置询问卡片），结束时恢复原文件（`run_all.py` 也会备份和恢复）。
- 测试通过 CDP 操作窗口，大多数把测试窗口停在屏幕外 `x=-2600` 的位置。跑测试时尽量不要手动点测试窗口——例外是 `test_tab_spacing_ascii.py` 会直接向原生标签栏窗口句柄发送 `WM_LBUTTONDOWN`/`WM_LBUTTONUP`（不受其他软件抢占前台焦点影响）。注意该脚本在清理阶段会执行 `taskkill /IM courseweaver.exe /F`，**所以别在另一个 CourseWeaver 窗口还有未保存内容时单独跑它**。
- 如果某套测试超时失败，检查并清理残留的测试 `courseweaver.exe` 和 `node`（MCP 服务）进程，否则它们会占用调试端口、窗口编号锁文件，或锁住 `release/mcp/courseware_workbench_mcp.js`。
- 测试 HTML 样本放在 `tests/fixtures/`，全部是合成生成，不含个人文件。

## 提交规范

使用 Conventional Commits：`type(scope): 描述`（例如 `fix(canvas): 修复窄屏下右侧留白`、`feat(tabs): 支持双击标签重命名`）。

提交前确认：
1. `python shell/build.py` 通过；
2. 相关测试通过；
3. `git status` 里没有混入 `build/`、`release/`、`tools/sdk/`、`tools/.nuget_cache/` 或 `_*.py` 临时补丁脚本；
4. 本次改动的所有 `.md` 文件中英文两半都已同步更新。
