# AgentMouse

[中文说明](README.zh.md)

**Give your AI agent its own invisible background mouse and keyboard — keep coding, reading, or presenting in the foreground while your agent operates desktop apps and browser tabs strictly in the background, with zero interference.**

Works with **ZCode, Codex, Claude Code, WorkBuddy, DSH**, and any standard MCP host.

---

## Why AgentMouse? (vs. Ordinary Computer Use)

The biggest flaw of typical Computer Use tools (`SendInput`, PyAutoGUI, full-screen capture loops) is that **you have to stop using your computer while the AI works** — your physical cursor flies around, apps pop over your window, keystrokes land in your editor, and your clipboard gets overwritten.

**AgentMouse solves this from the OS layer up:**

| Capability | Typical Computer Use | AgentMouse |
|---|---|---|
| **Physical Mouse Cursor** | Hijacks and moves your real cursor; touching the mouse breaks the agent | **Never touches your physical cursor** — uses an independent invisible background pointer |
| **Window Foreground / Flashing** | Must bring target apps to the front, interrupting your current window | **Operates fully occluded windows in the background** with low-level activation protection that blocks WeChat, QQ, Electron & Chrome from stealing focus |
| **App Launch & Tray Restore** | Launches apps directly in front of your face | **Zero-flash background launch** (QQ, VSCode, pdfcraft, Chrome) and **silent tray restore** (WeChat, etc.) |
| **Keyboard & Clipboard** | Global keystrokes or clipboard paste that collide with your typing and overwrite clipboard data | **Window-targeted background Unicode typing & virtual modifiers** (`Ctrl`/`Shift`/`Alt`) — zero focus theft, zero clipboard mutation |
| **Chrome Tabs** | Only sees the active tab; switching tabs interrupts your browsing | Paired Chrome extension controls **inactive background tabs and even minimized Chrome windows** without switching your active tab |
| **Speed & Token Cost** | Full-screen screenshot after every single click | **Zero-token local OCR** coordinates + **single-call `pointer_batch` chains (1–30 steps)** + automatic localized pixel-diff verification |

---

## Key Features

- **True Background Desktop Automation (Zero Cursor Theft, Zero Foreground Flash)**
  - **Per-window Background Capture**: Uses Windows Graphics Capture to read target windows directly even when completely covered by your foreground IDE or browser.
  - **Low-level `win32u` Activation Guard**: Protects the full process tree (main window + spawned popups/child windows), intercepting self-activation calls (`SetForegroundWindow`, `SetWindowPos`, `ShowWindow`) while keeping occluded Chromium / `WeChatAppEx` pages actively rendering instead of going blank.
  - **Built-in Event-Driven Sentinel**: Zero-polling `SetWinEventHook` monitor immediately pushes any unexpected background popup back to `HWND_BOTTOM` and restores your foreground window — while instantly yielding whenever you physically click or press `Alt+Tab`/`Win+Tab`.
- **Fast, Low-Token Execution**
  - **`pointer_batch`**: Chain 1–30 mixed clicks, drags, scrolls, typing, shortcuts, and waits in ONE tool call, optionally returning a single final verification screenshot (`screenshotAfter=true`).
  - **Zero-Token Local OCR**: `pointer_read_text`, `pointer_scroll_find`, and `pointer_wait(text=...)` return exact screen coordinates locally without sending image tokens (~95% token savings).
  - **Automatic Localized Verification**: `pointer_click`, `pointer_scroll`, `pointer_type`, and `pointer_key` check localized pixel changes + OCR text by default, catching missed focus immediately.
  - **Optional UI Control Labels**: `pointer_observe(useUiTree=true)` extracts read-only UIAutomation labels (`controls.elements`) for non-quarantined apps so actions can target `label` directly.
- **Chrome Background Extension Bridge (`browser:<tabId>`)**
  - Connects directly to individual tabs via Manifest V3 `chrome.debugger` so your agent can work in Tab #5 while you keep reading or watching video in Tab #1.

---

## Requirements

- Windows 10 1903+ / Windows 11 (x64)
- Node.js **18+ x64**

---

## Quick Start

### 1. Install into Your AI Agent

