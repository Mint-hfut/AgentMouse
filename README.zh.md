# AgentMouse

[English](README.md)

**AgentMouse** 是面向 AI Agent（ZCode、Codex、Claude Code、WorkBuddy、DSH）的 **真后台零干扰电脑操作 MCP 服务**。

**让 AI 在 Windows 后台操作，你的鼠标照常使用。** 前台式 Computer Use 共用桌面的系统指针和输入焦点。AgentMouse 使用独立、不可见的 Agent 指针，读取指定窗口或标签页的画面，并把输入发给该目标。你可以继续使用自己的前台窗口。[兼容性与实测记录](docs/compatibility.md)

---

## 核心特性

- **单一统一纯 Node MCP（20 个工具，零 Python 依赖）**
  不再区分 Core / Full 或安装 Python / `uv`；直接以 `Node.js 18+` 驱动 Windows 原生后台控制器与 Chrome 扩展桥接。
- **真正零干扰、零闪屏后台操控**
  - **底层 `win32u` 激活防护（`ActivationGuard`）**：拦截 `NtUserSetForegroundWindow`、`NtUserSetWindowPos`、`NtUserShowWindow` 等系统调用，覆盖完整进程树与弹窗子窗口，防止 Qt/Electron/Chromium 程序自行抢前台，并让被遮挡的微信内置浏览器 / Chromium 页面在后台持续正常渲染。
  - **无闪屏后台启动 & 托盘还原（`pointer_app`）**：支持 `mode="launch"` / `mode="show"`，后台拉起 QQ、VSCode、pdfcraft、Chrome 或从系统托盘静默恢复微信，不抢前台、不闪屏。
  - **内置事件驱动后台哨兵 + 可选独立兜底脚本**：内置 `SetWinEventHook` 哨兵实时监测意外抢前台子窗口并瞬时压回 `HWND_BOTTOM`（尊重用户真实点击 / `Alt+Tab` 切窗），同时提供 [scripts/background-watchdog.ps1](scripts/background-watchdog.ps1) 作为可选进程外保险。
- **高吞吐、低 Token 执行**
  - **`pointer_batch` 多步连招**：1 次工具调用连续执行 1–30 步点击、拖拽、滚动、输入、快捷键与等待，仅在末尾返回 1 张验证图。
  - **本地零 Token OCR**：`pointer_read_text`、`pointer_scroll_find`、`pointer_wait(text=...)` 直接调用 Windows 本地 OCR 返回精确屏幕坐标与可用 `observationId`，省去 ~95% 图像 Token。
  - **局部像素 Diff + OCR 自动验证**：`pointer_click` / `pointer_scroll` / `pointer_type` / `pointer_key` 默认开启快速局部变化核验，实时识别“焦点未落入输入框”等假成功情况。
  - **可选 UI 控件编号定位**：`pointer_observe(useUiTree=true)` 为标准桌面应用附加只读 UIA 控件编号 `label`，支持直接按 `label` 点击与批量填表。
- **Chrome 后台扩展桥接（`browser:<tabId>`）**
  通过内置 Manifest V3 扩展直连 Chrome Debugger，支持**后台操作非当前激活标签页、甚至已最小化的 Chrome 窗口**，完全不切换你正在浏览的标签页。

---

## 环境要求

- **操作系统**：Windows 10 1903+ / Windows 11（x64）
- **运行时**：Node.js **18+ x64**（Windows 自带 .NET Framework，**无需安装 Python 或 `uv`**）

---

## 快速安装

### 1. 安装到 AI Agent（ZCode / Codex / Claude Code / WorkBuddy / DSH）

