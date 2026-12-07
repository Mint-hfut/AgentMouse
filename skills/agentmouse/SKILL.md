---
name: agentmouse
description: Use AgentMouse MCP for true background Windows & Chrome computer use without stealing foreground or taking over the user's mouse/keyboard. Supports zero-flash background app launch/restore, fast multi-step batch chains, local zero-token OCR, optional UIAutomation control labels, and paired Chrome Browser Bridge for inactive/minimized tabs.
---

# AgentMouse (Unified Pure-Node MCP)

Discover the actual tool namespace from the host; do not invent one. The local controller requires Windows x64 and Node 18+. Native HWND capture requires Windows 10 1903+. Screenshot-guided tasks need an image-capable model.

## Quick Workflow (Fast, Zero-Interference, Low-Token)

1. **Start / Arm directly**: For an authorized task, call `pointer_open(allowInput=true)` directly — NEVER search disk or launch `AgentMouse.exe` manually. Check `pointer_status` if you need controller/sentinel/browser-bridge diagnostics.
2. **NEVER launch apps via PowerShell / Bash / cmd / Start-Process / explorer** — those steal user foreground!
   - Always use **`pointer_app`**:
     - `pointer_app(mode="list")`: list all native windows + connected Chrome `browser:<tabId>` tabs.
     - `pointer_app(mode="find", query="微信")`: find running processes even when minimized/hidden in the tray (supports WeChat/Weixin/微信 aliases).
     - `pointer_app(mode="show", windowId="...")`: restore a hidden/tray/minimized native window strictly in the background without stealing foreground.
     - `pointer_app(mode="launch", target="微信"|"QQ"|"vscode"|"pdfcraft"|"chrome", url="...")`: zero-flash background launch (automatically background-restores existing tray/minimized WeChat or reuses its background window).
3. **Speed & Low-Token Rule (NO screenshot after every click!)**:
   - Prefer **`pointer_batch(windowId, observationId, steps=[...], screenshotAfter=true)`** to run 1–30 chained actions (`click`, `double_click`, `right_click`, `move`, `drag`, `scroll`, `type`, `key`, `wait`) in **ONE** tool call with zero intermediate screenshots and one final JPEG verification screenshot + fresh `observationId`.
   - `pointer_click`, `pointer_move`, `pointer_scroll`, and `pointer_drag` default to **`keepObservation=true`**, so consecutive actions reuse the same `observationId` on an unchanged window (up to 1000 uses / 30 min).
   - Prefer **`pointer_read_text`** (fast local Windows OCR, ~50ms, **zero image tokens**, direct screen `(x,y)` + usable `observationId`), **`pointer_scroll_find`** (scroll + OCR search in ONE call), and **`pointer_wait(windowId, text="...")`** over taking screenshots.
   - When you do need a screenshot via `pointer_observe(windowId=...)`, prefer `format="jpeg"`, `maxDimension=1024-1280`, or `region={x,y,width,height}` crops.
4. **Optional UI Control Labels (`useUiTree=true`)**:
   - For standard non-quarantined desktop apps (NOT WeChat, which is UIA-quarantined), pass `pointer_observe(windowId=..., useUiTree=true)` to attach numbered `controls.elements` (`label`, `name`, `controlType`, `enabled`, `center`).
   - Subsequent `pointer_click`, `pointer_move`, `pointer_drag`, `pointer_scroll`, `pointer_type`, `pointer_batch`, `pointer_multi_select`, and `pointer_multi_edit` can target `label` directly instead of `(x, y)`.
   - Inspect `controls.providerSucceeded` / `error`; never treat an empty/failed UI tree as success.

## Core Tools Reference (20 Unified Tools)

- **Lifecycle & Discovery**: `pointer_open`, `pointer_status`, `pointer_pause`, `pointer_app`, `pointer_list_windows`, `pointer_list_apps`, `pointer_inspect_window`
- **Observation & Zero-Token OCR**: `pointer_observe` (supports `format`, `maxDimension`, `region`, `ocr`, `useUiTree`), `pointer_read_text`, `pointer_scroll_find`, `pointer_wait` (sleep `durationMs`, or poll `text_visible` via OCR / `element_exists` / `element_enabled` via UIA)
- **Background Pointer & Keyboard**:
  - `pointer_click`: left/right/middle/x1/x2, `clickCount=1..3`, `holdMs`, virtual `modifiers`, `humanize`, `keepObservation=true`, `verify=true` (localized + window pixel-diff).
  - `pointer_move`: background hover/motion along optional `path` (`durationMs`, `humanize`).
  - `pointer_drag`: intra-window drag from `(x,y)`/`label` to `(toX,toY)`/`toLabel` with optional `path` and `humanize=true` (sliders/selection/scrollbars).
  - `pointer_scroll`: vertical (`delta`) and/or horizontal (`deltaX`) wheel, `verify=true`.
  - `pointer_type`: background Unicode typing (Chinese/emoji) with optional `observationId` + `(x,y)`/`label` click-focus, `clear=true` (Ctrl+A + Backspace), `pressEnter=true`, and default `verify=true` (localized diff + OCR confirmation).
  - `pointer_key`: single `key` or `keys` sequence (`Enter`, `ctrl+a`, `ctrl+Enter`, `Tab`, `F5`, etc.) with virtual modifiers and `verify=true`.
- **High-Throughput Compound Tools**: `pointer_batch` (1–30 chained steps + optional `screenshotAfter`), `pointer_multi_select` (virtual Ctrl+Click 1–20 points/labels), `pointer_multi_edit` (fill 1–20 fields sequentially).

## Chrome Browser Bridge (`browser:<tabId>`)

- Installation automatically prepares `~/.agentmouse/browser/extension`. Once loaded in `chrome://extensions` (Developer mode → Load unpacked), Chrome tabs appear in `pointer_list_windows` / `pointer_app(mode="list")` as `browser:<tabId>`.
- Prefer `browser:<tabId>` for web tasks whenever connected: it captures and interacts with **inactive background tabs and minimized Chrome windows** directly via Chrome Debugger without switching tabs or touching Win32 focus.
- Browser images use viewport CSS pixels (`screenshot.x + round(imageX * scaleX)`). Native windows use physical desktop pixels.

## Verification & Safety Rules

- `inputDelivered=true` is NOT business success. Standalone `pointer_click`, `pointer_scroll`, `pointer_type`, and `pointer_key` default to `verify=true`: check `localChanged`, `screenChanged`, `textVerified`, `businessResultVerified`, and `warning`.
- Non-zero `activationBlocks`/`positionBlocks` inside `activationProtection` mean the guard successfully blocked foreground steals (NOT that input was blocked).
- If `inputAllowed=false` or `unverified_frame` is returned, stop input and inspect; do not blindly retry or click the foreground app.
- Always call `pointer_pause` after completing input/capture work, on interruption, or when the user asks to stop. If the user manually clicks Stop or closes the mini status window, end the task and do not reopen without a new user request.
