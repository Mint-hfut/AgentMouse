# 0.8.3

稳定性与防干扰修复：根治后台虚拟机/SDL 全局键盘劫持、消除误报 `foreground_interference` 并加固 MCP 长连接。

- **彻底防止后台程序劫持宿主机 `Esc` / `Ctrl` 键**：
  - Guard DLL（`native/virtual-pointer.h`）拦截后台目标进程在保护期间安装全局 `WH_KEYBOARD_LL` / `WH_MOUSE_LL` 钩子，防止 QEMU / SDL2 / 远程桌面 / 游戏在收到后台虚拟激活后持续吞掉宿主机全局快捷键；
  - `GuardSession` 结束（暂停、切目标、空闲或关闭）时对称补发 `WM_KILLFOCUS` 与 `WM_ACTIVATE(WA_INACTIVE)`，不遗留虚假激活态；
  - `native/activation-guard.c` 的 `active()` 改为无条件校验真实前台窗口/线程/进程，避免同进程多窗口下误覆盖用户前台的 `Ctrl` 与焦点；
  - `InputTracker` 改由 RawInput 跟踪按键按下状态，不再调用 `GetAsyncKeyState(0x08..0xDF)` 消费其他应用的按键锁存位。
- **修复后台长输入误报 `foreground_interference`**：当真实前台窗口未变化且后台目标仅层级越界（`above=True`）时，无论用户是否在别处移动鼠标/打字，均自动清除意外 TopMost 并静默压回前景下方；用户主动切换无关前景窗口时自动更新比对基准。
- **加固 `mcp-server.mjs` 长连接与诊断**：持久命名管道 `PipeConnection` 全程挂接错误监听与幂等状态管理；stdout 大图响应采用背压安全写入（`drain`）；新增 `uncaughtException` / `unhandledRejection` 防护与 `%USERPROFILE%\.agentmouse\mcp-server.log` 诊断日志落盘。

# 0.8.2

维护更新：补齐 Claude 桌面版全形态原生插件、DSH 原生插件包与 Windows `.cmd` 健壮性修复。

- **Claude 桌面版全形态原生支持**：
  - 自动发现 Claude 桌面版内置 `claude.exe`，通过 `claude plugin marketplace add` / `install` 注册为 Claude Code 原生插件（并清理 `~/.claude.json` 重复项避免冲突）；
  - 自动写入 Claude 桌面版 `Settings -> Customize -> Plugins`（`cowork_plugins` + `cowork_settings.json`）与 `Settings -> Developer` 本地 MCP（`claude_desktop_config.json`，兼容标准与 `Claude-3p` 路径）；
  - 卸载器 `uninstall.cmd` 完整对称清理以上三处插件与配置。
- **DSH 原生插件包支持（`@local/agentmouse`）**：安装器自动生成含图标和中英文元信息的标准 DSH Bundle，并通过 `dsh plugin add` 正式注册到插件列表显示卡片（同时支持 `uninstall.cmd` 对称卸载）。
- **Windows `.cmd` 入口修复**：统一 `install.cmd`、`uninstall.cmd`、`install-chrome-extension.cmd` 为标准 Windows `CRLF` 换行与 UTF-8 控制台编码，并在用户直接于未解压的 ZIP 窗口中双击时给出明确的中文/英文解压提示。

# 0.8.1

维护更新：零后台残留、解除安装/插件目录占用、支持 Codex 桌面版直装与一键卸载。

