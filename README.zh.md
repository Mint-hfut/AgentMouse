# AgentMouse

**让 AI 在 Windows 后台操作，你的鼠标照常使用。**

[English](README.md) · [安装](#一键安装到智能体) · [下载](https://github.com/Mint-hfut/AgentMouse/releases)

你可以继续编辑文档，同时让 Agent 在同一台 Windows 电脑上点击、滚动或填写另一个受支持的应用。AgentMouse 为 Agent 提供独立、不可见的指针，并把输入发给指定的窗口或 Chrome 标签页。

## 与常见前台式 Computer Use 的区别

| 对比项 | 同一桌面上的前台式 Computer Use | AgentMouse |
|---|---|---|
| 鼠标和键盘 | 移动系统指针，在当前获得焦点的窗口打字 | 使用独立的 Agent 指针，向指定窗口或标签页发送输入 |
| Agent 看到的画面 | 读取桌面可见画面，目标被盖住时会看到遮挡它的窗口 | 直接采集指定窗口或标签页，受支持的目标被遮挡时仍可读取 |
| 用户同时能做什么 | 和 Agent 共用桌面的鼠标与键盘输入通道 | 继续在自己的前台窗口中使用鼠标和键盘 |

Windows 的 `SendInput` 等接口使用系统鼠标和键盘输入流。AgentMouse 通过窗口消息操作受支持的桌面应用，通过 Chrome 调试接口操作已配对的标签页，并沿用现有浏览器资料。Codex 邮箱验收记录了后台操作过程中前台窗口和键盘焦点保持不变。[Windows 输入接口](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput) · [Codex 邮箱验收](docs/test-results/codex-background-mail-2026-11-16.json) · [兼容性与实测记录](docs/compatibility.md)

右下角的迷你状态窗显示 Agent 是否可以发送输入。点击 **终止** 即可取消操作、释放按键并关闭控制器。

AgentMouse 通过 MCP 和 Agent Skills 接入 **Claude Code、Codex、ZCode、WorkBuddy、DSH**。当前 `main` 源码版本为 `0.8.0-beta.4`，Windows 安装包见 [Releases](https://github.com/Mint-hfut/AgentMouse/releases)。

[代码签名政策](docs/code-signing-policy.md) · [隐私说明](docs/privacy-policy.md)。当前发行文件尚未签名。

## 两个独立版本

| 版本 | 内容 | Python / Windows-MCP | MCP |
|---|---|---|---|
| **AgentMouse Core** | 后台指针、截图、本地文字识别、输入与窗口保护 | 不包含，也不需要 | `pointer_*` |
| **AgentMouse Full** | Core + Windows-MCP 系统工具、目标控件与融合适配层 | Full 发行 ZIP 自带 Python 和依赖 | `App`、`FindText`、`Batch`、`Snapshot` 等 |

Core 可单独运行和构建，Full 通过适配层复用 Core。[模块设计与上游贡献](docs/architecture.md)

## Windows-MCP 融合模式

- `App` 可查找正在运行的应用，在后台启动受支持的应用，也可恢复受支持的最小化或托盘窗口。启动或恢复后，通过 `Snapshot` 或 `FindText` 重新观察目标。
- `FindText` 使用 Windows 已安装的 OCR 语言识别原生窗口中的文字，直接返回文字、屏幕坐标和观察编号，无需传回截图。传入 `scroll_loc` 可在滚动列表中查找。
- `Batch` 可对同一目标连续执行最多 30 步操作，包括点击、移动、拖动、滚动、打字、快捷键和等待。设置 `screenshot_after=True` 可获取最后一张截图和新的观察编号。继续操作前请核对应用状态。
- `Type` 和 `Shortcut` 可向指定原生窗口或已连接的浏览器标签页发送文字和快捷键。原生文字输入验证同时检查局部图像变化与 OCR 匹配结果。

[当前工具用法](skills/agentmouse/SKILL.md) · [融合模式配置](docs/fusion.md)

## 一键安装到智能体

需要 Windows x64、**Node.js 18+ x64（含 npm）** 和 .NET Framework。原生被遮挡窗口采集要求 Windows 10 1903+。

从 [Releases](https://github.com/Mint-hfut/AgentMouse/releases) 下载 Core 或 Full 的 ZIP，解压后双击 **`install.cmd`**，选择要接入的智能体。如需从 `main` 安装，在 PowerShell 中运行以下命令。

```powershell
git clone https://github.com/Mint-hfut/AgentMouse.git
cd AgentMouse
$env:AGENTMOUSE_GCC = ./scripts/get-guard-compiler.ps1
.\install.cmd
```

源码安装使用锁定的 Node 依赖并禁用生命周期脚本。C# 控制器由 Windows 自带的 .NET Framework 编译器构建，原生保护库需要 x64 MinGW 工具链，可用下方脚本下载并校验。完整 ZIP 已包含编译后的程序。从源码开发 Full 时需要 uv，发布的 Full 已包含 Python。Codex 原生插件安装需要 Codex CLI；ZCode 自动查找标准目录或 PATH 中的客户端插件 CLI。

```powershell
.\install.cmd --engine fusion --agent codex,zcode
.\install.cmd --agent all
.\install.cmd --agent dsh --profile web
.\install.cmd --agent codex --mode mcp
.\install.cmd --agent codex --browser none
```

Codex、ZCode 默认安装**原生插件**，安装器查询其已安装列表确认启用；另外三种目前增加 **MCP＋技能**，不会因此出现插件卡片。`--mode mcp` 明确选择仅 MCP，`--browser none` 跳过浏览器文件准备。

安装后刷新或重启智能体，原生插件名称是 **`agentmouse@agentmouse`**。

### 连接你当前的 Chrome

安装器会准备配对的扩展目录并打印路径，通常为 `~/.agentmouse/browser/extension`。**不会自动修改 Chrome 设置、用户资料或企业策略。**

1. 你在 Chrome 中打开 `chrome://extensions`，自行开启开发者模式，选择“加载已解压的扩展程序”。
2. 选安装器打印的**生成目录**，不要选仓库里尚未配对的源码目录。
3. 查看并授予调试权限，用于读取页面画面和执行鼠标手势。正常使用无需开放调试端口、换浏览器资料目录或关闭 GPU。
4. 授权当前操作任务后，Agent 可通过 Full `pointer_open(allow_input=true)` 或 Core `pointer_open(allowInput=true)` 自行启用。右下角迷你窗显示状态，并提供“终止”按钮。网页任务选择窗口列表里的 **`browser:`** 标签页。

若企业策略阻止加载，应联系管理员，软件不会绕过策略。也可单独运行：

```powershell
node agentmouse.mjs browser-setup
node agentmouse.mjs browser-status
node agentmouse.mjs browser-stop
```

控制器目前为中文界面；Chrome 可能显示标准调试提示。当前一次只使用一个配对的浏览器资料和一个控制 Agent。

## Core 输入与采集工具

下表列出 Core 的 MCP 工具。Core 也可将网页输入发送到已配对的 `browser:` 标签页。

| MCP 工具 | 功能 |
|---|---|
| `pointer_open` | 打开本地控制器，新实例默认暂停 |
| `pointer_status` | 查看控制器能力、配对和浏览器连接状态 |
| `pointer_list_windows` | 窗口身份、可见性、坐标、前后台、层级及浏览器标签页 |
| `pointer_list_apps` | 按名称查询已运行进程，包括隐藏、托盘中的应用 |
| `pointer_inspect_window` | 只读获取指定窗口的控件名称、类型及坐标 |
| `pointer_observe` | 采集桌面、原生窗口或浏览器视口画面。原生截图支持 JPEG、PNG、尺寸限制和区域裁剪。 |
| `pointer_read_text` | 识别原生窗口文字，返回文字、坐标和观察编号 |
| `pointer_scroll_find` | 滚动原生窗口并用本地文字识别查找目标 |
| `pointer_move` | 更新 Agent 坐标，带匹配的观察编号时可在目标上移动或悬停 |
| `pointer_click` | 支持左键、右键、中键和侧键，最多三击，也可长按或附加虚拟修饰键 |
| `pointer_drag` | 按下、沿可选 `path` 路径移动、释放，可控制时长 |
| `pointer_scroll` | 在受支持的原生窗口和浏览器标签页内发送垂直或水平滚轮输入 |
| `pointer_type` | 向指定窗口或标签页输入 Unicode 文本 |
| `pointer_key` | 向指定窗口或标签页发送按键和快捷键 |
| `pointer_pause` | 暂停输入并释放按键和采集资源 |

没有长期绑定某个目标。每次点击、拖动、滚动都必须明确提供目标 `windowId` 和对应的观察编号；目标不符直接拒绝。有窗口编号时默认采集该窗口的真实画面，不会把遮挡它的前台画面裁剪后当成后台画面。桌面总览之后的动作同样需要明确目标，下一次可重新观察其他窗口。

启动应用前先用 `pointer_list_apps` 检查进程。隐藏、最小化和托盘中的应用可能仍会出现在进程列表中。对受支持的窗口，可先用 Full 的 `App` 恢复，再获取画面。`pointer_inspect_window` 通过 .NET UI Automation 读取应用公开的控件。

原生窗口截图在隔离进程中完成。操作回执出现警告或图像没有变化时，请先重新观察目标，确认应用实际状态再决定是否重试。

**以返回的坐标空间为准：** 原生图像用屏幕物理像素；浏览器图像用视口 CSS 像素。两者都返回原点和缩放：

```text
x = screenshot.x + imageX * screenshot.scaleX
y = screenshot.y + imageY * screenshot.scaleY
```

Core 默认在指针操作后消耗观察编号。传入 `keepObservation=true` 可在同一目标复用，期限和次数以返回的 `validForMs` 和 `maxUses` 为准。目标或布局变化时应重新观察。`inputDelivered` 表示输入已送达，实际结果仍需在应用中确认。

### 为什么不直接向后台 Chrome 发系统鼠标消息？

Chrome 在部分鼠标按下处理中会主动置前并激活窗口。普通网页优先使用 Browser Bridge，直接向页面发送鼠标输入。原生路径使用目标 UI 线程的激活保护与虚拟指针查询，按实际能力验证。已通过的内嵌邮箱窗口采用该原生路径。

通用 Windows 消息的兼容性取决于应用。托盘恢复需要可验证的应用自有入口。系统隐藏的窗口和跨应用系统拖放尚未通过验证。

## 测试到了什么程度

`0.8.0-beta.4` 已通过本地 Windows 构建、`npm test`、状态测试和 10 项 Fusion Python 单元测试。额外的原生路由测试被窗口层级保护拦截。首次 GitHub Actions 运行未通过中文 OCR 检查。自测已改为按 Windows 当前选用的 OCR 语言选取样例。[首次 GitHub Actions 记录](https://github.com/Mint-hfut/AgentMouse/actions/runs/47821336586)

2026 年 11 月 16 日，Codex 使用已安装的 `0.7.0-beta.19` Full 插件，在后台恢复微信、打开关联邮箱并读取收件箱首封邮件。恢复和三次点击均保留前台窗口与键盘焦点，Agent 指针保持不可见，用户随后确认两个应用均可手动点击。更早的 beta.17 验证了 Qt 按钮事件和滚动。[Codex 邮箱验收](docs/test-results/codex-background-mail-2026-11-16.json) · [Qt 窗口测试](docs/test-results/codex-owned-fixture-2026-11-06.json) · [融合桌面记录](docs/test-results/fusion-desktop-2026-11-04.json)

真实扩展链路已验证本地组件：左键、右键、滚轮、滑块、带转折路径的拼图式拖动、长按、双击、顺序点选、HTML5 拖放，以及拖动中暂停后释放。断言同时检查**页面状态和截图像素**，不是只看“发送成功”。

这些是**本地交互验证，不是真实验证码服务验收**。真实站点还会检查设备、轨迹和风险信号，可能需要人完成。桌面不抢前台、客户端原生安装和无界面组件测试的证据分别记录在[验证说明](docs/compatibility.md)，失败结果也会保留。

## 配置、备份与卸载

源码仓库包含可选的[前台窗口守护脚本](https://github.com/Mint-hfut/AgentMouse/blob/main/scripts/background-watchdog.ps1)。脚本运行时可能调整受监控应用的窗口顺序和前台焦点。可用 `-DryRun` 预览其行为。

运行目录位于 `%LOCALAPPDATA%\AgentMouse`，融合模式使用 `-fusion` 后缀。原生插件升级复用已注册的自有 marketplace 路径，宿主按插件版本缓存载荷。Windows 打包应用路径会解析为可供其他进程访问的物理路径。浏览器配对目录 `~/.agentmouse/browser` 使用每用户密钥和仅监听本机的认证服务，密钥及私人浏览器资料不进仓库。

安装保留其他配置并备份到运行目录 `backups/`。MCP 模式配置：Claude `~/.claude.json`、Codex `~/.codex/config.toml`、ZCode `~/.zcode/cli/config.json`、WorkBuddy `~/.workbuddy/mcp.json`、DSH `~/.dsh/profiles/<profile>/cordis.patch.yml`。原生升级只迁移 AgentMouse 自己的市场来源；原生命令失败明确报告可能完成的部分，仅 MCP 设置写入支持回滚。

`npm ci --ignore-scripts` 后可用 `--dry-run` 预览；`--home` 用于隔离测试目录，`--install-dir` 指定运行目录。避免同时保留独立 MCP 和原生插件中的同一服务。卸载原生插件用宿主插件管理器；先停止桥接并移除 Chrome 扩展，再删除运行与配对目录。整体恢复备份会撤销备份之后的其他编辑。

## 构建与验证

```powershell
npm ci --ignore-scripts
$env:AGENTMOUSE_GCC = ./scripts/get-guard-compiler.ps1
npm run build
npm test
npm run test:state
node scripts/test-clients.mjs
```

构建与非交互检查不执行桌面输入。`test-clients` 检查已安装 Codex/ZCode 缓存和实际 MCP/SDK 状态链路，不冒充插件管理页视觉验收。CI 在 Node 18/24 跑安装和协议检查，并用固定版本 Chrome for Testing 跑真实扩展无界面组件测试，后者不等同于桌面验收。

`scripts/build-release.ps1` 构建完整 ZIP 与 SHA-256，`scripts/test-release.ps1` 验证解压安装。详见[接入资料](adapters/README.zh.md)和[兼容性记录](docs/compatibility.md)。

[Apache-2.0](LICENSE)。与上述智能体或浏览器产品无隶属关系。