**方式 A：发行版 ZIP（推荐）**
从 [Releases](https://github.com/Mint-hfut/AgentMouse/releases) 下载已发布的版本，解压后双击 **`install.cmd`**。如需使用 `0.8.0-beta.5` 的统一 Node MCP，请按下方步骤从当前源码构建。

**方式 B：源码一键安装**
```powershell
npm ci --omit=dev --ignore-scripts
$env:AGENTMOUSE_GCC = ./scripts/get-guard-compiler.ps1
.\install.cmd --agent zcode,codex
```
支持参数：`--agent claude-code|codex|zcode|workbuddy|dsh|all`、`--mode auto|mcp`、`--chrome-guide`、`--dry-run`。

安装完成后重启或刷新对应 Agent 即可生效。

---

### 2. 一键引导安装 Chrome 后台扩展（可选，强烈推荐用于网页自动化）

> **为什么需要 Chrome 扩展？**
> 不装扩展也能以 Windows 后台窗口模式操作当前显示的 Chrome 窗口；**装上扩展后**，AI 可以在**不切换你当前正在看的标签页**的情况下，直接后台截图与操控 Chrome 里其他非激活标签页，甚至最小化的 Chrome 窗口。

安装器已自动生成并配对好本地扩展目录（`%USERPROFILE%\.agentmouse\browser\extension`）。只需执行以下任一方式（约 5 秒，一次性完成）：

- **双击根目录下的 [`install-chrome-extension.cmd`](install-chrome-extension.cmd)**
- 或在终端运行：
  ```powershell
  node agentmouse.mjs browser-install
  # 或 npm run browser:install
  ```
- 或在主安装时直接附带 `--chrome-guide` 参数：
  ```powershell
  .\install.cmd --agent zcode --chrome-guide
  ```

引导脚本会自动完成：
1. 生成/更新本地扩展与随机 Token 配对并启动桥接服务；
2. **自动将扩展目录路径复制到剪贴板**；
3. **自动打开 Chrome/Edge 的 `chrome://extensions` 页面**并弹出资源管理器定位目录；
4. 你只需点右上角 **开发者模式** → 点 **加载已解压的扩展程序** → `Ctrl+V` 粘贴回车选择文件夹，终端会在 1 秒内自动检测到连入并提示成功！

检查扩展连接状态：
```powershell
node agentmouse.mjs browser-status
```

---

## 20 个统一 MCP 工具一览

| 分类 | 工具 | 说明 |
|---|---|---|
| **生命周期与发现** | `pointer_open` | 启动并授权本地后台控制器（`allowInput=true`） |
| | `pointer_status` | 查看授权状态、防抢前台能力、哨兵拦截次数与 Chrome 扩展状态 |
| | `pointer_pause` | 立即暂停输入并释放所有虚拟按键/捕获 |
| | `pointer_app` | 窗口列表（`list`）、进程/托盘搜索（`find`）、后台还原隐藏窗口（`show`）、无闪屏后台启动（`launch`） |
| | `pointer_list_windows` | 列出全部原生窗口 + 已连入的 `browser:<tabId>` 标签页 |
| | `pointer_list_apps` | 按名称/别名（如 `微信`）查找运行中及托盘进程 |
| | `pointer_inspect_window` | 只读抓取非隔离原生窗口的 UIAutomation 控件树 |
| **观察与零 Token OCR** | `pointer_observe` | 后台窗口/标签页截图（支持 `jpeg`/`region`/`ocr`/`useUiTree=true` 编号控件） |
| | `pointer_read_text` | 本地 Windows OCR（零图像 Token，直接返回屏幕坐标与 `observationId`） |
| | `pointer_scroll_find` | 后台滚动列表 + 本地 OCR 连续查找目标文字（一次调用完成） |
| | `pointer_wait` | 定时等待 `durationMs`，或轮询等待 OCR 文字出现（`text_visible`）/ UIA 控件就绪 |
| **后台指针与键盘** | `pointer_click` | 后台单击/双击/三击/长按（左/右/中/侧键，支持 `label`、虚拟修饰键、拟人化、默认 `keepObservation=true` 与 `verify=true`） |
| | `pointer_move` | 后台悬停/轨迹移动（支持 `path`、`durationMs`、`label`） |
| | `pointer_drag` | 窗口内后台拖拽（滑块/选区/滚动条，支持 `path` 与 `humanize=true`） |
| | `pointer_scroll` | 后台纵向/横向滚轮（默认 `keepObservation=true` 与 `verify=true`） |
| | `pointer_type` | 后台输入中英文/Emoji，可选先点击 `(x,y)`/`label`、`clear=true`、`pressEnter=true`，默认局部 Diff + OCR 核验 |
| | `pointer_key` | 后台发送单键或组合快捷键序列（`Enter`、`ctrl+a`、`ctrl+Enter` 等） |
| **高吞吐编排** | `pointer_batch` | 1 次调用连续执行 1–30 步混合操作，可选 `screenshotAfter=true` 仅在末尾返 1 张验证图 |
| | `pointer_multi_select` | 虚拟 `Ctrl+Click` 连续多选 1–20 个坐标或控件 `label` |
| | `pointer_multi_edit` | 顺序填写 1–20 个表单字段（支持 `clear` / `pressEnter`） |

完整 Agent 调用规范见 [skills/agentmouse/SKILL.md](skills/agentmouse/SKILL.md)。

---

## 可选独立兜底脚本

AgentMouse 已内置事件驱动的 `SetWinEventHook` 后台哨兵（零轮询开销）。如果你希望在进程外再额外加一层保险，可按需运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\background-watchdog.ps1 -KeepProcess ZCode
```

- 仅当受监视程序在**无用户点击 / `Alt+Tab` / `Win+Tab`** 情况下擅自抢前台时才将其压回 `HWND_BOTTOM` 并恢复原前台窗口；
- 用户主动切到该程序时会自动放行；加 `-DryRun` 可只观察不干预。

---

## 本地构建与测试

```powershell
# 编译原生保护库（需 MinGW x64）与 C# 控制器
$env:AGENTMOUSE_GCC = ./scripts/get-guard-compiler.ps1
npm run build

# 运行全套 JS / MCP / SDK / 安装器 / 浏览器桥接测试
npm test

# 运行原生 C# 状态、消息、迷你控制器测试
npm run test:state
npm run test:native:failures
npm run test:ui
```

---

## 架构与文档

- 架构设计：[docs/architecture.md](docs/architecture.md)
- 兼容性说明：[docs/compatibility.md](docs/compatibility.md)
- 隐私策略：[docs/privacy-policy.md](docs/privacy-policy.md)
- 第三方声明：[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

## License

[Apache-2.0](LICENSE)
