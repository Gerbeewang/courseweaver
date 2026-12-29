# 第三方组件与许可声明

本项目自有代码采用 MIT 许可证（见根目录 `LICENSE`）。以下第三方组件在编译或运行过程中使用，其权利和许可证归各自版权方所有。

## 1. Microsoft WebView2 SDK

- **用途**：在 WinForms 窗体中嵌入 Chromium 内核。编译时 `shell/build.py` 会把下列三个文件作为资源嵌入生成的 EXE：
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
- Windows 11 默认已安装；若 Windows 10 未安装，可从微软官网下载免费安装包（选择 **Evergreen Standalone Installer - x64**）：
  <https://developer.microsoft.com/zh-cn/microsoft-edge/webview2/>
- 本仓库不再分发该运行时安装包。

## 3. Node.js（运行时辅助工具，不打包进软件）

MCP 服务脚本 `mcp/courseware_workbench_mcp.js` 由用户本机的 Node.js 执行，要求 Node.js 22 或更高版本（依赖 Node 内置的全局 `WebSocket` 与 `fetch`）。Node.js 采用 MIT 许可证。

## 4. websocket-client（仅测试使用，不打包进软件）

- 仅 `tests/` 目录下的 Python 测试脚本通过 Chrome DevTools Protocol 驱动软件进行测试时使用。
- 许可证：BSD 3-Clause（Copyright (c) 2018 Hiroki Arai 及贡献者）。
- 安装方式：`pip install -r requirements-dev.txt`。构建 EXE 不需要它（`shell/build.py` 自带的 `shell/mini_ws.py` 用 Python 标准库实现了冒烟测试所需的 WebSocket 通信）。

## 5. 编辑器基底 `src/base.html` 说明

`src/base.html` 是本项目的 HTML 编辑器界面骨架（三栏布局、原生 DOM 选中与拖拽改字、分页与翻页逻辑），本项目后续的桌面外壳、撤销栈、批注、多标签和 MCP 等功能都在其之上开发。`src/base.html` 以本仓库 `LICENSE` 中的 MIT 条款授权。原始模板文件曾托管于第三方静态托管平台，因此文件中可能带有平台自动注入的统计脚本标签；`shell/prepare_assets.py` 在每次构建时会自动删除该脚本，保证最终软件完全离线运行、不发送遥测数据。
