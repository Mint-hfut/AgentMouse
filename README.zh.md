# AgentMouse

[English](README.md)

**给 AI 配一套独立的“后台隐形键鼠”——你继续在前台写代码、看文档、开会，AI 同时在后台帮你操作电脑和浏览器，全程互不干扰。**

支持 **ZCode、Codex、Claude Code、WorkBuddy、DSH** 等主流 AI Agent（基于标准 MCP 协议）。

---

## 为什么选择 AgentMouse？（对比普通 Computer Use）

普通 Computer Use 方案（基于 `SendInput` / PyAutoGUI / 全局截屏）的最大痛点是**“AI 干活时，人只能干坐着看屏幕”**——鼠标被抢走、窗口不断弹到最前面、你正在打的字被打断、剪贴板被覆盖。

**AgentMouse 从底层彻底解决了这个问题：**

| 对比维度 | 普通 Computer Use 竞品 | AgentMouse |
|---|---|---|
| **真实鼠标光标** | 直接接管并移动物理鼠标，人一动鼠标 AI 就点歪 | **完全不动你的真实鼠标**，AI 使用独立后台隐形指针 |
| **前台窗口归属** | 必须把目标软件置前到屏幕最上面，强行打断当前工作 | **全程后台操作被遮挡窗口**，内置底层激活防护，防止微信/QQ/Electron/Chrome 抢前台或闪屏 |
| **后台启动与托盘恢复** | 调用系统启动命令直接把软件弹到脸前 | **无闪屏后台启动**（QQ/VSCode/pdfcraft/Chrome）与**静默托盘恢复**（微信等） |
| **键盘输入与剪贴板** | 全局按键/剪贴板粘贴，容易把字打进你的文档并覆盖剪贴板 | **定向后台输入中英文/Emoji 与虚拟快捷键**，不抢键盘焦点、不碰系统剪贴板 |
| **Chrome 多标签页** | 只能操作当前显示的网页，必须切换标签页打断你浏览 | 配合内置 Chrome 扩展，直接后台操作**非当前激活标签页**甚至**已最小化的 Chrome** |
| **速度与 Token 消耗** | 每点一次就截一张全屏大图，慢且费 Token | **本地零 Token OCR** 定位 + **单次 `pointer_batch` 连招（1–30 步）** + 局部像素变化自动核验 |

---

## 核心能力

- **真后台窗口操控（不抢鼠标、不抢前台、不闪屏）**
  - **独立窗口采集**：通过 Windows Graphics Capture 直接抓取指定后台窗口画面，即使该窗口完全被你的 IDE / 浏览器遮挡也能清晰识别。
  - **底层 `win32u` 激活防护**：覆盖完整进程树（主窗口 + 内部弹窗/子窗口），拦截 Qt/Electron/Chromium 自行调用的 `SetForegroundWindow`、`SetWindowPos`、`ShowWindow`，同时保证微信内置浏览器等 Chromium 窗口在被遮挡状态下持续正常渲染不白屏。
  - **内置事件驱动哨兵**：零轮询监听窗口前台事件，若出现极端弹窗抢前台会瞬时压回 `HWND_BOTTOM` 并归还焦点；同时精准识别用户的真实点击与 `Alt+Tab`，绝不干涉你的正常切窗。
- **高效率、低 Token 工作流**
  - **`pointer_batch` 批量连招**：1 次工具调用连续完成多步点击、拖拽、滚动、打字、快捷键与等待，仅在末尾返回 1 张最终核验图。
  - **本地零 Token OCR**：`pointer_read_text`、`pointer_scroll_find`、`pointer_wait(text=...)` 直接调用本地 Windows OCR 返回精确物理坐标，省去 ~95% 图像 Token。
  - **点击/打字自动核验**：默认开启局部像素 Diff + OCR 文字复核，立刻发现“没点进输入框”等假成功，告别盲目乱点。
  - **可选 UI 控件编号**：对标准桌面应用支持 `pointer_observe(useUiTree=true)` 只读提取控件树，直接按 `label` 编号点击或批量填表。
- **Chrome 后台扩展桥接（`browser:<tabId>`）**
  - 通过 Manifest V3 扩展直连页面底层，即使你正在 Chrome 第 1 个标签页查资料/看视频，AI 也能在后台默默操作第 5 个标签页，连标签页都不会切。

---

## 环境要求

- Windows 10 1903+ / Windows 11（x64）
- Node.js **18+ x64**（零额外环境依赖，无需配置 Python）

---

## 快速安装

### 1. 一键接入你的 AI Agent

