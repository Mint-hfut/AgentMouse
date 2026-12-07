# AgentMouse

**Let AI work in the background while you keep using your mouse.**

[中文](README.zh.md) · [Install](#install) · [Releases](https://github.com/Mint-hfut/AgentMouse/releases)

Keep editing a document while an agent clicks, scrolls, or types in another supported app on the same Windows desktop. AgentMouse gives the agent a separate, invisible pointer and directs input to the selected window or Chrome tab.

## How this differs from foreground computer use

| Aspect | Foreground computer use on a shared desktop | AgentMouse |
|---|---|---|
| Mouse and keyboard | Moves the system pointer and types into the focused window | Tracks its own pointer and sends input to the selected window or tab |
| What the agent sees | The visible desktop, including any windows covering the target | A capture of the selected window or tab, with covered-window capture on supported targets |
| What you can do meanwhile | Your mouse and keyboard use the same input path as the agent | Keep using your physical mouse and typing in the app you have in front |

Windows desktop input injection, such as `SendInput`, uses the system mouse and keyboard input streams. AgentMouse uses Windows window messages for supported desktop apps and Chrome’s debugger API for paired tabs, with the existing browser profile. The Codex mailbox test recorded background input while foreground and keyboard focus stayed unchanged. [Windows input API](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput) · [Codex mailbox test](docs/test-results/codex-background-mail-2026-11-16.json) · [Compatibility and evidence](docs/compatibility.md)

The status window in the bottom-right corner shows whether the agent can send input. Click **Stop** to cancel the operation, release held buttons, and close the controller.

AgentMouse supports **Claude Code, Codex, ZCode, WorkBuddy and DSH** through MCP and Agent Skills. The current `main` source version is `0.8.0-beta.4`. Get prebuilt Windows ZIPs from [Releases](https://github.com/Mint-hfut/AgentMouse/releases).

[Code signing policy](docs/code-signing-policy.md) · [Privacy policy](docs/privacy-policy.md). Current release binaries are unsigned.

## Two independent editions

| Edition | Contents | Python / Windows-MCP | MCP |
|---|---|---|---|
| **AgentMouse Core** | Background pointer, capture, local OCR, input and target protection | Neither included nor required | `pointer_*` |
| **AgentMouse Full** | Core + Windows-MCP system tools and target controls + fusion adapter | Included in Full release ZIPs | `App`, `FindText`, `Batch`, `Snapshot`, and more |

Core builds and runs independently. Full calls Core through an adapter. [Module boundaries and contributions](docs/architecture.md).

## Windows-MCP fusion

- `App` discovers running apps, restores supported minimized or tray windows, and launches supported apps in the background. Get a fresh `Snapshot` or `FindText` result after showing or launching a window.
- `FindText` uses installed Windows OCR languages to return text, screen coordinates and an observation ID for a native window without sending a screenshot. Pass `scroll_loc` to search a scrolling list.
- `Batch` runs up to 30 clicks, moves, drags, scrolls, text entries, shortcuts or waits on a single target. Set `screenshot_after=True` for a final screenshot and a fresh observation ID. Confirm the resulting application state before continuing.
- `Type` and `Shortcut` send input to a specific native window or bridged browser tab. On the native path, text verification checks for both a local image change and an OCR match.

[Current tool usage](skills/agentmouse/SKILL.md) · [Fusion setup](docs/fusion.md)

## Install

Requires Windows x64, Node.js **18+ x64** with npm and .NET Framework. Neither release requires a separate Python/uv installation: Core uses no Python, and Full bundles an isolated runtime. Developers building Full from source need uv. Native covered-window capture requires Windows 10 1903+.

Download the Core or Full ZIP from [Releases](https://github.com/Mint-hfut/AgentMouse/releases), extract it, double-click **`install.cmd`**, and select your agents. To install from `main`, run the following in PowerShell.

```powershell
git clone https://github.com/Mint-hfut/AgentMouse.git
cd AgentMouse
$env:AGENTMOUSE_GCC = ./scripts/get-guard-compiler.ps1
.\install.cmd
```

Source builds use locked dependencies without lifecycle scripts. The C# controller uses Windows' .NET Framework compiler. The native guard requires an x64 MinGW toolchain, which the verified download script below prepares. Complete ZIP packages include compiled binaries. Codex native installation needs its CLI; ZCode uses its bundled plugin CLI in standard install locations or PATH.

```powershell
.\install.cmd --engine fusion --agent codex,zcode
.\install.cmd --agent all
.\install.cmd --agent dsh --profile web
.\install.cmd --agent codex --mode mcp
.\install.cmd --agent codex --browser none
```

Codex/ZCode default to **native plugin installation**, verified through their installed-plugin lists. Claude Code, WorkBuddy and DSH currently receive **MCP + skills**, which does not create a plugin card. `--mode mcp` selects that mode explicitly. `--browser none` skips browser-file preparation.

Refresh/restart the selected agents after installation. The native plugin is **`agentmouse@agentmouse`**.

### Connect your existing Chrome once

The installer prepares a paired extension directory and prints its path, normally `~/.agentmouse/browser/extension`. It does **not** change Chrome settings, profiles or enterprise policies.

1. In Chrome, open `chrome://extensions`, enable Developer mode and choose **Load unpacked** yourself.
2. Select the **generated directory printed by the installer**, not the unpaired source folder.
3. Review the debugger permission. It provides page images and mouse input. No remote debugging port, new browser profile or disabled GPU is needed for normal use.
4. Authorize the current input task; the agent can call Full `pointer_open(allow_input=true)` or Core `pointer_open(allowInput=true)` without repeating that confirmation. Select a **`browser:`** entry from the window list for web work.

If enterprise policy blocks this, stop and consult your administrator. The installer does not bypass it. Browser preparation can also be run separately:

```powershell
node agentmouse.mjs browser-setup
node agentmouse.mjs browser-status
node agentmouse.mjs browser-stop
```

The controller UI is currently Chinese. Chrome may display its standard debugging indicator. Use one paired browser profile and one controlling agent at a time.

## Core input and capture tools

Core exposes the following MCP tools. The same Core server can route page input to paired `browser:` tabs.

| Tool | Behavior |
|---|---|
| `pointer_open` | Start paused, or enable with `allowInput=true` for an explicitly authorized task |
| `pointer_status` | Controller/capture capabilities and browser pairing status |
| `pointer_list_windows` | Native window identity, visibility, bounds, foreground, layers and connected browser tabs |
| `pointer_list_apps` | Running processes by app name, including tray/hidden apps |
| `pointer_inspect_window` | Read-only accessibility control names, roles and bounds for one HWND |
| `pointer_observe` | Capture the desktop, a native window or a browser viewport. Native capture supports JPEG/PNG, size limits and region crops. |
| `pointer_read_text` | Local OCR on a native window, returning text, coordinates and an observation ID |
| `pointer_scroll_find` | Scroll a native window and search for text with local OCR |
| `pointer_move` | Update Agent coordinates. With a matching observation, move or hover over the target. |
| `pointer_click` | Left, right, middle and auxiliary buttons, with up to three clicks, hold and virtual modifiers |
| `pointer_drag` | Press/move/release with optional intermediate `path` and bounded duration |
| `pointer_scroll` | Vertical and horizontal wheel input in supported native windows and browser tabs |
| `pointer_type` | Send Unicode text to a specific window or tab |
| `pointer_key` | Send keys and shortcuts to a specific window or tab |
| `pointer_pause` | Pause input and release held buttons/captures |

There is no permanent target binding. Every click/drag/scroll explicitly supplies the intended `windowId` and its fresh observation token; mismatches are rejected. Supplying a window ID defaults to real window capture, never a crop of the covering foreground app. A desktop overview has no fixed target; any input still needs an explicit intended window ID. Reobserve another target to switch apps/tabs.

Query `pointer_list_apps` before launching an app. Hidden, minimized and tray apps can be discoverable through the process list. Use Full’s `App` to restore supported windows before observing them. `pointer_inspect_window` uses built-in .NET UI Automation to read the controls an app exposes.

Native capture runs in an isolated helper. If an input receipt reports a warning or unchanged pixels, reobserve the target and check the actual application state before retrying.

**Follow the returned coordinate space:** native captures use physical desktop pixels; browser images use viewport CSS pixels. Both return image origin and scaling metadata:

```text
x = screenshot.x + imageX * screenshot.scaleX
y = screenshot.y + imageY * screenshot.scaleY
```

Core consumes observation IDs after pointer actions by default. Use `keepObservation=true` to reuse an ID on the same target, within the returned `validForMs` and `maxUses` limits. Reobserve when the target or layout changes. `inputDelivered` reports delivery. Confirm the actual result in the application.

Chrome can activate itself during mouse presses. Browser Bridge is the preferred webpage route. The native route protects the target UI thread's activation and virtual pointer queries, with compatibility checked from fresh images and receipts. The tested embedded mailbox used that native route. Tray restoration depends on a verified application-owned entry. Cloaked windows and cross-app system drag-and-drop remain outside the verified scope.

## Tested scope

For `0.8.0-beta.4`, the local Windows build, `npm test`, state tests and ten Fusion Python unit tests passed. The separate native routing check was stopped by the window stacking guard. The first GitHub Actions run failed a Chinese OCR fixture. The self-test now selects samples for the active Windows OCR language. [Initial GitHub Actions run](https://github.com/Mint-hfut/AgentMouse/actions/runs/47821336586)

On November 16, 2026, Codex ran the installed `0.7.0-beta.19` Full plugin end to end. It restored WeChat in the background, opened the linked mailbox and read the first inbox message. Restore and three clicks preserved foreground and keyboard focus. The pointer stayed invisible, and the user confirmed that physical clicks still worked in both apps. Earlier beta.17 tests covered a real Qt button callback and scrolling. [Codex mailbox test](docs/test-results/codex-background-mail-2026-11-16.json) · [Qt fixture test](docs/test-results/codex-owned-fixture-2026-11-06.json) · [Fusion desktop checks](docs/test-results/fusion-desktop-2026-11-04.json)

The real extension path has passed local HTML checks for left/right clicks, wheel, native range slider, curved puzzle-style drag, long press, double click, ordered point selection, HTML5 drag/drop, and release after mid-drag pause. Assertions check page state **and captured pixels**. These are local interaction checks, **not third-party CAPTCHA acceptance**; server risk checks can still require a person.

Desktop non-interference, actual-client native loading and component tests are separate evidence categories. [The validation record](docs/compatibility.md) preserves failures and pending checks.

## Configuration and removal

Source checkouts include an optional [foreground watchdog](https://github.com/Mint-hfut/AgentMouse/blob/main/scripts/background-watchdog.ps1). Running it without `-DryRun` can change the stacking order and foreground window for monitored apps. Use `-DryRun` to preview what it would do.

Runtime files reside under `%LOCALAPPDATA%\AgentMouse`, with a `-fusion` suffix for Full. Native plugin upgrades reuse the registered managed marketplace while the host caches each plugin version separately. Paths resolve to physical locations for packaged Windows hosts. Browser pairing uses `~/.agentmouse/browser`, with a per-user token and authenticated loopback-only service. Existing settings have backups under the runtime's `backups/`.

MCP-only paths are Claude `~/.claude.json`, Codex `~/.codex/config.toml`, ZCode `~/.zcode/cli/config.json`, WorkBuddy `~/.workbuddy/mcp.json`, and DSH `~/.dsh/profiles/<profile>/cordis.patch.yml`. Native installer failures report possible partial completion. MCP-only settings writes support rollback.

Use `--dry-run` to preview after `npm ci --ignore-scripts`. `--home` isolates a home for testing; `--install-dir` selects the runtime. Do not retain a standalone MCP registration alongside the native plugin's same server. Remove native plugins in the host plugin manager; stop the browser bridge and remove its extension before deleting runtime/pairing files. Restoring whole backups also reverts later unrelated edits.

## Build and validation

```powershell
npm ci --ignore-scripts
$env:AGENTMOUSE_GCC = ./scripts/get-guard-compiler.ps1
npm run build
npm test
npm run test:state
node scripts/test-clients.mjs
```

Build and noninteractive checks do not perform desktop input. `test-clients` reads installed Codex/ZCode payloads and checks their declared server/SDK path; it is not a GUI plugin-browser test. CI runs Node 18/24, isolated installer checks and a real extension/component test with pinned Chrome for Testing. The latter is headless and does not claim desktop non-interference.

`scripts/build-release.ps1` builds a complete ZIP and SHA-256 file; `scripts/test-release.ps1` verifies its extracted MCP installation. See [adapter references](adapters/README.zh.md) and [interactive test instructions](docs/compatibility.md).

[Apache-2.0](LICENSE). Not affiliated with the supported agent/browser products.
