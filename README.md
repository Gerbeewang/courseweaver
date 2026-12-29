# CourseWeaver · 课件工作台

CourseWeaver（课件工作台）是一个 Windows 桌面软件，用来编辑单文件 HTML 课件（比如 AI 生成的演示网页、Reveal / Slidev 导出的 HTML）。

你可以直接在页面上选中文字改字、拖动元素、圈选区域写批注，再让 AI 按批注修改；如果 AI 支持 MCP，它可以直接在你的工作台里改页面、加动画特效并自己截图看效果。软件用 C#（WinForms + WebView2）做窗口外壳，编辑器本身是 HTML/JS。

> - **运行平台**：Windows 10 / 11（64 位）
> - **运行要求**：系统装有 Microsoft Edge WebView2 Runtime（Windows 11 默认自带）。没有的话软件启动会提示，去[微软官网](https://developer.microsoft.com/microsoft-edge/webview2/)下载 **Evergreen Standalone Installer（x64）** 免费安装即可。
> - **许可证**：MIT（详见 [LICENSE](LICENSE)）。
> - **直接下载免安装 EXE**：到 [GitHub Releases](https://github.com/ShanUmx/courseweaver/releases/latest) 下载最新的 `courseweaver-v*.zip`，解压后直接双击 `courseweaver.exe` 即可运行（单文件绿色版，无需安装 .NET，Windows 11 自带所需 WebView2 内核）。也可以自行 **从源码编译**（编译产物为纯英文名 `courseweaver.exe`，不依赖中文路径）。
> - **提示**：Windows 首次运行未签名的开源 EXE 可能弹出 SmartScreen「Windows 已保护你的电脑」提示，点击「更多信息」→「仍要运行」即可（不放心的话建议自己从源码编译）。软件不强制关联 `.html` 后缀（双击 `.html` 默认用浏览器打开），在软件里点「打开」或把文件拖进窗口即可。

![主编辑界面](docs/images/01-editor.png)

## 怎么打开文件

把 `.html` 文件**拖进软件窗口**，或者点右上角 **「打开」** 按钮（快捷键 `Ctrl+O`）选择文件；也可以把文件路径作为参数传给 `courseweaver.exe`。

打开之后：

- **直接改页面**：单击选中文字或图片，拖拽移动、改字号颜色，双击文字就地编辑。右侧面板可以批量改选中对象的文字和样式，也能切换到「源码」直接改 HTML。
- **分页规则**：软件会自动识别 `.slide`、`section`、`article` 等常见分页结构。如果页数分得不对，点左下角底栏显示「自动分页 · N 页」的位置（或左下角「设置分页」按钮）切换规则，可以指定按 `.slide`、`section` 分页或「整份文档作为 1 页」。
- **保存**：按 `Ctrl+S` 保存，支持 `Ctrl+Z` 撤销。注意：**通过「打开」打开过的本地文件已关联原路径，按 `Ctrl+S` 会直接覆盖原文件**；新建空白页或未关联路径的文件第一次按 `Ctrl+S` 才会弹「另存为」。不想覆盖原文件时请用 **`Ctrl+Shift+S`（另存为）** 存成新文件。

## 批注与两种 AI 修改方式

### 方式一：本地 AI 通过 MCP 直接改

支持 MCP 协议的客户端都可以接入，例如 Claude Desktop、Claude Code、Cursor、ZCode、WorkBuddy、Codex、CodeBuddy、Gemini 等。AI 可以直接读写页面 DOM、加 CSS/JS 特效、插入或克隆页面，并且能用无头浏览器渲染页面自己看截图。

![设置里的 MCP 面板](docs/images/03-settings-mcp.png)

**接入步骤**：

1. 打开软件，点顶部栏的 **「设置」** 按钮（齿轮图标，在「标签页」和「使用说明」之间）。
2. 默认就在「智能体与 MCP」标签页，软件会列出检测到的本机客户端。
3. 点对应客户端旁边的 **「一键接入」**。
   - 软件会把配置写入该客户端的配置文件（原文件备份在同目录，文件名后缀为 `.cw_backup_时间.bak`，万一配置出问题可以把备份改回原名恢复）。
   - 写完后看面板底部的提示，**按提示重启对应的客户端**。
   - **WorkBuddy 特别注意**：WorkBuddy 只在启动时读取信任授权列表，所以改完配置后必须**完全退出 WorkBuddy（包括右下角托盘图标）再重新打开**，只关窗口它仍在托盘运行，不会生效。
4. 如果你的客户端不在列表里，复制面板下方的 JSON 手动加到它的 MCP 配置里即可。路径用 EXE 旁边的 `mcp\courseware_workbench_mcp.js`（软件每次启动都会自动把这个脚本释放到 EXE 同级 `mcp\` 目录）：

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

> - 配置里的 `"command": "node"` 要求客户端启动时能在 `PATH` 里找到 `node`。如果客户端报「找不到 node」，把 `"node"` 改成本机 `node.exe` 的完整路径（例如 `C:/Program Files/nodejs/node.exe`），并把路径里 `\` 写成 `/`。
> - **MCP 运行时环境**：MCP Server 需要 Node.js 22 或更新版本（代码里用了 Node 内置的全局 `WebSocket`）。纯编辑功能不需要装 Node.js。
> - **多标签下防止 AI 改错文件**：同时开着多个标签或窗口时，AI 必须先调 `list_windows` 查看有哪些标签/窗口，再用 `set_target_window` 绑定你要改的那一个，否则修改请求会被拒绝。如果绑定的标签被关掉了，AI 会报错停下，不会改去别的标签。

MCP 一共有 25 个工具（增删改查页面、精细 DOM 编辑、批量原子操作、样式管理、实时截图、运行验证、撤销等），完整说明见 [docs/MCP-TOOLS.md](docs/MCP-TOOLS.md)。

### 方式二：网页版 AI 改完自动对比

如果你用的是没有 MCP 的在线 AI（例如 ChatGPT、Kimi、豆包网页版）：

1. 右侧切到「本页批注」，给不满意的页面写批注，或者用上方标注栏圈出要改的位置。
2. 点工具栏上的绿色 **「导出给AI」** 按钮。软件会把带批注的 HTML 保存到指定文件夹，并开始监听这个文件夹和系统的「下载」文件夹。
3. 把这个 HTML 上传给在线 AI，对它说「开始」（文件里已经带了给 AI 的修改规则）。
4. AI 改完后下载 HTML：
   - 文件下载到被监听的文件夹后，工作台会弹出 **「收到 AI 返回的修改稿」** 提示，点「立即对比审阅」打开左右对照界面；
   - 如果 AI 只给了代码框，用面板上的「导入修改稿 / 粘贴 AI 代码」把代码贴进来也行。
5. 对比满意就点「采纳此版并进入下一轮」（已处理的批注自动归档），不满意就退回原稿，批注保留。

![圈选批注](docs/images/02-markup.png)

## 多标签与多窗口

像浏览器一样使用标签栏（位于窗口最上方、标题栏下方）：

- **新建标签**：点标签栏的 `+`、双击标签栏空白处、按 `Ctrl+T`，或点顶部「标签页」菜单选「新建空白标签页」。
- **打开新文件**：默认情况下，再启动一次 `courseweaver.exe`（或再传一个 HTML 文件给它）会在**已有窗口里新开一个标签页**，不会把当前窗口替换掉。
- **切换标签**：`Ctrl+Tab` / `Ctrl+Shift+Tab` 前后切换，`Ctrl+1` ~ `Ctrl+9` 跳到对应位置的标签，或直接点标签。
- **重命名标签**：双击标签名即可就地修改（`Enter` 确认、`Esc` 取消）。**改的只是标签上显示的名字，不会改磁盘上的文件名**；也可以在右键菜单里重命名。
- **拆出成独立窗口**：按住标签拖到标签栏外面松开、右键标签选「拆出为独立窗口」，或按 `Ctrl+N` 新开一个空白独立窗口。
- **合并回标签 / 移入其他窗口**：把标签拖到另一个工作台窗口的标签栏（或窗口区域）松开；或者右键标签 →「移动到其他窗口」选目标窗口；也可以在「标签页」菜单选「合并其他窗口的标签到本窗口…」把整个窗口收拢进来。
- **关闭标签**：点标签上的 `×` 或按 `Ctrl+W`。标签里有未保存修改时，只在这个标签里弹出保存确认框；关掉最后一个标签会关闭整个窗口。

因为新建独立窗口和拆出标签都在**同一个进程内**完成，标签在不同窗口之间来回搬移时**不会重新加载课件**，`Ctrl+Z` 撤销历史和批注都会保留。

![多标签与独立窗口](docs/images/multitab.png)

## 文件和缓存都写在哪里？

软件写入磁盘的文件分两类：

1. **自动备份、最近打开记录、浏览器用户数据**：
   - 首次启动时，软件会弹一个小卡片问你「选择数据存储位置」：你可以点选推荐的盘符（例如 `D:\CoursewareData`），也可以点「暂不设置（不保留自动备份）」。
   - 选择了目录后：自动备份草稿、最近文件记录和 WebView2 的浏览器用户数据目录都放在**这个指定目录**下。
   - 选择了「暂不设置」后：不写自动备份和最近打开记录；WebView2 的临时配置文件放到系统临时目录（`%TEMP%\CW_Profile_Ephemeral_*`，通常位于 C 盘），正常退出软件进程时自动删除（若进程被强制结束可能残留，可手动清理）。
2. **程序运行必需的释放文件**（始终在 EXE 所在目录下，不看上面的设置）：
   - `cw_runtime\`：软件启动时把内嵌的界面网页（`cw_runtime\web\`）和 WebView2Loader.dll（`cw_runtimebin\`）释放到这里；
   - `mcp\courseware_workbench_mcp.js`：MCP 服务脚本；
   - `cw_data_dir.txt`：记录你上面选择的存储目录路径（如果你选了「暂不设置」，里面写的是 `NONE`，下次启动就不再弹那个询问卡片）。

> **使用建议**：把 `courseweaver.exe` 放在自己有读写权限的目录（比如 `D:\Tools\` 或桌面文件夹），不要放进 `C:\Program Files\` 这类需要管理员权限才能写入的系统目录，否则释放运行文件时可能因权限不足失败。
>
> 想重置「首次启动询问」：删掉 EXE 旁边的 `cw_data_dir.txt` 后重新启动软件即可。想更改存储目录：打开「设置 → 存储与备份」直接修改或关闭（修改后旧目录里已有的备份不会自动搬迁）。

## 从源码构建

**从源码构建**（在仓库根目录执行命令；如果你是从 GitHub 页面下载的源码包，点 **Code → Download ZIP** 解压，或用 `git clone` 把仓库拉下来）：

构建本身只用下面 3 个工具，**全部不需要 `pip install` 也不用 `npm install`**（首次构建另需联网下载一次约 10 MB 的微软 WebView2 SDK；若跑默认冒烟测试，电脑需装有 WebView2 Runtime）：

1. **Python 3.8+**（只用到标准库；如果 `python` 命令跳微软商店，请在 Windows「设置 → 应用 → 高级应用设置 → 应用执行别名」里关掉 python.exe 的商店别名，或改用 `py` 命令运行脚本）；
2. **Node.js 22+**（构建脚本默认用它做 `node --check` 语法检查）；
3. Windows 自带的 **.NET Framework 4.x 编译器**（完整路径 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，Windows 10/11 一般自带，不需要另装 .NET 6/8 SDK）。

首次构建时 `tools/setup_sdk.py` 会自动从微软官方 NuGet 下载 WebView2 SDK 到 `tools/sdk/`，下载一次后离线也能构建。

**构建命令**（在仓库根目录执行）：

```bash
python shell/build.py
```

执行过程：
1. 把 `src/base.html` 和 `src/app/wb_*.js` 拼成 `build/app.html` 并生成图标；
2. 对所有 JS 模块和拼好的完整脚本做 `node --check` 语法检查；
3. 调用 `csc.exe` 编译生成 `release/courseweaver.exe`；
4. 自动启动编译好的 EXE 做一次冒烟测试（验证第 1 页渲染、点击第 3 张卡片能翻到第 3 页）。

产物位置：

```
release/courseweaver.exe
release/mcp/courseware_workbench_mcp.js
```

**常见构建问题与处理**：

| 现象 | 原因与处理 |
|---|---|
| 卡在下载 WebView2 SDK / 下载超时 | 网络访问 nuget.org 不稳定。脚本会打印出官方 `.nupkg` 下载地址（`https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/1.0.4443.33`），用浏览器或代理下载后，以文件名 `microsoft.web.webview2.1.0.4443.33.nupkg`（保持全小写、带版本号）放进 `tools/.nuget_cache/`，再重跑 `python tools/setup_sdk.py` 和 `python shell/build.py` |
| `python` 打不开或弹出微软商店 | 改用 `py -3 shell/build.py` 运行 |
| `'node' 不是内部或外部命令` | Node.js 未加入 PATH，重新安装 Node 时勾选「Add to PATH」并重启终端 |
| C# 编译完成但冒烟测试失败（例如 SmartScreen 拦截、远程桌面限制弹窗） | 如果 `release/courseweaver.exe` 已经生成且能手动双击打开，可用 `python shell/build.py --no-smoke` 只编译跳过冒烟 |

## 常用快捷键

| 快捷键 | 作用 |
|---|---|
| `Ctrl+O` | 打开本地 HTML 文件 |
| `Ctrl+S` / `Ctrl+Shift+S` | 保存 / 另存为 |
| `Ctrl+Z` / `Ctrl+Shift+Z` | 撤销 / 重做 |
| `Ctrl+T` | 新建空白标签页 |
| `Ctrl+N` | 新开一个独立窗口 |
| `Ctrl+W` | 关闭当前标签页 |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | 切换到下一个 / 上一个标签 |
| `Ctrl+1` ~ `Ctrl+9` | 跳到第 1~9 个标签 |
| `Ctrl+B` / `Ctrl+Shift+B` | 显示/隐藏左侧面板 / 右侧面板 |
| `Alt+D` | 禁用 / 启用当前页（纯净导出时会跳过禁用页） |
| `Esc` | 退出当前编辑模式，或关闭菜单、弹窗 |

## 目录结构

```
├── README.md / LICENSE / THIRD-PARTY-NOTICES.md
├── CONTRIBUTING.md / CHANGELOG.md / ARCHITECTURE.md
├── requirements-dev.txt       运行 tests/ 下测试脚本才需要的 pip 依赖（构建不需要）
├── src/
│   ├── base.html              基础编辑器 HTML 骨架
│   └── app/                   前端功能模块 wb_*.js
├── shell/                     桌面外壳与构建（C# 外壳、拼资源、build.py、冒烟测试）
├── mcp/
│   └── courseware_workbench_mcp.js   MCP 服务源文件
├── tools/
│   └── setup_sdk.py           下载 WebView2 SDK 的小工具（首次运行后生成 tools/sdk/ 缓存）
├── docs/                      详细文档与截图
└── tests/                     自动化测试脚本与测试样本
```

目录分工：`shell/` 放桌面软件本身的 C# 源码和主构建脚本；`tools/` 放开发辅助脚本（如 SDK 下载脚本）和构建时下载的编译依赖（`tools/sdk/`）。

## 已知限制

- **只支持 Windows**，依赖 WinForms 与 WebView2，没有 macOS / Linux 版本。
- **编辑画布默认不执行页面 `<script>`**：避免课件自带的翻页脚本干扰编辑和选中。要看动画和交互效果点「预览」（`F11` 或「预览」按钮），导出的 HTML 默认保留脚本。
- **部分 MCP 操作可能弹系统对话框**：例如 `save_workbench` 在不传 `saveAsPath`、且当前文件尚未指定过保存路径（`knownSavePath` 为空）时，会弹出系统「另存为」窗口让用户手动选路径（已有路径则直接保存）。自动化保存时请让 AI 传 `saveAsPath`。
- **保存与导出的差异**：MCP 的 `save_workbench` 和 `Ctrl+S` 保存的 HTML 会带上批注数据块（方便下次继续改）；如果你要发给学员演示的纯净版本，用「另存为 ▾ → 导出纯净成品（不带批注）」，它会去掉批注数据并剔除标记了「禁用」的页面。
- **C# 只支持 C# 5 语法**：因为直接用 .NET Framework 4.0 的 `csc.exe` 编译，代码里不要用 `?.`、`$""` 等 C# 6+ 写法。

## 许可证与第三方组件

本项目采用 **MIT 许可证**（见 [LICENSE](LICENSE)），可自由使用、修改和商用，需保留版权声明。

编译时会把微软 WebView2 SDK 的 3 个库文件嵌入 EXE（许可是微软的类 BSD 3-Clause 再分发条款，允许嵌入分发），完整第三方版权声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。WebView2 Runtime 由用户系统提供。
