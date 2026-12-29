# 参与贡献与开发指南

## 环境要求

- Windows 10 / 11（64 位）
- **Python 3.8+**：构建脚本只用标准库，不需要 `pip install` 任何东西。
- **Node.js 22+**：构建时用于 `node --check` 语法检查；MCP Server 运行需要 Node 内置的 `WebSocket` 和 `fetch`（需要 Node 22+）。
- **.NET Framework 4.x**：系统自带的 `csc.exe`，不需要 Visual Studio。
- **WebView2 Runtime**：运行软件及冒烟测试需要。
- **跑自动化测试时**：`tests/` 下的测试脚本用到 `websocket-client`，安装一下：
  ```bash
  pip install -r requirements-dev.txt
  ```

## 构建

在仓库根目录执行：

```bash
# 完整构建：拼资源 → JS 语法检查 → C# 编译 → 启动 EXE 做冒烟测试
python shell/build.py

# 只编译，不跑冒烟测试（适合远程桌面或锁屏下窗口无法正常渲染的环境）
python shell/build.py --no-smoke
```

产物在 `release/courseweaver.exe`。`build/` 放中间文件（`app.html`、`app.ico`、`version.res`），这些目录都在 `.gitignore` 里，不要手动改 `build/app.html`——每次构建它都会被重新生成，改前端要改 `src/` 里的源文件再重新构建（平时迭代加 `--no-smoke` 会快很多）。

**目录约定**：`shell/` 放软件本身的 C# 源码和构建脚本；`tools/` 放外围开发工具（如 `setup_sdk.py` 下载 SDK 到 `tools/sdk/`，下载缓存 `.nupkg` 放在 `tools/.nuget_cache/`，这两个目录都不入库）。

## 调试界面（远程调试端口）

前端是 HTML/JS，可以用 WebView2 远程调试端口排查。下面给 PowerShell 和 Git Bash 两种写法（在仓库根目录执行）：

```powershell
# PowerShell：
$env:CW_ALLOW_MULTI_INSTANCE="1"
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS="--remote-debugging-port=9222"
.\release\courseweaver.exe
```

```bash
# Git Bash：
CW_ALLOW_MULTI_INSTANCE=1 WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS="--remote-debugging-port=9222" ./release/courseweaver.exe
```

为什么要加 `CW_ALLOW_MULTI_INSTANCE=1`：软件默认会把新启动的 EXE 合并进已有窗口的标签里。加上这个变量，你的调试窗口才会作为独立进程启动，不会串进你日常使用的窗口。

连上调试：

1. 用 Chrome 或 Edge 浏览器打开 `http://127.0.0.1:9222`，点击列出的 `app.html` 页面链接，就能直接打开熟悉的 **Chrome DevTools** 界面（Elements、Console、Sources、Network 都能用）。
2. 如果你的 EXE 里有多个标签页，`http://127.0.0.1:9222/json` 会列出每个标签的页面项，点开对应标题那个即可。

## 改代码去哪里找文件

**改了 `src/` 里的文件后，必须重新运行 `python shell/build.py` 才会打进 EXE**，软件运行时读取的是内嵌在 EXE 里的资源，不是直接读磁盘上的 `src/`。

| 想改什么 | 去哪里改 |
|---|---|
| 原生窗口、多标签/多窗口搬移、系统文件对话框、本地 HTTP/MCP 桥 | `shell/Program.cs` |
| 基础界面骨架（三栏 HTML、原生按钮文字如「打开」「预览」、原生分页 `detect` / `setupPages`） | `src/base.html`（**注意下面第 1 条警告**） |
| 顶部「导出给AI」按钮（`#exportForAiBtn`） | `src/app/wb_loop.js`（创建）、`src/app/wb_markup.js`（文字与图标设置） |
| 「设置分页」弹窗与逻辑 | `shell/prepare_assets.py` 里的 `pagination()` 补丁 |
| 设置中心（MCP 一键接入面板、动效、存储目录） | `src/app/wb_settings.js` |
| 顶部「标签页」下拉菜单与快捷键补充 | `src/app/wb_multiwindow.js` |
| 保存、桌面桥、退出确认弹窗、导出副本对话框 | `src/app/wb_core.js` |
| 文字批注面板、批注嵌入 HTML | `src/app/wb_annotations.js` |
| 图钉/矩形/椭圆/圈画笔与标注工具条 | `src/app/wb_markup.js`、`src/app/wb_tool_arbiter.js`、`src/app/wb_ps_tools.js` |
| MCP 服务对外声明的工具列表与参数 schema（25 个工具定义） | `mcp/courseware_workbench_mcp.js`（顶部 `const TOOLS = [...]`） |
| MCP 网页端工具的具体执行逻辑 | `src/app/wb_mcp_pro.js`（新工具主入口）、`src/app/wb_mcp_client.js`（基础工具分发） |

### 重要提醒