**Option A: Release ZIP (recommended)**
Download `AgentMouse-<version>-windows-x64.zip` from [Releases](https://github.com/Mint-hfut/AgentMouse/releases), extract it, and double-click **`install.cmd`** to select your agent(s).

**Option B: From Source**
```powershell
npm ci --omit=dev --ignore-scripts
.\install.cmd --agent zcode,codex
```
Flags: `--agent claude-code|codex|zcode|workbuddy|dsh|all`, `--mode auto|mcp`, `--chrome-guide`, `--dry-run`.

Restart or refresh your agent after installation.

---

### 2. 5-Second Guided Chrome Extension Setup (Optional, Recommended for Web Tasks)

> Without the extension, AgentMouse operates Chrome as a background window (active tab only). **With the extension**, AgentMouse can capture and control **inactive background tabs and minimized Chrome windows** without switching the tab you are viewing.

Run any one of the following (one-time setup):
- **Double-click [`install-chrome-extension.cmd`](install-chrome-extension.cmd)**
- Or run:
  ```powershell
  node agentmouse.mjs browser-install
  # or: npm run browser:install
  ```
- Or pass `--chrome-guide` during installation:
  ```powershell
  .\install.cmd --agent zcode --chrome-guide
  ```

The guided setup prepares pairing, **copies the extension path to your clipboard**, **opens `chrome://extensions`** (or Edge), and highlights the folder in Explorer. Just toggle **Developer mode** → click **Load unpacked** → press `Ctrl+V` and select the folder; the terminal confirms live connection within a second.

Check status anytime:
```powershell
node agentmouse.mjs browser-status
```

---

## MCP Tools (20)

| Group | Tool | Purpose |
|---|---|---|
| **Control & Discovery** | `pointer_open` | Start and enable the local background controller (`allowInput=true`) |
| | `pointer_status` | Read arming state, activation guard & sentinel stats, and Chrome extension status |
| | `pointer_pause` | Immediately pause input and release held contacts/captures |
| | `pointer_app` | List windows (`list`), find tray/running apps (`find`), background-restore (`show`), zero-flash background launch (`launch`) |
| | `pointer_list_windows` | List native windows + connected `browser:<tabId>` tabs |
| | `pointer_list_apps` | Find running processes by name/alias (including tray apps like WeChat) |
| | `pointer_inspect_window` | Read-only UIAutomation control tree for non-quarantined native windows |
| **Observation & OCR** | `pointer_observe` | Background window/tab screenshot (`jpeg`/`png`, `region`, `ocr`, optional `useUiTree=true` control labels) |
| | `pointer_read_text` | Fast local Windows OCR (zero image tokens, direct screen `(x,y)` + `observationId`) |
| | `pointer_scroll_find` | Scroll + local OCR search loop in a single call |
| | `pointer_wait` | Sleep `durationMs`, or poll until `text_visible` (OCR) / `element_exists` / `element_enabled` (UIA) |
| **Background Input** | `pointer_click` | Background click/double/triple/long-press (`x,y` or `label`, virtual modifiers, humanized timing, auto-verify) |
| | `pointer_move` | Background hover and curved/multi-point movement (`path`, `durationMs`, `label`) |
| | `pointer_drag` | Intra-window background drag (`path`, `humanize=true`, `label`/`toLabel`) |
| | `pointer_scroll` | Vertical/horizontal wheel (`keepObservation=true`, `verify=true`) |
| | `pointer_type` | Background Unicode typing with optional pre-click `(x,y)`/`label`, `clear`, `pressEnter`, localized diff + OCR check |
| | `pointer_key` | Background key or shortcut combos (`Enter`, `ctrl+a`, `ctrl+Enter`, etc.) with virtual modifiers |
| **Batch & Multi-Item** | `pointer_batch` | Execute 1–30 chained steps in one call + optional `screenshotAfter=true` |
| | `pointer_multi_select` | Virtual `Ctrl+Click` 1–20 points or `labels` |
| | `pointer_multi_edit` | Sequentially fill 1–20 fields (`clear`, `pressEnter`) |

See [skills/agentmouse/SKILL.md](skills/agentmouse/SKILL.md) for complete agent guidelines.

---

## Optional External Fallback Watchdog

AgentMouse includes a built-in `SetWinEventHook` background sentinel automatically. If you want an extra out-of-process safety net:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\background-watchdog.ps1 -KeepProcess ZCode
```

Add `-DryRun` to observe without moving windows.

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

## Documentation

- Architecture: [docs/architecture.md](docs/architecture.md)
- Compatibility: [docs/compatibility.md](docs/compatibility.md)
- Privacy Policy: [docs/privacy-policy.md](docs/privacy-policy.md)
- Third-Party Notices: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

## License

[Apache-2.0](LICENSE)
