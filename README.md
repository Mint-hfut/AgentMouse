# AgentMouse

[中文说明](README.zh.md)

**Let AI work in the background while you keep using your mouse.** AgentMouse connects ZCode, Codex, Claude Code, WorkBuddy, and DSH to supported Windows apps and Chrome tabs.

Foreground computer use on a shared desktop uses the system pointer and the focused window. AgentMouse keeps a separate, invisible pointer, reads the selected window or tab, and directs input to that target. You can keep editing or browsing in your own foreground window. [Compatibility and evidence](docs/compatibility.md)

---

## Highlights

- **Single Unified Pure-Node MCP (20 tools, zero Python dependency)**
  No Core/Full edition split and no Python/`uv` runtime required. Runs directly on **Node.js 18+ x64** driving the Windows native background controller and Chrome Browser Bridge.
- **Zero-Interference, Zero-Flash Background Control**
  - **Low-level `win32u` `ActivationGuard`**: Hooks `NtUserSetForegroundWindow`, `NtUserSetWindowPos`, `NtUserShowWindow`, and related syscalls across the full process family (parent, main, and child/popup windows), blocking Qt/Electron/Chromium self-activation while keeping occluded Chromium / `WeChatAppEx` windows rendering cleanly in the background.
  - **Zero-Flash Launch & Tray Restore (`pointer_app`)**: Launch QQ, VSCode, pdfcraft, Chrome, or restore tray-minimized WeChat strictly in the background (`mode="launch"` / `mode="show"`) without foreground flashing.
  - **Built-in Event-Driven Sentinel + Optional External Watchdog**: A zero-polling `SetWinEventHook` sentinel immediately pushes unexpected background popups back to `HWND_BOTTOM` (while yielding whenever you physically click or press `Alt+Tab`/`Win+Tab`). An optional standalone PowerShell watchdog is also included at [scripts/background-watchdog.ps1](scripts/background-watchdog.ps1).
- **Fast, Low-Token Execution**
  - **`pointer_batch`**: Chain 1–30 mixed actions (`click`, `drag`, `scroll`, `type`, `key`, `wait`) in ONE tool call with an optional single final verification screenshot (`screenshotAfter=true`).
  - **Zero-Token Local OCR**: `pointer_read_text`, `pointer_scroll_find`, and `pointer_wait(text=...)` run local Windows OCR and return direct screen coordinates plus a reusable `observationId` (~95% fewer tokens).
  - **Localized Pixel-Diff + OCR Verification**: `pointer_click`, `pointer_scroll`, `pointer_type`, and `pointer_key` verify localized changes by default, catching missed input focus immediately.
  - **Optional UI Control Labels**: `pointer_observe(useUiTree=true)` attaches numbered read-only UIAutomation labels (`controls.elements`) for non-quarantined desktop apps.
- **Chrome Background Extension Bridge (`browser:<tabId>`)**
  Paired Manifest V3 extension using `chrome.debugger` so your agent can capture and interact with **inactive background tabs and minimized Chrome windows** without switching the tab you are viewing.

---

## Requirements

- **OS**: Windows 10 1903+ / Windows 11 (x64)
- **Runtime**: Node.js **18+ x64** (uses built-in Windows .NET Framework — **no Python or `uv` needed**)

---

## Quick Start

### 1. Install into Your AI Agent

