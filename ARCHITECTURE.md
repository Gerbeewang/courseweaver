# 课件工作台 — 架构说明（给接手工程师）

> 面向第一次接触本项目的工程师：先读这一页，再进代码。避免踩已经踩过的坑。

## 1. 这是什么

把单个 HTML 课件变成 Windows 桌面编辑器：`课件工作台.exe`（C# WinForms + WebView2 单文件，运行时把内嵌的 `app.html` 释放到 `%LOCALAPPDATA%\CoursewareWorkbench\web\<ver>_<hash>` 运行）。

- **不使用 npm / 打包器 / 前端框架**：所有 JS 模块都是普通脚本，拼接进同一个 `<script>`，共享一个顶层闭包（IIFE）的词法作用域。
- **不使用 C# 包管理器**：`tools/csc.exe`（.NET Framework 4.0 编译器，**只支持 C# 5 语法**：不能用 `?.`、字符串插值、`async` 里 `catch` 内 `await`）。

## 2. 目录与真实数据流

```
tools/
  Program.cs            # WinForms 外壳：WebView2 加载、消息桥、文件监听、MCP HTTP 桥、资源解析器
  prepare_assets.py     # 读原始 HTML + 各 wb_*.js 模块，拼成 app.html，并做若干原文 patch
  build.py              # node --check 各模块 → 拼完整脚本再 check → csc 编译 → smoke_gate.py 冒烟测试
  smoke_gate.py         # 启动编译好的 exe，验证画布第 1 页渲染、点卡片 3 切到第 3 页、标注栏存在
  test_boundaries.py    # 30 个真实分页/渲染边界回归测试（CDP 驱动，后台最小化运行）
  test_core_regression.py # 核心工具与功能回归（光标、定位、框选、纯净导出、禁用/克隆页等）
  test_motion_ux.py     # 动效、减少动态、窄宽屏、深色系与源码弹窗响应回归
  wb_*.js               # 功能模块（拼接顺序见 prepare_assets.py，越靠后的模块能包覆前面模块的函数）
release/
  mcp/courseware_workbench_mcp.js  # 纯 Node.js stdio MCP Server（零 npm 依赖），通过 127.0.0.1 本地桥接管软件
```

## 3. 最重要的 6 条不变量（改了必坏的历史教训）

1. **所有 `wb_*.js` 都拼接在主 IIFE 内部、`const initial=JSON.parse(...)` 之前**：
   - 模块里能直接读写词法变量 `model`、`roots`、`here`、`preview`、`mirror`、`replica`、`past`、`future`、`verNow`、`verSeq`、`savedVer`、`marked`、`writing`、`knownSavePath`、`nativeHost`。
   - **注意：`nativeHost` 是 `const` 词法变量，不在 `window` 上**。写 `window.nativeHost` 恒为 `undefined`（这个坑曾导致导出后的文件夹监听永远不开）。
   - 模块可以 `const orig = render; render = function(...) { ... }` 包装核心函数，**但当前存在多层包装链**（详见下文「历史包袱」），新增功能优先用暴露的 API 或挂 DOM 事件，不要再叠包装。
2. **`element(tag, text, cls)` 的第二个参数是 `textContent` 不是 class**。传类名会把它变成可见文字印在界面上。
3. **任何标签内字符串都不能出现字面 `</script`**（HTML 解析器会提前闭合脚本），由 `esc_js()` 转成 `<\/script`。Python 拼 JS 字符串时永远用 `chr(10)` 或 raw string，别让 `"\n"` 变成字符串里的真实换行。
4. **`#tag` 和右侧原 `h2` 不能从 DOM 删除**（原版 `inspect()` 会写 `$('tag').textContent`），只能 `display:none` 隐藏。
5. **不要给 `html, body` 加 `scrollbar-gutter: stable`**：会永久留出 15px 空白，导致所有 `position:fixed; inset:0` 的全屏层右边和底边对不齐。
6. **撤销/历史**：统一走 `past` / `future` + `verNow` / `savedVer`（`verNow !== savedVer` 即未保存）。
   - 结构/跨页变更用 `snapshotDoc()` 存全量 `html` 压入 `kind:'custom'`；
   - 单属性改动用 `record({back, forward}, token)` 压入 `kind:'inc'`（`token` 相同且间隔 <900ms 合并）；
   - 批注用 `kind:'anno'`，圈画用 `kind:'mark'`。`travel(from,to,undo)` 分发处理这几类。