- **新增一键卸载脚本**：提供双击即可运行的 `uninstall.cmd` 与 `uninstall.mjs`（支持交互式选择、单客户端/全量卸载与 `--dry-run` 预览），精准清理 AgentMouse 插件、MCP 配置、Skills、本地运行目录与浏览器桥接，绝不误伤其他插件或配置。
- **退出后零后台进程/服务残留**：Chrome 桥接服务 `bridge-daemon.mjs` 新增本地鉴权 `/shutdown` 与自动空闲退出机制，随 `pointer_close` 立即退出或在控制器关闭后数秒内自动结束；`AgentMouse.exe` 暂停后由 15 分钟缩短至 30 秒自动彻底退出并同步关闭后台截图子进程。
- **彻底解决文件/目录占用（`os error 32`）**：
  - Guard DLL 在注入前自动拷贝到共享目录 `%LOCALAPPDATA%\AgentMouse\guards\` 加载，不再锁死插件缓存或解压目录；
  - 所有后台启动子进程显式绑定工作目录（`cwd`），安装完成后解压目录可随时删除；
  - 插件安装遇文件占用时给出明确的客户端关闭提示。
- **Codex 桌面版直装支持**：自动探测 Windows 商店版 / 桌面版 `OpenAI.Codex` 内置的 `codex.exe`，无需额外安装 Codex CLI 即可完成原生插件安装。

# 0.8.0

AgentMouse 正式版发布：面向 AI Agent 的真后台、零干扰桌面与浏览器自动化 MCP 服务。

- **真后台不抢鼠标、不抢前台、零闪屏**：独立后台虚拟指针与键盘，底层 `win32u` 激活防护覆盖完整进程树与子窗口/弹窗，保持被遮挡的微信/QQ/Electron/Chrome 持续正常渲染；内置事件驱动后台哨兵 + 可选独立兜底脚本 `scripts/background-watchdog.ps1`。
- **无闪屏后台启动与静默托盘恢复**：`pointer_app` 支持后台启动 QQ、VSCode、pdfcraft、Chrome 等桌面程序，以及从系统托盘静默恢复微信等隐藏窗口。
- **20 个统一 MCP 工具**：提供 `pointer_batch`（1–30 步单次连招）、`pointer_read_text` / `pointer_scroll_find` / `pointer_wait`（零图像 Token 本地 Windows OCR）、`pointer_observe(useUiTree=true)` 可选控件编号、`pointer_multi_select` / `pointer_multi_edit` 以及局部像素 Diff + OCR 自动核验。
- **5 秒引导安装 Chrome 后台扩展**：新增 `install-chrome-extension.cmd` 与 `node agentmouse.mjs browser-install`，一键复制目录、打开 `chrome://extensions` 并实时检测连入，解锁非当前激活标签页与最小化 Chrome 窗口的后台操控。
- **单一轻量化 Windows x64 安装包**：统一为纯 Node.js MCP + 原生控制器（`AgentMouse-0.8.0-windows-x64.zip` + SHA-256 校验），零 Python / `uv` 依赖。

# 0.8.3

稳定性与防干扰修复：根治后台虚拟机/SDL 全局键盘劫持、消除误报 `foreground_interference` 并加固 MCP 长连接。

- **彻底防止后台程序劫持宿主机 `Esc` / `Ctrl` 键**：
  - Guard DLL（`native/virtual-pointer.h`）拦截后台目标进程在保护期间安装全局 `WH_KEYBOARD_LL` / `WH_MOUSE_LL` 钩子，防止 QEMU / SDL2 / 远程桌面 / 游戏在收到后台虚拟激活后持续吞掉宿主机全局快捷键；
  - `GuardSession` 结束（暂停、切目标、空闲或关闭）时对称补发 `WM_KILLFOCUS` 与 `WM_ACTIVATE(WA_INACTIVE)`，不遗留虚假激活态；
  - `native/activation-guard.c` 的 `active()` 改为无条件校验真实前台窗口/线程/进程，避免同进程多窗口下误覆盖用户前台的 `Ctrl` 与焦点；
  - `InputTracker` 改由 RawInput 跟踪按键按下状态，不再调用 `GetAsyncKeyState(0x08..0xDF)` 消费其他应用的按键锁存位。
- **修复后台长输入误报 `foreground_interference`**：当真实前台窗口未变化且后台目标仅层级越界（`above=True`）时，无论用户是否在别处移动鼠标/打字，均自动清除意外 TopMost 并静默压回前景下方；用户主动切换无关前景窗口时自动更新比对基准。
- **加固 `mcp-server.mjs` 长连接与诊断**：持久命名管道 `PipeConnection` 全程挂接错误监听与幂等状态管理；stdout 大图响应采用背压安全写入（`drain`）；新增 `uncaughtException` / `unhandledRejection` 防护与 `%USERPROFILE%\.agentmouse\mcp-server.log` 诊断日志落盘。

# 0.8.2

维护更新：补齐 Claude 桌面版全形态原生插件、DSH 原生插件包与 Windows `.cmd` 健壮性修复。

