# AgentMouse 架构

Node.js MCP 服务提供窗口观察、OCR、控件标签与批量动作。桌面应用通过命名管道连接 Windows 原生控制器，浏览器标签页通过本机 Browser Bridge 和已配对的 Chrome 扩展操作。

```mermaid
flowchart LR
    A[AI Agent] --> M[Node.js MCP]
    M --> N[Windows native controller]
    M --> B[Browser Bridge]
    N --> W[Windows desktop apps]
    B --> C[Paired Chrome tabs]
```

| 模块 | 位置 | 责任 |
|---|---|---|
| Node.js MCP | `mcp-server.mjs` | 输入校验、观察编号、控件标签、批处理和暂停 |
| Windows 原生控制器 | `Core.cs`、`DesktopInventory.cs`、`WindowCapture.cs`、`Ocr.cs`、`native/` | 后台指针与键盘、目标与前台保护、窗口采集、OCR、UI Automation |
| Browser Bridge | `browser-*.mjs`、`bridge-*.mjs`、`browser-extension/` | 已配对标签页的截图和输入 |
| 安装与打包 | `install.mjs`、`scripts/install-lib.mjs`、`scripts/install-plugins.mjs`、`scripts/build-release.ps1` | 安装同一个 MCP 服务并打包为一个 Windows x64 ZIP |

当前版本使用 .NET Framework 和 Windows 原生保护库。历史 Full 插件的邮件验收仍可查阅。[兼容性与实测记录](compatibility.md) · [历史验收](test-results/codex-background-mail-2026-11-06.json)

原生截图在隔离的 CLI 进程中执行。暂停或超时可以结束采集进程，控制器保留图像散列和观察信息。

`Ui.cs` 仅提供右下角迷你状态窗和手动终止入口。Agent 坐标保持在引擎中，`pointer.visible=false`，`overlayBounds=null`。手动终止或关闭窗口先取消输入，再通过现有传输层退出流程释放按键并结束控制进程。MCP 暂停保留已暂停的控制器供后续授权任务使用。
# 前台、键盘焦点和层级诊断

## 通用原生输入与窗口恢复

`ActivationGuard.cs` 管理单次受保护操作的内存映射、进程创建时间和 UI 线程绑定。`native/activation-guard.c` 在目标线程中读取有期限的控制块，`native/activation-policy.h` 保持顶层窗口的前台与层级，`native/virtual-pointer.h` 提供位置、鼠标按键和命中窗口查询。键盘输入与真实指针由用户继续使用。控制器通过独立读取入口取得实际物理指针，避免自身输入监测被虚拟查询影响。

窗口关联来自 HWND 所属进程、`parentPid`、owner 和 UI 线程。应用内部子窗口可以正常布局与绘制。子窗口不会因顶层保护而被统一冻结。输入路由未包含应用名称或业务页面判断。

后台恢复读取应用实际调用 `Shell_NotifyIconW` 注册的回调、标识和协议，再与系统通知图标记录核对。唯一且可验证的入口才会触发恢复。不存在入口、协议不支持、窗口身份变化或多个入口不能消歧时，返回能力错误并保留现场。实现未包含邮箱菜单或特定应用版本。

`NIM_SETVERSION` 更新协议记录，删除图标后清理回调元数据。重放 `TaskbarCreated` 时，已有图标的重复添加可能失败，此时保留应用在该结构中声明的协议。声明与实际模式不一致的应用仍需兼容性验证。

原生 DLL 使用内容摘要文件名，载荷清单指定当前版本。后台应用仍引用旧 DLL 时，构建与安装不会覆盖它。保护在结束、取消和期限到达时失效，目标进程中的 DLL 引用保持到应用退出。跨位数、受保护进程、锁定桌面和所有软件的窗口消息兼容性仍有边界。

原生点击回执的 `focusChanged` 为旧兼容字段，仅表示操作前后 `GetForegroundWindow` 返回值不同。新增 `foregroundWindowChanged` 明确表达相同含义；`raisedAboveForeground` 单独报告目标是否越过原前台窗口。

`inputFocusBefore` / `inputFocusAfter` 记录前台线程的活动窗口和键盘焦点 HWND，不读取输入内容。只有采样前后前台一致、活动窗口匹配且焦点句柄有效时，`keyboardFocusKnown` 才为 true；否则 `keyboardFocusChanged` 为 null，不能解释为“没有变化”。`keyboardDeliveryTested=false` 表示没有通过实际打字验收输入去向。

操作前后的焦点回执需要与新截图及业务结果一并核对。它们记录端点状态，无法单独排除采样之间的瞬时变化。