**Option A: Release ZIP (recommended)**
Download a published build from [Releases](https://github.com/Mint-hfut/AgentMouse/releases), extract it, and double-click **`install.cmd`**. To use the unified Node MCP in `0.8.0-beta.5`, build the current source using the steps below.

**Option B: Source Checkout**
```powershell
npm ci --omit=dev --ignore-scripts
$env:AGENTMOUSE_GCC = ./scripts/get-guard-compiler.ps1
.\install.cmd --agent zcode,codex
```
Flags: `--agent claude-code|codex|zcode|workbuddy|dsh|all`, `--mode auto|mcp`, `--chrome-guide`, `--dry-run`.

Restart or refresh the selected agent after installation.

---

### 2. Guided Chrome Extension Setup (Optional, Recommended for Web Tasks)

> **Why add the Chrome extension?**
> Without it, AgentMouse operates Chrome as a background native window (seeing only the currently active tab). **With the extension**, AgentMouse can capture and operate **inactive background tabs and minimized Chrome windows** without switching the tab you are actively using.

Installation already prepares `%USERPROFILE%\.agentmouse\browser\extension`. To load it in ~5 seconds (one-time setup):

- **Double-click [`install-chrome-extension.cmd`](install-chrome-extension.cmd)**
- Or run:
  ```powershell
  node agentmouse.mjs browser-install
  # or: npm run browser:install
  ```
- Or pass `--chrome-guide` during main installation:
  ```powershell
  .\install.cmd --agent zcode --chrome-guide
  ```

The guided installer automatically:
1. Pairs the extension directory with a local port + random token and starts the bridge daemon;
2. **Copies the extension folder path to your clipboard**;
3. **Opens `chrome://extensions` (or `edge://extensions`)** and highlights the folder in Explorer;
4. Waits and confirms live connection as soon as you toggle **Developer mode** → click **Load unpacked** → press `Ctrl+V` and select the folder.

Check bridge status anytime:
```powershell
node agentmouse.mjs browser-status
```

---

## Unified MCP Tools (20)

| Group | Tool | Purpose |
|---|---|---|
| **Lifecycle & Discovery** | `pointer_open` | Start/enable local background controller (`allowInput=true`) |
| | `pointer_status` | Read arming state, guard capabilities, sentinel count, and browser bridge status |
| | `pointer_pause` | Immediately pause input and release held contacts/captures |
| | `pointer_app` | List windows (`list`), find running/tray apps (`find`), background-restore (`show`), zero-flash background launch (`launch`) |
| | `pointer_list_windows` | List native windows + connected `browser:<tabId>` tabs |
| | `pointer_list_apps` | Find running processes by name/alias (including tray apps like WeChat) |
| | `pointer_inspect_window` | Read-only UIAutomation control tree for non-quarantined native windows |
| **Observation & OCR** | `pointer_observe` | Background window/tab capture (`jpeg`/`png`, `region`, `ocr`, optional `useUiTree=true` labels) |
| | `pointer_read_text` | Fast local Windows OCR (zero image tokens, direct screen `(x,y)` + `observationId`) |
| | `pointer_scroll_find` | Scroll + local OCR search loop in one call |
| | `pointer_wait` | Sleep `durationMs`, or poll until `text_visible` (OCR) / `element_exists` / `element_enabled` (UIA) |
| **Background Input** | `pointer_click` | Background click/double/triple/long-press (`x,y` or `label`, virtual modifiers, `keepObservation=true`, `verify=true`) |
| | `pointer_move` | Background hover/motion along optional `path` (`x,y` or `label`) |
| | `pointer_drag` | Intra-window background drag (`path`, `humanize=true`, `label`/`toLabel`) |
| | `pointer_scroll` | Vertical/horizontal wheel (`keepObservation=true`, `verify=true`) |
| | `pointer_type` | Background Unicode typing with optional pre-click `(x,y)`/`label`, `clear`, `pressEnter`, localized diff + OCR check |
| | `pointer_key` | Background key/shortcut combos (`Enter`, `ctrl+a`, `ctrl+Enter`, etc.) with virtual modifiers |
| **Compound Actions** | `pointer_batch` | Execute 1–30 chained actions in one call + optional `screenshotAfter=true` |
| | `pointer_multi_select` | Virtual `Ctrl+Click` 1–20 points or `labels` |
| | `pointer_multi_edit` | Sequentially fill 1–20 fields (`clear`, `pressEnter`) |

See [skills/agentmouse/SKILL.md](skills/agentmouse/SKILL.md) for full agent instructions.

---

## Optional External Fallback Watchdog

AgentMouse runs a built-in `SetWinEventHook` background sentinel automatically. If you want an extra out-of-process safety net:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\background-watchdog.ps1 -KeepProcess ZCode
```

Add `-DryRun` to log detections without moving windows.

---

## Building & Testing from Source

```powershell
$env:AGENTMOUSE_GCC = ./scripts/get-guard-compiler.ps1
npm run build
npm test
npm run test:state
npm run test:native:failures
npm run test:ui
```

---

## Documentation & Notices

- Architecture: [docs/architecture.md](docs/architecture.md)
- Compatibility: [docs/compatibility.md](docs/compatibility.md)
- Privacy Policy: [docs/privacy-policy.md](docs/privacy-policy.md)
- Third-Party Notices: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

## License

[Apache-2.0](LICENSE)
