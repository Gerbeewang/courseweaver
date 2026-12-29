# Third-Party Notices

**English** | [简体中文](#简体中文)

CourseWeaver's own source code is released under the MIT License (see `LICENSE` in the repository root). The third-party components below are used during build or at runtime, and remain subject to their respective copyright holders and licenses.

## 1. Microsoft WebView2 SDK

- **Purpose**: embeds the Chromium engine inside WinForms windows. At build time, `shell/build.py` embeds these three files as resources inside `courseweaver.exe`:
  - `Microsoft.Web.WebView2.Core.dll`
  - `Microsoft.Web.WebView2.WinForms.dll`
  - `WebView2Loader.dll` (x64)
- **Copyright**: Copyright (C) Microsoft Corporation. All rights reserved.
- **Source**: none of these binaries are committed to this git repository. On the first run of `python shell/build.py`, `tools/setup_sdk.py` downloads `Microsoft.Web.WebView2` from Microsoft's official NuGet feed (default version `1.0.4443.33`) and extracts them into `tools/sdk/`.
- **License text** (reproduced from `LICENSE.txt` inside the NuGet package):

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## 2. Microsoft Edge WebView2 Runtime

- Running CourseWeaver requires Microsoft Edge WebView2 Runtime (the Chromium runtime) to be installed on the system.
- It is preinstalled on Windows 11. On Windows 10, download the free installer from Microsoft's official site (**Evergreen Standalone Installer – x64**):
  <https://developer.microsoft.com/microsoft-edge/webview2/>
- This repository does not redistribute the runtime installer.

## 3. Node.js (runtime helper for MCP; not bundled into the EXE)

The MCP server script `mcp/courseware_workbench_mcp.js` runs using the user's own Node.js installation, and requires **Node.js 22 or newer** (it uses Node's built-in global `WebSocket` and `fetch`). Node.js is licensed under the MIT License.

## 4. websocket-client (development tests only; not bundled)

- Used only by Python test scripts under `tests/` to drive CourseWeaver over the Chrome DevTools Protocol (CDP).
- License: BSD 3-Clause (Copyright (c) 2018 Hiroki Arai and contributors).
- Install via `pip install -r requirements-dev.txt`. Building `courseweaver.exe` does not require it — `shell/build.py` runs its smoke gate with `shell/mini_ws.py`, a stdlib-only WebSocket implementation.

## 5. Base editor skeleton `src/base.html`

`src/base.html` is the HTML editor skeleton for this project (3-column layout, base DOM selection and drag-to-edit, pagination and page navigation). CourseWeaver's desktop shell, unified undo stack, annotation system, multi-tab support, and MCP integration were built on top of it. `src/base.html` is licensed under the MIT License in this repository's `LICENSE` file. Earlier versions of the template file were hosted on a third-party static hosting platform that injected an analytics script tag; `shell/prepare_assets.py` strips that script on every build so the resulting application runs completely offline and sends no telemetry.

---

# 简体中文

[English](#third-party-notices) | **简体中文**

本项目自有代码采用 MIT 许可证（见根目录 `LICENSE`）。以下第三方组件在编译或运行过程中使用，其权利和许可证归各自版权方所有。

## 1. Microsoft WebView2 SDK

- **用途**：在 WinForms 窗体中嵌入 Chromium 内核。编译时 `shell/build.py` 会把下列三个文件作为资源嵌入生成的 `courseweaver.exe`：
  - `Microsoft.Web.WebView2.Core.dll`
  - `Microsoft.Web.WebView2.WinForms.dll`
  - `WebView2Loader.dll`（x64）
- **版权**：Copyright (C) Microsoft Corporation. All rights reserved.
- **来源**：Git 仓库不包含这些二进制文件。首次执行 `python shell/build.py` 时，`tools/setup_sdk.py` 自动从微软官方 NuGet 源下载 `Microsoft.Web.WebView2` 包（当前默认版本 `1.0.4443.33`）并解压到 `tools/sdk/`。
- **许可证全文**（摘自 NuGet 包内附带的 `LICENSE.txt`）：

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## 2. Microsoft Edge WebView2 Runtime

- 运行本软件需要系统安装 Microsoft Edge WebView2 Runtime（Chromium 浏览器内核运行时）。
- Windows 11 默认已安装；若 Windows 10 未安装，可从微软官网下载免费安装包（选择 **Evergreen Standalone Installer – x64**）：
  <https://developer.microsoft.com/zh-cn/microsoft-edge/webview2/>
- 本仓库不分发该运行时安装包。

## 3. Node.js（MCP 运行时辅助工具，不打包进 EXE）

MCP 服务脚本 `mcp/courseware_workbench_mcp.js` 由用户本机的 Node.js 执行，要求 **Node.js 22 或更高版本**（依赖 Node 内置的全局 `WebSocket` 与 `fetch`）。Node.js 采用 MIT 许可证。

## 4. websocket-client（仅测试使用，不打包进软件）

- 仅 `tests/` 目录下的 Python 测试脚本通过 Chrome DevTools Protocol（CDP）驱动软件进行测试时使用。
- 许可证：BSD 3-Clause（Copyright (c) 2018 Hiroki Arai 及贡献者）。
- 安装方式：`pip install -r requirements-dev.txt`。构建 `courseweaver.exe` 不需要它——`shell/build.py` 自带的冒烟测试使用 `shell/mini_ws.py`（用 Python 标准库实现的 WebSocket 通信）。

## 5. 编辑器基底 `src/base.html` 说明

`src/base.html` 是本项目的 HTML 编辑器界面骨架（三栏布局、原生 DOM 选中与拖拽改字、分页与翻页逻辑），本项目后续的桌面外壳、统一撤销栈、批注系统、多标签和 MCP 等功能都在其之上开发。`src/base.html` 以本仓库 `LICENSE` 中的 MIT 条款授权。原始模板文件早期曾托管于第三方静态托管平台，文件中可能带有平台自动注入的统计脚本标签；`shell/prepare_assets.py` 在每次构建时会自动删除该脚本，保证最终软件完全离线运行、不发送遥测数据。