- **Claude 桌面版全形态原生支持**：
  - 自动发现 Claude 桌面版内置 `claude.exe`，通过 `claude plugin marketplace add` / `install` 注册为 Claude Code 原生插件（并清理 `~/.claude.json` 重复项避免冲突）；
  - 自动写入 Claude 桌面版 `Settings -> Customize -> Plugins`（`cowork_plugins` + `cowork_settings.json`）与 `Settings -> Developer` 本地 MCP（`claude_desktop_config.json`，兼容标准与 `Claude-3p` 路径）；
  - 卸载器 `uninstall.cmd` 完整对称清理以上三处插件与配置。
- **DSH 原生插件包支持（`@local/agentmouse`）**：安装器自动生成含图标和中英文元信息的标准 DSH Bundle，并通过 `dsh plugin add` 正式注册到插件列表显示卡片（同时支持 `uninstall.cmd` 对称卸载）。
- **Windows `.cmd` 入口修复**：统一 `install.cmd`、`uninstall.cmd`、`install-chrome-extension.cmd` 为标准 Windows `CRLF` 换行与 UTF-8 控制台编码，并在用户直接于未解压的 ZIP 窗口中双击时给出明确的中文/英文解压提示。

# 0.8.1

维护更新：零后台残留、解除安装/插件目录占用、支持 Codex 桌面版直装与一键卸载。