1. **改 `src/base.html` 前先搜一下 `shell/prepare_assets.py`**：`prepare_assets.py` 会在拼资源时对 `base.html` 里的特定代码段做字符串替换补丁（例如替换 `saveProject`、`pagination`、`help` 等函数）。如果你改的文字正好落在被替换的那一段里，构建脚本会报 `Patch anchor mismatch` 或把你的改动覆盖掉。遇到这种情况，应该去改 `shell/prepare_assets.py` 里对应的替换模板。
2. **新增或修改一个 MCP 工具通常要动 3 个地方**：
   - `mcp/courseware_workbench_mcp.js`：在 `TOOLS` 数组里加工具名和参数 schema；在 `handleToolCall` 里加对应分支（如果是直接转发给工作台执行的一般分支会自动处理，特殊分支参考 `list_windows`）。
   - `src/app/wb_mcp_pro.js`（或 `wb_mcp_client.js`）：在 `window.__mcpProExec` 或 `execTool` 里写实际的课件修改逻辑，并确保用快照撤销（参考现有 `kind:'custom'` 写法）。
   - `docs/MCP-TOOLS.md` 和 `README.md` 的工具说明同步更新。
3. 所有 `src/app/wb_*.js` 会被拼进同一个 `<script>` 顶层闭包，共享 `model`、`roots`、`past`、`verNow`、`nativeHost` 等变量。加载顺序在 `shell/prepare_assets.py` 末尾决定。

## 语言与实现上的限制

1. **C# 只能用 C# 5 语法**：`build.py` 调用 .NET Framework 4.0 的 `csc.exe`。
   - 禁用：`?.`、`$"..."`、`out var x`、`using var`、元组解构、switch 表达式。
   - 异步返回类型：写完整命名空间 `System.Threading.Tasks.Task`，或在文件顶部 `using System.Threading.Tasks;` 后用 `Task`。
   - 当前编译引用只包含 `System`、`System.Core`、`System.Drawing`、`System.Windows.Forms`、`System.Web.Extensions` 和 WebView2 DLL，没有引用 `System.Net.Http.dll`。需要 HTTP 请求请用 `System.Net.HttpWebRequest`；需要同步锁请用 `lock` / `Monitor`（`SemaphoreSlim` 在 `System.Threading.dll` 中）。
2. **嵌入 JS 字符串不能出现字面 `</script`**：`prepare_assets.py` 的 `esc_js()` 会自动转义成 `<\/script`。
3. **自动备份和最近记录的存放规则**：新增的用户数据文件必须走 `CwDataDir`（`shell/Program.cs`），尊重用户在「设置 → 存储与备份」里的选择（未指定数据目录时不写自动备份/最近记录）。注意运行时必需的 `cw_runtime\`、`mcp\` 和 `cw_data_dir.txt` 仍会放在 EXE 同级目录。
4. **所有修改可撤销**：MCP 或程序内部改文档，请走 `snapshotDoc()` + `kind:'custom'` 快照（或 `wb_mcp_pro.js` 的批量合并机制），不要绕过撤销栈。

## 运行测试

推荐直接用测试运行器串行执行（自动清理端口与临时指针文件，避免连跑互相干扰）：

```bash
pip install -r requirements-dev.txt
python shell/build.py
python tests/run_all.py          # 核心测试集（8 套）
python tests/run_all.py --all    # 全量测试集（16 套，含多进程与 MCP 压测）
```

也可以单独运行某一个脚本：

```bash
python tests/test_core_regression.py         # 核心编辑、分页、禁用页、纯净导出（14 项）
python tests/test_boundaries.py              # 30 种边界 HTML 识别与渲染
python tests/test_motion_ux.py               # 动效、减少动态、窄屏溢出（15 项）
python tests/test_all_dialogs_layout.py      # 19 种弹窗/菜单布局、分辨率与 175% DPI（45 项）
python tests/test_exit_dialog.py             # 退出确认弹窗与保存流程（9 项）
python tests/test_browser_tabs.py            # 多标签、拆出、合并、编号唯一（23 项）
python tests/test_tab_rename_and_flow.py     # 标签重命名、跨窗口零重载移动、撤销保留（15 项）
python tests/test_win_numbers_and_keys.py    # 窗口编号分配回收、快捷键（6 项）
python tests/test_multiwindow_routing.py     # 多窗口与 MCP 严格绑定（14 项）
python tests/test_devils_advocate_cross.py   # 跨边界误操作防护（9 项）
python tests/test_mcp_pro.py                 # MCP 工具链与原子批量回滚（20 项）
python tests/test_mcp_dialog_workbuddy.py    # 设置面板与 WorkBuddy 信任哈希写入（12 项）
python tests/test_mcp_atomic_and_fixes.py    # 批量回滚批注保留、窗口截图等专项（7 项）
python tests/test_settings_and_blank_pages.py # 设置分区与新建空白页（14 项）
```

测试注意事项：

- 测试脚本都会设置 `CW_ALLOW_MULTI_INSTANCE=1` 并使用独立的临时浏览器配置目录。很多测试还会修改 `release/cw_data_dir.txt` 临时写成 `NONE`（告诉软件「用户已选择不设置数据目录」以免弹出首次询问卡片），测试结束时再恢复原文件。
- 测试运行依赖通过 CDP 操作窗口，跑测试时尽量不要手动去操作弹出的测试窗口（它们多数被停在屏幕外 `x=-2600` 的位置）。
- 测试用的 HTML 样本放在 `tests/fixtures/`（合成生成，不含个人文件）。

## 提交规范

提交信息用 Conventional Commits：`type(scope): 描述`（例如 `fix(canvas): 修复窄屏下右侧留白`、`feat(tabs): 支持双击标签重命名`、`docs: 更新构建说明`）。

提交前确认：
1. `python shell/build.py` 通过；
2. 相关测试通过；
3. `git status` 里没有混入 `build/`、`release/`、`tools/sdk/`、`tools/.nuget_cache/` 或 `_*.py` 临时文件。