## 4. 当前已知历史包袱（审计结论，供后续重构参考）

### 4.1 函数多层包装链（高认知成本）
`prepare_assets.py` 改了主脚本后，各 `wb_*.js` 又在外层反复重赋值包装同名函数（按注入顺序层层套娃）：
- `render`：原版 → `wb_markup.js`（延时重画圈画层）→ `wb_thumb_fix.js`（修 `.reveal`）→ `wb_stability.js`（唯一 UID + 画布可见性修复）被**包 3 层**。
- `drawList` / `update`：`wb_annotations.js` → `wb_disabled_pages.js` 各被**包 2 层**。
- `managePages`：`wb_annotations.js` 插入「批注此页」 → `wb_disabled_pages.js` 插入「禁用此页」和「多选克隆」。
- `play`：`wb_ui.js`（绑 Esc）→ `wb_disabled_pages.js`（隐藏禁用页）。
- `mountMini`：原版 → `wb_thumb_fix.js`（整套重写）→ `wb_stability.js`（再包一层加图片解析）→ 且原 `mountMini` 死代码仍在 `app.html` 里。

**接手建议**：阅读某个核心函数行为时，先用 `grep -n "xxx = function\|function xxx(" tools/wb_*.js` 看全链路。长期应收敛为「原版只做一件事 + 明确的钩子回调」，消除多层 monkey-patch。

### 4.2 21 个常驻 `setInterval` 轮询（高频后台唤醒）
代码里用定时器弥补「状态不同步」：80ms 同步 zoom 变量、100ms 重贴光标样式、160ms 强制唯一激活按钮状态、500ms 查 model 是否变了、900ms 重新挂载定位按钮、1200ms 重新挂菜单项、1500ms 重新挂载分页下拉等。
其中相当一部分**有对应的真实事件可订阅**（`load` 事件、MutationObserver 精确监听、点击/自定义事件），轮询是历史迭代中为了快速止血留下的权宜之计，属于可以安全替换的历史包袱（方案见性能审计报告）。

### 4.3 CSS `!important` 大战（739 处）
`wb_markup.js`（288 处）、`wb_ui.js`（95 处）等多处 CSS 注入反复互相覆盖（`overflow`、`height`、`padding`、`display`），只能靠后注入和 `!important` 赢。属于历史多轮补丁叠加的包袱。理想状态是只保留 `prepare_assets.py` 生成的一套权威样式表。

### 4.4 历史死代码
- 原版 `#pages .pageCard.paused` 样式在原版中从未被 JS 使用（纯样式残留），已在 v1.5.1 被「禁用此页」正式启用。
- `wb_thumb_fix.js` 重写 `mountMini` 后，原版 `mountMini`（约 1.4KB）仍在主脚本里作为初始实现执行一次再被覆盖。
- `wb_pro_suite.js` 中旧的 `hookExportForEvidence` 包装 `__loopApi.exportForAi` 已被后来直接包装 `nativeHost.writeFile` 的方案取代（旧函数在重写时已被移除，注意保持单一路径）。

## 5. 构建与发布

```bash
cd tools
python -I build.py
```

自动执行：模块语法与非空检查（<1000 字节判失败）→ 完整拼接脚本 `node --check` → `csc.exe` 编译 → `smoke_gate.py` 真实启动测试。全部通过才算成功。

版本号：改 `Program.cs` 里的 `AssemblyVersion("x.y.z.0")` 与 `version.txt`（UTF-8 BOM，`1,5,2,0` 格式）后重新 `build.py`，并同步到：
- 项目根目录 `课件工作台.exe`
- `D:\Users\zy960\Downloads\课件工作台.exe`（用户常用副本）