**方式 A：下载发行版 ZIP（推荐）**
从 [Releases](https://github.com/Mint-hfut/AgentMouse/releases) 下载 `AgentMouse-<version>-windows-x64.zip`，解压后双击 **`install.cmd`**，按提示勾选要接入的 Agent（支持 ZCode、Codex、Claude Code、WorkBuddy、DSH）。

**方式 B：源码安装**
```powershell
npm ci --omit=dev --ignore-scripts
.\install.cmd --agent zcode,codex
```
常用参数：`--agent claude-code|codex|zcode|workbuddy|dsh|all`、`--mode auto|mcp`、`--chrome-guide`、`--dry-run`。

安装后重启或刷新对应 Agent 即可直接使用。

---

### 2. 5 秒引导安装 Chrome 后台扩展（可选，网页自动化强烈推荐）

> 不装扩展也能在后台操作 Chrome 当前显示的标签页；**装上扩展后**，可解锁**后台操作非当前激活标签页**与**最小化 Chrome 窗口操作**，彻底不打断你在浏览器里的阅读。

只需执行以下任一操作（一次性完成）：
- **双击根目录下的 [`install-chrome-extension.cmd`](install-chrome-extension.cmd)**
- 或运行命令：
  ```powershell
  node agentmouse.mjs browser-install
  # 或 npm run browser:install
  ```
- 或在安装主程序时直接带上 `--chrome-guide`：
  ```powershell
  .\install.cmd --agent zcode --chrome-guide
  ```

引导脚本会自动完成配对、**复制扩展目录路径到剪贴板**、**自动打开浏览器的 `chrome://extensions` 页面**并定位文件夹。你只需：
1. 打开右上角 **开发者模式**
2. 点击左上角 **加载已解压的扩展程序**
3. 在弹出的路径栏按 `Ctrl+V` 粘贴回车并选择文件夹 —— 终端会在 1 秒内自动提示连接成功。

查看连接状态：
```powershell
node agentmouse.mjs browser-status
```

---

## MCP 工具列表（20 个）

| 分类 | 工具 | 说明 |
|---|---|---|
| **控制与发现** | `pointer_open` | 启动并授权本地后台控制器（`allowInput=true`） |
| | `pointer_status` | 查看运行/授权状态、后台哨兵状态与 Chrome 扩展连接状态 |
| | `pointer_pause` | 立即暂停输入并释放所有虚拟按键与捕获 |
| | `pointer_app` | 列出窗口（`list`）、查托盘/后台进程（`find`）、静默还原隐藏窗口（`show`）、无闪屏后台启动（`launch`） |
| | `pointer_list_windows` | 列出所有原生窗口与已连入的 `browser:<tabId>` 标签页 |
| | `pointer_list_apps` | 按名称/别名（如 `微信`）查找运行中及托盘进程 |
| | `pointer_inspect_window` | 只读读取非隔离窗口的 UIAutomation 控件树 |
| **视觉与零 Token OCR** | `pointer_observe` | 后台窗口/标签页截图（支持 `jpeg`、`region` 裁剪、`ocr`、`useUiTree=true` 控件编号） |
| | `pointer_read_text` | 本地 Windows OCR（零图像 Token，直接返回屏幕坐标与 `observationId`） |
| | `pointer_scroll_find` | 后台滚动列表 + 本地 OCR 连续查找目标文字（一次调用完成） |
| | `pointer_wait` | 定时等待 `durationMs`，或轮询等待 OCR 文字出现（`text_visible`）/ 控件就绪 |
| **后台键鼠输入** | `pointer_click` | 后台单击/双击/三击/长按（左/右/中/侧键，支持 `label`、虚拟修饰键、拟人化与自动核验） |
| | `pointer_move` | 后台悬停与轨迹移动（支持 `path`、`durationMs`、`label`） |
| | `pointer_drag` | 窗口内后台拖拽（滑块/选区/滚动条，支持 `path` 与 `humanize=true`） |
| | `pointer_scroll` | 后台纵向/横向滚轮（默认复用观测与自动核验） |
| | `pointer_type` | 后台输入中英文/Emoji，可选先点 `(x,y)`/`label`、`clear=true`、`pressEnter=true`，默认局部 Diff + OCR 核验 |
| | `pointer_key` | 后台发送按键或虚拟组合快捷键（`Enter`、`ctrl+a`、`ctrl+Enter` 等） |
| **高速批量编排** | `pointer_batch` | 1 次调用连续执行 1–30 步混合动作，可选 `screenshotAfter=true` 仅在末尾返 1 张图 |
| | `pointer_multi_select` | 虚拟 `Ctrl+Click` 连续多选 1–20 个目标坐标或控件 `label` |
| | `pointer_multi_edit` | 顺序填写 1–20 个输入框（支持清空与回车提交） |

详细 Agent 协作规范见 [skills/agentmouse/SKILL.md](skills/agentmouse/SKILL.md)。

---

## 可选进程外兜底脚本

AgentMouse 已内置事件驱动的后台防置前哨兵；如需在进程外再加一层保险，可按需运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\background-watchdog.ps1 -KeepProcess ZCode
```

仅在受监视程序未经用户点击 / `Alt+Tab` 擅自抢前台时将其压回后台并恢复原焦点（加 `-DryRun` 仅日志观察）。

---

## 源码构建与测试

```powershell
$env:AGENTMOUSE_GCC = ./scripts/get-guard-compiler.ps1
npm run build
npm test
npm run test:state
npm run test:native:failures
npm run test:ui
```

---

## 相关文档

- 架构说明：[docs/architecture.md](docs/architecture.md)
- 兼容性说明：[docs/compatibility.md](docs/compatibility.md)
- 隐私策略：[docs/privacy-policy.md](docs/privacy-policy.md)
- 第三方许可声明：[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

## License

[Apache-2.0](LICENSE)