- **新增一键卸载脚本**：提供双击即可运行的 `uninstall.cmd` 与 `uninstall.mjs`（支持交互式选择、单客户端/全量卸载与 `--dry-run` 预览），精准清理 AgentMouse 插件、MCP 配置、Skills、本地运行目录与浏览器桥接，绝不误伤其他插件或配置。
- **退出后零后台进程/服务残留**：Chrome 桥接服务 `bridge-daemon.mjs` 新增本地鉴权 `/shutdown` 与自动空闲退出机制，随 `pointer_close` 立即退出或在控制器关闭后数秒内自动结束；`AgentMouse.exe` 暂停后由 15 分钟缩短至 30 秒自动彻底退出并同步关闭后台截图子进程。
- **彻底解决文件/目录占用（`os error 32`）**：
  - Guard DLL 在注入前自动拷贝到共享目录 `%LOCALAPPDATA%\AgentMouse\guards\` 加载，不再锁死插件缓存或解压目录；
  - 所有后台启动子进程显式绑定工作目录（`cwd`），安装完成后解压目录可随时删除；
  - 插件安装遇文件占用时给出明确的客户端关闭提示。
- **Codex 桌面版直装支持**：自动探测 Windows 商店版 / 桌面版 `OpenAI.Codex` 内置的 `codex.exe`，无需额外安装 Codex CLI 即可完成原生插件安装。

# 0.8.0-beta.4

- 增加 Windows 本地 OCR、滚动查找和坐标返回，支持原生窗口的 JPEG、PNG、缩放和区域截图。
- Full 新增 `Batch`，可在同一窗口连续执行点击、拖动、滚动、打字、快捷键和等待。`App` 可在后台启动或恢复受支持的应用。
- Core 与 Full 均支持后台文字输入和快捷键。原生文字输入可用局部画面变化与 OCR 匹配校验结果。
- 提供 Windows x64 的 Core 和 Full 安装 ZIP。Full 自带隔离的 Python 运行环境。两版均提供 SHA-256 校验文件。
- 本地原生路由测试触发了窗口层级保护。微信与邮箱的端到端验收记录对应 `0.7.0-beta.19`。

# 0.7.0-beta.19

- 发布迷你状态窗与不可见 Agent 指针的最终构建。
- 使用新的插件版本缓存完成已有 beta.18 的升级，避免 Windows 正在使用的目录阻止安装。
- 2026-11-16，已安装 Full 插件通过真实 Codex 完成微信后台恢复、关联邮箱打开和首封邮件读取。三次点击的前台、键盘焦点与释放回执正常，用户确认真实鼠标在两边均正常。[脱敏验收](test-results/codex-background-mail-2026-11-16.json)

# 0.7.0-beta.18

- 用右下角迷你状态窗替换完整控制面板，保留操作状态与手动终止按钮。
- 移除 Agent 箭头绘制层，Agent 坐标保持独立且不可见。
- 终止按钮和系统关闭按钮均通过取消与释放流程退出控制器。
- 自建窗口验证了位置、非激活启动、150% 布局，以及按住期间终止后的实际释放。`npm run test:ui` 可复现。

# 0.7.0-beta.17

- 记录通知图标单独协商的协议版本，并在删除后清理回调元数据。原生协议回归与 Qt 托盘恢复通过。
- 真实 Codex 通过已安装 Full 插件完成自建 Qt 窗口按钮与滚动测试，业务状态、新图像和保护回执均通过。[当前版本验收](test-results/codex-owned-fixture-2026-11-06.json)
- 重放注册遇到已有图标时仍使用应用声明的协议，原始字段与实际协议不一致的应用需要进一步验证。
- 完整邮件验收记录属于 beta.15，beta.16 的复测遇到应用退出登录。beta.17 的完整邮件链路待登录态恢复后验证。

# 0.7.0-beta.16

- 保护租约加入随机标识，避免超时后的旧清理影响后续操作。
- 状态、路由、延迟释放失败回归与 Core/Full 分发检查通过。
- 已安装到 Codex。后台提示点击回执通过，完整邮件复测因账号退出登录暂停。成功的邮件链路记录属于 beta.15。

# 0.7.0-beta.15

- 接入目标线程的原生激活保护与虚拟鼠标查询，保持用户前台、键盘焦点、指针位置和形状。
- 使用应用进程关系保护关联 UI，修复对子窗口绘制层级的过度限制。
- 从实际通知图标注册信息恢复已有应用，支持已验证的隐藏和最小化生命周期。
- 修复原生库载荷清单、构建文件锁、插件升级目录和导出包依赖遗漏。
- Core 与 Full 分别打包，Full 保留隔离的随包 Python。Codex 已通过真实邮件任务。[验收记录](test-results/codex-background-mail-2026-11-06.json)

# Historical 0.7.0-beta.4 audit

New audit fixes: one capture process per screenshot with bounded timeout/cancellation and resource disposal before response; image-hash post-action guards; provider-failure label rejection; worker write/disconnect cleanup; confirmed extension release tracking; explicit input enable for an already-authorized task; Core/Full enable-EOF race cleanup; hidden-window background show and read-only input-state metadata. See [audit](audits/2026-11-04.md) for checks and remaining limits.

The user explicitly requested a live native-only pilot after restarting WeChat. Screenshots returned and the cursor stayed still, but the click raised WeChat and did not open QQ Mail reminders. The controller paused; no email was read. Normal quarantine and old-plugin disablement remain. This build has not been installed into the user's agents or released as a ZIP.

WeChat became unresponsive during an earlier Full session and required the user to restart the app. Keep the old installed plugin disabled; the later explicitly authorized repaired-source pilot above also failed compatibility. Do not use arbitrary scripts as a fallback.

Source containment: quarantine known WeChat process families, with an explicit PID/creation-time native-only diagnostic grant for a user-requested repaired-source pilot. UIA remains quarantined. Default Snapshot is image-only; Full has no arbitrary PowerShell tool (26 tool names). Core remains 11 tools. Ordinary regressions use owned fixtures; the separate failed live pilot is identified above.

Native fixes: skip transparent child render layers in covered-window input, and queue cancel/UP/cancel after uncertain message delivery. Old-backend regressions fail for a real Qt button business event and missing UP after delayed DOWN; both pass with the fixes. Delayed UP, pause and graceful controller shutdown also pass with actual target capture release. No repeated DOWN is sent. Queueing cleanup never counts as confirmed target execution.

Reproduce on an interactive Windows desktop: `npm run test:routing`, `npm run test:native:failures`, `npm run test:fusion:windows`. `npm run test:fusion:qt` additionally uses a separate test interpreter with PyQt5==5.15.11; see [compatibility](compatibility.md). Qt is a development fixture dependency only and is not shipped in Core or Full.

The earlier trace confirms physical-input/foreground fallback through Full PowerShell, but does not establish which operation caused the persistent app state. Target-side evidence was not collected before that restart. No persistent-hang resolution or live WeChat compatibility is claimed. The repaired source was used only for the explicit pilot, not installed into the user's agents or released as a ZIP.
