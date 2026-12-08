import { execFile, spawn } from 'node:child_process';
import { connect as connectPipe } from 'node:net';
import { createInterface } from 'node:readline';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { dirname, join } from 'node:path';
import { appendFileSync, existsSync, mkdirSync, readFileSync } from 'node:fs';
import { homedir } from 'node:os';

function logDiagnostic(level, message, error) {
  try {
    const dir = process.env.AGENTMOUSE_HOME || join(homedir(), '.agentmouse');
    mkdirSync(dir, { recursive: true });
    const detail = error?.stack || (error && error !== message ? String(error) : '');
    const line = `[${new Date().toISOString()}] [${level}] ${message}${detail ? '\n' + detail : ''}\n`;
    appendFileSync(join(dir, 'mcp-server.log'), line, { mode: 0o600 });
  } catch {}
}

const root = dirname(fileURLToPath(import.meta.url));
const version = existsSync(join(root, 'package.json')) ? JSON.parse(readFileSync(join(root, 'package.json'), 'utf8')).version : 'source';
const integer = { type: 'integer', minimum: -100000, maximum: 100000 };
const labelProp = { type: 'integer', minimum: 0, maximum: 100000, description: 'Control label index returned by pointer_observe(useUiTree=true); alternative to explicit x/y.' };
const observation = { type: 'string', description: 'Fresh observationId returned by pointer_observe, pointer_read_text, pointer_scroll_find, or pointer_batch(screenshotAfter=true). Reusable up to 1000 actions within 30 minutes when keepObservation=true.' };
const windowAddress = { type: 'string', description: 'Exact intended windowId from pointer_list_windows or pointer_app(mode="list"); must match the observed target. Never substitute the foreground app.' };
const pathPoint = { type: 'object', properties: { x: integer, y: integer }, required: ['x', 'y'], additionalProperties: false };
const modifiersProp = { type: 'array', maxItems: 4, items: { type: 'string', enum: ['ctrl', 'shift', 'alt', 'win', 'control', 'meta'] }, description: 'Virtual modifier keys held only for the target window/tab during this action.' };
const humanizeProp = { type: 'boolean', default: false, description: 'Use human-like minimum-jerk motion, micro-jitter, small overshoot/correction and realistic timing (ideal for sliders/CAPTCHAs).' };
const keepProp = { type: 'boolean', default: true, description: 'Keep the observationId active for consecutive actions on the same unchanged window (up to 1000 uses within 30 minutes; defaults to true for fast chaining).' };
const verifyProp = { type: 'boolean', default: false, description: 'Fast (~30-60ms, zero image tokens) pixel-diff check before/after action; returns screenChanged, localChanged (around target point), and emits a warning if unchanged.' };
const regionProp = { type: 'object', properties: { x: integer, y: integer, width: { type: 'integer', minimum: 16, maximum: 50000 }, height: { type: 'integer', minimum: 16, maximum: 50000 } }, required: ['x', 'y', 'width', 'height'], additionalProperties: false, description: 'Optional crop region {x,y,width,height} in physical pixels (relative to window origin when regionSpace="window", or screen pixels when regionSpace="screen").' };
const regionSpaceProp = { type: 'string', enum: ['window', 'screen'], default: 'window', description: 'Coordinate origin for region: "window" (offset from captured window top-left) or "screen" (physical screen pixels).' };
const buttons = ['left', 'right', 'middle', 'x1', 'x2'];
const batchStepSchema = {
  type: 'object',
  properties: {
    action: { type: 'string', enum: ['click', 'double_click', 'right_click', 'move', 'drag', 'scroll', 'type', 'key', 'shortcut', 'wait'] },
    x: integer,
    y: integer,
    label: labelProp,
    toX: integer,
    toY: integer,
    toLabel: labelProp,
    button: { type: 'string', enum: buttons },
    clickCount: { type: 'integer', minimum: 1, maximum: 3 },
    holdMs: { type: 'integer', minimum: 0, maximum: 5000 },
    durationMs: { type: 'integer', minimum: 0, maximum: 10000 },
    path: { type: 'array', items: pathPoint, maxItems: 128 },
    delta: { type: 'integer', minimum: -12000, maximum: 12000 },
    deltaX: { type: 'integer', minimum: -12000, maximum: 12000 },
    direction: { type: 'string', enum: ['up', 'down', 'left', 'right'] },
    wheelTimes: { type: 'integer', minimum: 1, maximum: 100 },
    text: { type: 'string', minLength: 1, maxLength: 10000 },
    newline: { type: 'string', enum: ['shift+enter', 'enter', 'char'] },
    clear: { type: 'boolean' },
    pressEnter: { type: 'boolean' },
    key: { type: 'string' },
    keys: { type: 'array', items: { type: 'string' }, maxItems: 50 },
    repeat: { type: 'integer', minimum: 1, maximum: 100 },
    intervalMs: { type: 'integer', minimum: 0, maximum: 1000 },
    modifiers: modifiersProp,
    humanize: { type: 'boolean' },
    verify: { type: 'boolean' },
    ms: { type: 'integer', minimum: 0, maximum: 5000 },
  },
  required: ['action'],
  additionalProperties: false,
};
const editEntrySchema = {
  type: 'object',
  properties: {
    x: integer,
    y: integer,
    label: labelProp,
    text: { type: 'string', minLength: 1, maxLength: 10000 },
    clear: { type: 'boolean' },
    pressEnter: { type: 'boolean' },
    newline: { type: 'string', enum: ['shift+enter', 'enter', 'char'] },
  },
  required: ['text'],
  additionalProperties: false,
};

const SERVER_INSTRUCTIONS = [
  'AgentMouse unified background computer-use MCP (pure Node + native engine + Chrome Browser Bridge).',
  '1. START/ARM: ALWAYS call pointer_open(allowInput=true) directly to start and enable AgentMouse — NEVER search disk or launch AgentMouse.exe manually.',
  '2. APP LAUNCH & RESTORE: NEVER launch, open, or activate desktop apps (WeChat/微信, QQ, Chrome, Edge, VSCode, pdfcraft, Notepad, etc.) via PowerShell, Bash, cmd, explorer, or Start-Process — those steal user foreground! ALWAYS use pointer_app(mode="launch", target="微信"|"QQ"|"chrome"|..., url="...") (zero-flash background launch / auto-restore tray windows) or pointer_app(mode="find", query="...") + pointer_app(mode="show", windowId=...).',
  '3. SPEED & LOW-TOKEN EXECUTION: NEVER take a screenshot after every click! Use pointer_batch(windowId, observationId, steps=[...], screenshotAfter=true) to chain 1-30 actions in ONE tool call with zero intermediate screenshots. pointer_click, pointer_move, pointer_scroll, and pointer_drag default to keepObservation=true for consecutive chaining. Prefer pointer_read_text / pointer_scroll_find / pointer_wait(text=...) (local Windows OCR, zero image tokens) over screenshots; when an image is needed, use format="jpeg", maxDimension=1024-1280, or region crop.',
  '4. BROWSER TABS: When Chrome Browser Bridge is connected, browser:<tabId> entries appear in pointer_list_windows / pointer_app(mode="list") and allow true background page capture & input even for inactive/minimized Chrome tabs.',
  '5. SAFETY: Always pass explicit windowId to pointer_type, pointer_key, pointer_batch, pointer_multi_select, pointer_multi_edit. Pause with pointer_pause after completing work.',
].join(' ');

const tools = [
  ['open', 'Open the local controller without requesting foreground activation. Starts paused by default. Set allowInput=true when the user authorizes AgentMouse input for the current task; this starts and enables the controller directly. Pause still stops input.', { allowInput: { type: 'boolean', default: false } }, []],
  ['status', 'Read arming state, backend, capabilities, background sentinel recovery count, browser bridge status, and compatibility limits.', {}, []],
  ['app', 'Discover, restore, or zero-flash background-launch apps and native/browser windows WITHOUT stealing user foreground. ALWAYS use this instead of PowerShell/Start-Process/cmd! mode="list" lists windows; mode="find" searches running processes (including tray/hidden) by query; mode="show" restores a hidden/tray/minimized native window in the background; mode="launch" opens an app in the background (e.g. target="微信" auto-restores tray WeChat; target="QQ"|"vscode"|"pdfcraft"|"chrome", optional url/args).', { mode: { type: 'string', enum: ['list', 'find', 'show', 'launch'], default: 'list' }, query: { type: 'string' }, windowId: { type: 'string', description: 'Exact native windowId for mode="show".' }, target: { type: 'string', description: 'App name, alias, shortcut, or executable path for mode="launch".' }, url: { type: 'string', description: 'Optional URL to open when launching a browser.' }, args: { type: 'string', description: 'Optional command-line arguments for mode="launch".' } }, []],
  ['list_windows', 'Read window inventory (native windows + connected browser:<tabId> tabs), including minimized/hidden app windows: HWND, PID, owner, class, physical bounds, foreground, front-to-back zOrder and overlapping windows above. A running tray app may have no listed window; check pointer_list_apps or pointer_app(mode="find") before launching.', {}, []],
  ['list_apps', 'Find running app processes by name/title, even when minimized, hidden or in the tray. Check before launching/relaunching. WeChat/Weixin/微信 aliases are supported. Read-only; does not start or activate apps.', { query: { type: 'string' } }, ['query']],
  ['inspect_window', 'Read the named native window accessibility tree (control names, roles, enabled state, bounds and center points) and window layers. Bounded read-only UIAutomation in an isolated process; never focuses, invokes or types. Some custom apps (e.g. WeChat) are UIA-quarantined or expose little tree; use pointer_observe or pointer_read_text instead.', { windowId: windowAddress }, ['windowId']],
  ['observe', 'Observe a real background window/tab with windowId (defaults to capture="window"), or the whole visible desktop without a windowId. Defaults to maxDimension=1280; supports format="jpeg"|"png", region crop, local Windows OCR (ocr=true, screenshot=false for zero image tokens), and optional useUiTree=true to attach numbered control labels for label-based clicking.', { screenshot: { type: 'boolean', default: true }, windowId: { type: 'string', description: 'Window ID from pointer_list_windows or pointer_app(mode="list").' }, capture: { type: 'string', enum: ['desktop', 'window'], default: 'desktop' }, maxDimension: { type: 'integer', minimum: 200, maximum: 4096, default: 1280 }, format: { type: 'string', enum: ['png', 'jpeg'], default: 'png' }, region: regionProp, regionSpace: regionSpaceProp, ocr: { type: 'boolean', default: false }, query: { type: 'string' }, useUiTree: { type: 'boolean', default: false, description: 'Attach numbered UIAutomation control labels (native non-quarantined windows only) so subsequent actions can target label instead of x/y.' } }, []],
  ['read_text', 'Run fast local Windows OCR (auto-tiled for large windows, Chinese/English/digits) on a background native window without sending any screenshot image (saves ~95% tokens). Returns direct physical screen (x,y) coordinates ready for pointer_click plus a reusable observationId.', { windowId: windowAddress, query: { type: 'string', description: 'Optional substring to match (case/space-insensitive). Omit to list all visible text lines with coordinates.' }, region: regionProp, regionSpace: regionSpaceProp }, ['windowId']],
  ['scroll_find', 'Scroll a background native window list and run local Windows OCR after each step until query text appears (or list ends). Returns direct physical screen (x,y) coordinates + usable observationId in ONE tool call with zero screenshots.', { windowId: windowAddress, query: { type: 'string' }, x: integer, y: integer, delta: { type: 'integer', minimum: -2400, maximum: 2400, default: -360 }, maxScrolls: { type: 'integer', minimum: 1, maximum: 30, default: 12 }, delayMs: { type: 'integer', minimum: 80, maximum: 1500, default: 220 }, region: regionProp, regionSpace: regionSpaceProp }, ['windowId', 'query', 'x', 'y']],
  ['move', 'Without observationId, update only the invisible Agent coordinates. With observationId and matching windowId (native or browser:), perform background hover/motion along optional path/duration without moving the real cursor. Accepts (x,y) or label; defaults to keepObservation=true.', { x: integer, y: integer, label: labelProp, observationId: observation, windowId: windowAddress, durationMs: { type: 'integer', minimum: 0, maximum: 5000, default: 0 }, path: { type: 'array', items: pathPoint, maxItems: 128 }, modifiers: modifiersProp, humanize: humanizeProp, keepObservation: keepProp }, []],
  ['click', 'Background click/double-click/triple-click/long-press on any button (left/right/middle/x1/x2) at (x,y) or control label, with optional virtual modifiers, humanized timing, default keepObservation=true for fast chaining, and default verify=true localized+window pixel-diff confirmation.', { windowId: windowAddress, observationId: observation, x: integer, y: integer, label: labelProp, button: { type: 'string', enum: buttons, default: 'left' }, clickCount: { type: 'integer', minimum: 1, maximum: 3, default: 1 }, holdMs: { type: 'integer', minimum: 0, maximum: 5000, default: 0 }, modifiers: modifiersProp, humanize: humanizeProp, keepObservation: keepProp, verify: { ...verifyProp, default: true } }, ['windowId', 'observationId']],
  ['drag', 'Background intra-window drag (sliders, CAPTCHAs, selection, scrollbar drag): press at (x,y) or label, move along optional intermediate path to (toX,toY) or toLabel, then release. Set humanize=true for natural acceleration, micro-jitter and overshoot. Defaults to keepObservation=true.', { windowId: windowAddress, observationId: observation, x: integer, y: integer, label: labelProp, toX: integer, toY: integer, toLabel: labelProp, button: { type: 'string', enum: ['left', 'right', 'middle'], default: 'left' }, durationMs: { type: 'integer', minimum: 50, maximum: 10000, default: 400 }, path: { type: 'array', items: pathPoint, maxItems: 128, description: 'Optional intermediate points between start and end.' }, modifiers: modifiersProp, humanize: humanizeProp, keepObservation: keepProp, verify: verifyProp }, ['windowId', 'observationId']],
  ['scroll', 'Background vertical (delta) and/or horizontal (deltaX) wheel at (x,y) or label in any protected native window or browser tab. Negative delta scrolls down, positive up; 120 is one notch. Defaults to keepObservation=true and verify=true.', { windowId: windowAddress, observationId: observation, x: integer, y: integer, label: labelProp, delta: { type: 'integer', minimum: -12000, maximum: 12000, default: 0 }, deltaX: { type: 'integer', minimum: -12000, maximum: 12000, default: 0 }, modifiers: modifiersProp, humanize: humanizeProp, keepObservation: keepProp, verify: { ...verifyProp, default: true } }, ['windowId', 'observationId']],
  ['type', 'Type Unicode text (including Chinese/emoji) directly into a background native window (e.g. WeChat/Qt/Win32/Chrome) or browser tab without activating it. Optionally pass observationId + (x,y) or label to click-focus first, clear=true to clear existing content (Ctrl+A + Backspace), and pressEnter=true to submit. Defaults to verify=true (localized diff + local OCR confirmation).', { windowId: windowAddress, text: { type: 'string', minLength: 1, maxLength: 10000 }, observationId: observation, x: integer, y: integer, label: labelProp, clear: { type: 'boolean', default: false }, pressEnter: { type: 'boolean', default: false }, newline: { type: 'string', enum: ['shift+enter', 'enter', 'char'], default: 'shift+enter' }, intervalMs: { type: 'integer', minimum: 0, maximum: 1000, default: 0 }, humanize: humanizeProp, keepObservation: keepProp, verify: { ...verifyProp, default: true } }, ['windowId', 'text']],
  ['key', 'Send a key or shortcut combo (e.g. Enter, ctrl+a, ctrl+plus, ctrl+Enter, Backspace, Tab, ArrowDown, F5) directly to a background native window or browser tab using virtual modifiers. Defaults to verify=true (localChanged + screenChanged).', { windowId: windowAddress, key: { type: 'string' }, keys: { type: 'array', items: { type: 'string' }, maxItems: 50 }, x: integer, y: integer, modifiers: modifiersProp, repeat: { type: 'integer', minimum: 1, maximum: 100, default: 1 }, intervalMs: { type: 'integer', minimum: 0, maximum: 1000, default: 0 }, humanize: humanizeProp, verify: { ...verifyProp, default: true } }, ['windowId']],
  ['batch', 'FAST multi-step background action chain in ONE tool call (zero extra LLM turns or intermediate screenshots!). Runs 1-30 steps on windowId back-to-back (click, double_click, right_click, move, drag, scroll, type, key/shortcut, wait). Set screenshotAfter=true to receive ONE final verification screenshot + fresh observationId at the end.', { windowId: windowAddress, observationId: observation, steps: { type: 'array', items: batchStepSchema, minItems: 1, maxItems: 30 }, screenshotAfter: { type: 'boolean', default: false }, maxDimension: { type: 'integer', minimum: 200, maximum: 4096, default: 1280 }, format: { type: 'string', enum: ['png', 'jpeg'], default: 'jpeg' }, humanize: humanizeProp }, ['windowId', 'observationId', 'steps']],
  ['multi_select', 'Select multiple items (1-20 points or labels) inside one background window using virtual Ctrl+Click without touching the user physical Ctrl key or foreground window.', { windowId: windowAddress, observationId: observation, points: { type: 'array', items: pathPoint, minItems: 1, maxItems: 20 }, labels: { type: 'array', items: labelProp, minItems: 1, maxItems: 20 }, humanize: humanizeProp, keepObservation: keepProp }, ['windowId', 'observationId']],
  ['multi_edit', 'Fill multiple fields (1-20 entries) inside one background window in sequence without activating it or touching user keyboard/clipboard. Each entry specifies (x,y) or label, text, and optional clear/pressEnter/newline.', { windowId: windowAddress, observationId: observation, edits: { type: 'array', items: editEntrySchema, minItems: 1, maxItems: 20 }, humanize: humanizeProp, keepObservation: keepProp }, ['windowId', 'observationId', 'edits']],
  ['wait', 'Sleep for durationMs (0-30000ms), OR poll a background native window until text appears via fast local OCR (condition="text_visible", works on all apps including WeChat/Qt) or a UIA control appears/enables (condition="element_exists"|"element_enabled").', { durationMs: { type: 'integer', minimum: 0, maximum: 30000 }, windowId: { type: 'string', description: 'Native windowId required when waiting for text/control.' }, text: { type: 'string', description: 'Case-insensitive text substring to wait for.' }, condition: { type: 'string', enum: ['text_visible', 'element_exists', 'element_enabled'], default: 'text_visible' }, timeoutMs: { type: 'integer', minimum: 100, maximum: 30000, default: 10000 }, pollMs: { type: 'integer', minimum: 150, maximum: 2000, default: 300 }, region: regionProp, regionSpace: regionSpaceProp }, []],
  ['pause', 'Immediately request input pause. Cannot be used to enable input.', {}, []],
].map(([method, description, properties, required]) => ({
  name: `pointer_${method}`, description,
  inputSchema: { type: 'object', properties, required, additionalProperties: false },
}));

function validArgument(schema, value) {
  if (schema.type === 'array') {
    if (!Array.isArray(value)) return false;
    if (schema.minItems !== undefined && value.length < schema.minItems) return false;
    if (schema.maxItems !== undefined && value.length > schema.maxItems) return false;
    return value.every(item => validArgument(schema.items, item));
  }
  if (schema.type === 'object') {
    if (!value || typeof value !== 'object' || Array.isArray(value)) return false;
    const req = schema.required || [];
    return req.every(key => Object.hasOwn(value, key)) && Object.keys(value).every(key => Object.hasOwn(schema.properties, key) && validArgument(schema.properties[key], value[key]));
  }
  if (typeof value === 'string' && (value.length < (schema.minLength ?? 0) || value.length > (schema.maxLength ?? Infinity))) return false;
  const type = schema.type === 'integer' ? Number.isSafeInteger(value) : typeof value === schema.type;
  return type && (!schema.enum || schema.enum.includes(value)) && (schema.minimum === undefined || value >= schema.minimum) && (schema.maximum === undefined || value <= schema.maximum);
}

const sleep = ms => new Promise(done => setTimeout(done, ms));

function buildControlElements(inspected) {
  const nodes = Array.isArray(inspected?.nodes) ? inspected.nodes : [];
  const elements = [];
  for (const node of nodes) {
    if (!node || node.offscreen === true) continue;
    const b = node.bounds;
    if (!b || !Number.isFinite(b.x) || !Number.isFinite(b.y) || !Number.isFinite(b.width) || !Number.isFinite(b.height) || b.width <= 0 || b.height <= 0) continue;
    const label = elements.length;
    elements.push({
      label,
      name: node.name || '',
      controlType: node.controlType || '',
      automationId: node.automationId || '',
      enabled: node.enabled !== false,
      bounds: { x: Math.round(b.x), y: Math.round(b.y), width: Math.round(b.width), height: Math.round(b.height) },
      center: { x: Math.round(b.x + b.width / 2), y: Math.round(b.y + b.height / 2) },
    });
  }
  return elements;
}

function sameWindowBounds(a, b) {
  if (!a || !b) return false;
  return a.x === b.x && a.y === b.y && a.width === b.width && a.height === b.height;
}

export function createHandler(call) {
  let initialized = false;
  const observations = new Map();
  let verifiedStatus = null;
  async function controllerStatus() {
    if (verifiedStatus) return verifiedStatus;
    const controller = await call({ method: 'status' });
    if (controller.ok && controller.result?.windowIdentityGuard === true && controller.result?.postActionFrameGuard === true && controller.result?.targetQuarantine === true && controller.result?.isolatedWindowCapture === true && controller.result?.backgroundWindowCapture === true && controller.result?.windowMessageGestures === true) {
      verifiedStatus = controller;
    }
    return controller;
  }
  function rememberObservation(value, windowId, controls = new Map()) {
    if (!value?.observationId) return;
    observations.clear();
    observations.set(value.observationId, {
      windowId: value.window?.windowId || value.windowId || windowId,
      inputAllowed: value.inputAllowed ?? true,
      expiresAt: Date.now() + (value.validForMs ?? 1800000),
      controls,
    });
  }
  function checkObservation(observationId, windowId, requireWindow = false) {
    const observed = observations.get(observationId);
    if ((requireWindow && !observed?.windowId) || (observed && Date.now() >= observed.expiresAt)) return { code: 'stale_observation', message: 'Use a fresh observation of the intended window in this session.' };
    if (observed?.windowId && observed.windowId !== windowId) return { code: 'wrong_target', message: 'The intended windowId differs from the observed window. No input was sent.' };
    if (observed?.inputAllowed === false) return { code: 'unverified_frame', message: 'No new target frame after previous input. Stop and inspect; do not retry or click the foreground app.' };
    return null;
  }
  function resolveCoords(observationId, windowId, { x, y, label }, xName = 'x', yName = 'y', labelName = 'label') {
    const obsErr = checkObservation(observationId, windowId);
    if (obsErr) return { error: obsErr };
    const hasXY = x !== undefined || y !== undefined;
    const hasLabel = label !== undefined;
    if (hasXY && hasLabel) return { rpcError: `Invalid arguments: provide either (${xName}, ${yName}) or ${labelName}, not both.` };
    if (hasLabel) {
      const observed = observations.get(observationId);
      const element = observed?.controls?.get(label);
      if (!element) return { error: { code: 'unknown_label', message: `Unknown ${labelName}=${label} in this observation; take a fresh pointer_observe(useUiTree=true) or pass explicit ${xName}/${yName}.` } };
      if (!element.enabled) return { error: { code: 'control_disabled', message: 'The observed control is disabled.' } };
      return { x: element.center.x, y: element.center.y };
    }
    if (x === undefined || y === undefined) return { rpcError: `Invalid arguments: provide both ${xName} and ${yName}, or ${labelName}.` };
    return { x, y };
  }
  function formatObserveReply(reply, value, args) {
    const screenshot = value?.screenshot;
    if (args.capture === 'window' && args.screenshot !== false && (value?.scope !== 'window' || !['Windows.Graphics.Capture', 'Chrome.Debugger'].includes(screenshot?.captureMethod) || !screenshot?.data)) {
      return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify({ code: 'background_capture_missing', message: 'A real background image was required; no screen-crop or image-free fallback is accepted.' }) }] });
    }
    if (!screenshot) return reply({ content: [{ type: 'text', text: JSON.stringify(value) }] });
    const { data, ...metadata } = screenshot;
    return reply({ content: [{ type: 'text', text: JSON.stringify({ ...value, screenshot: metadata }) }, { type: 'image', data, mimeType: screenshot.mimeType }] });
  }
  async function verifyNativeCaptureSupport(windowId, reply) {
    const controller = await controllerStatus();
    if (!controller.ok) return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify(controller.error) }] });
    if (!windowId?.startsWith('browser:') && (controller.result?.windowIdentityGuard !== true || controller.result?.postActionFrameGuard !== true || controller.result?.targetQuarantine !== true || controller.result?.isolatedWindowCapture !== true)) {
      return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify({ code: 'upgrade_required', message: 'Close the older AgentMouse controller and open the capture-isolated build before native screenshots.' }) }] });
    }
    if (controller.result?.backgroundWindowCapture !== true) {
      return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify({ code: 'upgrade_required', message: 'The running controller does not support real background capture. Close the old AgentMouse controller and reopen the updated version; no desktop-crop fallback was used.' }) }] });
    }
    return null;
  }
  async function verifyGestureSupport(reply) {
    const controller = await controllerStatus();
    if (!controller.ok) return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify(controller.error) }] });
    if (controller.result?.windowMessageGestures !== true) {
      return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify({ code: 'upgrade_required', message: 'Restart the updated controller before using drag/double-click/hold gestures.' }) }] });
    }
    return null;
  }

  return async function handle(request) {
    const id = request?.id ?? null;
    const error = (code, message) => ({ jsonrpc: '2.0', id, error: { code, message } });
    if (!request || request.jsonrpc !== '2.0' || typeof request.method !== 'string' || Array.isArray(request)) return error(-32600, 'Invalid Request');
    if (!Object.hasOwn(request, 'id')) return null;
    if (typeof id !== 'number' && typeof id !== 'string') return error(-32600, 'Invalid request id');
    const reply = result => ({ jsonrpc: '2.0', id, result });
    const toolError = err => reply({ isError: true, content: [{ type: 'text', text: JSON.stringify(err) }] });
    if (request.method === 'initialize') {
      if (initialized) return error(-32600, 'Already initialized');
      const versions = ['2024-11-05', '2025-03-26', '2025-06-18', '2025-11-25'];
      const requested = request.params?.protocolVersion;
      if (typeof requested !== 'string') return error(-32602, 'Missing protocolVersion');
      initialized = true;
      return reply({ protocolVersion: versions.includes(requested) ? requested : '2025-06-18', capabilities: { tools: {} }, serverInfo: { name: 'agentmouse', version }, instructions: SERVER_INSTRUCTIONS });
    }
    if (!initialized) return error(-32000, 'Initialize first');
    if (request.method === 'ping') return reply({});
    if (request.method === 'tools/list') return reply({ tools });
    if (request.method !== 'tools/call') return error(-32601, 'Method not found');
    const tool = tools.find(item => item.name === request.params?.name);
    if (!tool) return error(-32602, 'Unknown tool');
    let args = request.params.arguments ?? {};
    if (!args || Array.isArray(args) || typeof args !== 'object') return error(-32602, 'arguments must be an object');
    if (!validArgument(tool.inputSchema, args)) return error(-32602, 'Invalid arguments: check required fields, types, coordinate ranges and path length.');
    if (tool.name === 'pointer_scroll' && !(args.delta || args.deltaX)) return error(-32602, 'Invalid arguments: scroll requires a non-zero delta or deltaX.');
    if (tool.name === 'pointer_key' && !args.key && !args.keys?.length) return error(-32602, 'Invalid arguments: pointer_key requires key or keys.');
    if (tool.name === 'pointer_move' && !args.observationId && (args.x === undefined || args.y === undefined || args.label !== undefined)) return error(-32602, 'Invalid arguments: pointer_move without observationId requires integer x and y.');
    if (tool.name === 'pointer_type' && args.label !== undefined && !args.observationId) return error(-32602, 'Invalid arguments: pointer_type with label requires observationId.');
    if (tool.name === 'pointer_type' && args.label !== undefined && (args.x !== undefined || args.y !== undefined)) return error(-32602, 'Invalid arguments: pointer_type accepts (x, y) or label, not both.');
    if (tool.name === 'pointer_type' && ((args.x !== undefined) !== (args.y !== undefined))) return error(-32602, 'Invalid arguments: pointer_type requires both x and y when passing coordinates.');
    if (tool.name === 'pointer_multi_select' && ((args.points !== undefined) === (args.labels !== undefined))) return error(-32602, 'Invalid arguments: pointer_multi_select requires either points or labels.');
    try {
      // 1. pointer_app (discover / restore / zero-flash background launch)
      if (tool.name === 'pointer_app') {
        const mode = args.mode || 'list';
        if (mode === 'list') {
          const res = await call({ method: 'list_windows' });
          return res.ok ? reply({ content: [{ type: 'text', text: JSON.stringify(res.result) }] }) : toolError(res.error);
        }
        if (mode === 'find') {
          const query = (args.query || '').trim();
          if (!query) return error(-32602, 'Invalid arguments: pointer_app(mode="find") requires non-empty query.');
          const res = await call({ method: 'list_apps', query });
          return res.ok ? reply({ content: [{ type: 'text', text: JSON.stringify(res.result) }] }) : toolError(res.error);
        }
        if (mode === 'show') {
          if (!args.windowId || args.windowId.startsWith('browser:')) return error(-32602, 'Invalid arguments: pointer_app(mode="show") requires an exact native windowId.');
          const res = await call({ method: 'show_window', windowId: args.windowId });
          return res.ok ? reply({ content: [{ type: 'text', text: JSON.stringify(res.result) }] }) : toolError(res.error);
        }
        const target = (args.target || args.query || '').trim();
        if (!target) return error(-32602, 'Invalid arguments: pointer_app(mode="launch") requires target (e.g. "微信", "QQ", "chrome", "vscode", "pdfcraft").');
        const res = await call({ method: 'launch_app', target, url: args.url || '', args: args.args || '' });
        return res.ok ? reply({ content: [{ type: 'text', text: JSON.stringify(res.result) }] }) : toolError(res.error);
      }

      // 2. pointer_wait (sleep or poll OCR / UIA control)
      if (tool.name === 'pointer_wait') {
        if (!args.text) {
          const ms = args.durationMs ?? 500;
          await sleep(ms);
          return reply({ content: [{ type: 'text', text: JSON.stringify({ waitedMs: ms }) }] });
        }
        if (!args.windowId || args.windowId.startsWith('browser:')) return error(-32602, 'Invalid arguments: pointer_wait with text requires a native windowId.');
        const needle = args.text.toLowerCase();
        const condition = args.condition || 'text_visible';
        if (condition === 'text_visible') observations.clear();
        const timeoutMs = args.timeoutMs ?? 10000;
        const pollMs = args.pollMs ?? 300;
        const deadline = Date.now() + timeoutMs;
        let polls = 0;
        while (true) {
          polls++;
          if (condition === 'text_visible') {
            const payload = { method: 'read_text', windowId: args.windowId, query: args.text };
            if (args.region) { payload.region = args.region; if (args.regionSpace) payload.regionSpace = args.regionSpace; }
            const res = await call(payload);
            if (!res.ok) return toolError(res.error);
            const matches = res.result?.matches || [];
            if (matches.length > 0) {
              rememberObservation(res.result, args.windowId);
              return reply({ content: [{ type: 'text', text: JSON.stringify({ matched: true, condition, polls, ...res.result }) }] });
            }
          } else {
            const res = await call({ method: 'inspect_window', windowId: args.windowId });
            if (!res.ok) return toolError(res.error);
            const elements = buildControlElements(res.result);
            const found = elements.find(el => (el.name || '').toLowerCase().includes(needle) && (condition !== 'element_enabled' || el.enabled === true));
            if (found) return reply({ content: [{ type: 'text', text: JSON.stringify({ matched: true, condition, polls, element: found }) }] });
          }
          if (Date.now() >= deadline) return toolError({ code: 'timeout', message: `Timed out after ${timeoutMs}ms waiting for ${condition} matching "${args.text}".`, polls });
          await sleep(Math.min(pollMs, Math.max(0, deadline - Date.now())));
          if (Date.now() >= deadline) return toolError({ code: 'timeout', message: 'The requested condition was not observed before the deadline.', polls });
        }
      }

      // 3. pointer_observe (with optional useUiTree=true control labels)
      if (tool.name === 'pointer_observe') {
        const useUiTree = args.useUiTree === true;
        const observeArgs = { ...args, capture: args.capture ?? (args.windowId ? 'window' : 'desktop') };
        delete observeArgs.useUiTree;
        observations.clear();
        if (observeArgs.capture === 'window') {
          const capErr = await verifyNativeCaptureSupport(observeArgs.windowId, reply);
          if (capErr) return capErr;
        }
        let inspected = null, inspectErr = null;
        if (useUiTree && observeArgs.windowId && !observeArgs.windowId.startsWith('browser:')) {
          const treeRes = await call({ method: 'inspect_window', windowId: observeArgs.windowId });
          if (treeRes.ok) inspected = treeRes.result;
          else inspectErr = treeRes.error?.message || 'Control inspection failed';
        }
        const response = await call({ method: 'observe', ...observeArgs });
        if (!response.ok) return toolError(response.error);
        const value = { ...response.result };
        const controlMap = new Map();
        if (useUiTree) {
          if (inspectErr) {
            value.controls = { source: 'Windows.UIAutomation', providerSucceeded: false, error: inspectErr, elements: [] };
          } else if (inspected) {
            const win = value.window || {};
            const iWin = inspected.window || {};
            if (value.scope !== 'window' || !iWin.pid || iWin.pid !== win.pid || iWin.windowId !== win.windowId || !sameWindowBounds(iWin.bounds, win.bounds)) {
              value.controls = { source: 'Windows.UIAutomation', providerSucceeded: false, error: 'window_changed: control bounds differ from captured window', elements: [] };
            } else {
              const elements = buildControlElements(inspected);
              for (const el of elements) controlMap.set(el.label, el);
              value.controls = { source: 'Windows.UIAutomation', providerSucceeded: true, truncated: !!inspected.truncated, elements };
            }
          } else {
            value.controls = { elements: [] };
          }
        }
        const formatted = formatObserveReply(reply, value, observeArgs);
        if (!formatted.result.isError) rememberObservation(value, observeArgs.windowId, controlMap);
        return formatted;
      }

      // 4. pointer_batch (1-30 steps in ONE tool call + optional final screenshot)
      if (tool.name === 'pointer_batch') {
        const obsErr = checkObservation(args.observationId, args.windowId, true);
        if (obsErr) return toolError(obsErr);
        const needsGesture = args.steps.some(s => s.action === 'drag' || s.action === 'double_click' || (s.action === 'click' && ((s.clickCount || 1) > 1 || (s.holdMs || 0) > 0)));
        if (needsGesture) {
          const gErr = await verifyGestureSupport(reply);
          if (gErr) return gErr;
        }
        if (args.screenshotAfter) {
          const capErr = await verifyNativeCaptureSupport(args.windowId, reply);
          if (capErr) return capErr;
        }
        const stepResults = [];
        const stepError = (failedStep, failure) => toolError({ ...failure, failedStep, completedSteps: stepResults });
        for (let idx = 0; idx < args.steps.length; idx++) {
          const obsErr = checkObservation(args.observationId, args.windowId, true);
          if (obsErr) return stepError(idx, obsErr);
          const step = args.steps[idx];
          const act = step.action;
          const h = step.humanize ?? args.humanize ?? false;
          const extra = { keepObservation: true, verify: step.verify ?? false };
          if (h) extra.humanize = true;
          if (step.modifiers?.length) extra.modifiers = step.modifiers;
          let res;
          if (act === 'click' || act === 'double_click' || act === 'right_click') {
            const pt = resolveCoords(args.observationId, args.windowId, step);
            if (pt.rpcError) return stepError(idx, { code: 'invalid_argument', message: pt.rpcError });
            if (pt.error) return toolError({ ...pt.error, failedStep: idx, completedSteps: stepResults });
            res = await call({
              method: 'click', windowId: args.windowId, observationId: args.observationId,
              x: pt.x, y: pt.y,
              button: step.button || (act === 'right_click' ? 'right' : 'left'),
              clickCount: step.clickCount ?? (act === 'double_click' ? 2 : 1),
              holdMs: step.holdMs ?? 0,
              ...extra,
            });
          } else if (act === 'move') {
            const pt = resolveCoords(args.observationId, args.windowId, step);
            if (pt.rpcError) return stepError(idx, { code: 'invalid_argument', message: pt.rpcError });
            if (pt.error) return toolError({ ...pt.error, failedStep: idx, completedSteps: stepResults });
            const payload = { method: 'move', windowId: args.windowId, observationId: args.observationId, x: pt.x, y: pt.y, ...extra };
            if (step.path?.length) payload.path = step.path;
            if (step.durationMs !== undefined) payload.durationMs = step.durationMs;
            res = await call(payload);
          } else if (act === 'drag') {
            const start = resolveCoords(args.observationId, args.windowId, step);
            if (start.rpcError) return stepError(idx, { code: 'invalid_argument', message: start.rpcError });
            if (start.error) return toolError({ ...start.error, failedStep: idx, completedSteps: stepResults });
            const end = resolveCoords(args.observationId, args.windowId, { x: step.toX, y: step.toY, label: step.toLabel }, 'toX', 'toY', 'toLabel');
            if (end.rpcError) return stepError(idx, { code: 'invalid_argument', message: end.rpcError });
            if (end.error) return toolError({ ...end.error, failedStep: idx, completedSteps: stepResults });
            const dur = step.durationMs ?? 400;
            if (dur < 50 || dur > 10000) return stepError(idx, { code: 'invalid_argument', message: 'Drag durationMs must be 50-10000.' });
            const payload = { method: 'drag', windowId: args.windowId, observationId: args.observationId, x: start.x, y: start.y, toX: end.x, toY: end.y, button: step.button || 'left', durationMs: dur, ...extra };
            if (step.path?.length) payload.path = step.path;
            res = await call(payload);
          } else if (act === 'scroll') {
            const pt = resolveCoords(args.observationId, args.windowId, step);
            if (pt.rpcError) return stepError(idx, { code: 'invalid_argument', message: pt.rpcError });
            if (pt.error) return toolError({ ...pt.error, failedStep: idx, completedSteps: stepResults });
            let delta = step.delta ?? 0, deltaX = step.deltaX ?? 0;
            if (step.direction) {
              const times = step.wheelTimes ?? 1;
              if (step.direction === 'up' || step.direction === 'down') delta = (step.direction === 'up' ? 120 : -120) * times;
              else deltaX = (step.direction === 'right' ? 120 : -120) * times;
            }
            if (!delta && !deltaX) return stepError(idx, { code: 'invalid_argument', message: 'Scroll requires non-zero delta, deltaX, or direction.' });
            res = await call({ method: 'scroll', windowId: args.windowId, observationId: args.observationId, x: pt.x, y: pt.y, delta, deltaX, ...extra });
          } else if (act === 'type') {
            if (!step.text) return stepError(idx, { code: 'invalid_argument', message: 'Type requires non-empty text.' });
            if (step.x !== undefined || step.y !== undefined || step.label !== undefined) {
              const pt = resolveCoords(args.observationId, args.windowId, step);
              if (pt.rpcError) return stepError(idx, { code: 'invalid_argument', message: pt.rpcError });
              if (pt.error) return toolError({ ...pt.error, failedStep: idx, completedSteps: stepResults });
              const clickRes = await call({ method: 'click', windowId: args.windowId, observationId: args.observationId, x: pt.x, y: pt.y, keepObservation: true, verify: false, ...(h ? { humanize: true } : {}) });
              if (!clickRes.ok) return toolError({ ...clickRes.error, failedStep: idx, completedSteps: stepResults });
            }
            if (step.clear) {
              const clr = await call({ method: 'key', windowId: args.windowId, keys: ['ctrl+a', 'Backspace'], verify: false });
              if (!clr.ok) return toolError({ ...clr.error, failedStep: idx, completedSteps: stepResults });
            }
            const isLast = idx + 1 === args.steps.length && !args.screenshotAfter;
            const payload = { method: 'type', windowId: args.windowId, text: step.text, newline: step.newline || 'shift+enter', intervalMs: step.intervalMs ?? 0, verify: step.verify ?? isLast };
            if (h) payload.humanize = true;
            res = await call(payload);
            if (res.ok && step.pressEnter) {
              const enterRes = await call({ method: 'key', windowId: args.windowId, key: 'Enter', verify: false, ...(h ? { humanize: true } : {}) });
              if (!enterRes.ok) return toolError({ ...enterRes.error, failedStep: idx, completedSteps: stepResults });
            }
          } else if (act === 'key' || act === 'shortcut') {
            if (!step.key && !step.keys?.length) return stepError(idx, { code: 'invalid_argument', message: 'A key step requires key or keys.' });
            const payload = { method: 'key', windowId: args.windowId, repeat: step.repeat ?? 1, intervalMs: step.intervalMs ?? 0, verify: step.verify ?? false };
            if (step.keys?.length) payload.keys = step.keys; else payload.key = step.key;
            if (step.modifiers?.length) payload.modifiers = step.modifiers;
            if (h) payload.humanize = true;
            res = await call(payload);
          } else if (act === 'wait') {
            const ms = step.ms ?? 200;
            await sleep(ms);
            res = { ok: true, result: { waitedMs: ms } };
          }
          if (!res.ok) return stepError(idx, res.error);
          if (res.result?.observationReusable === false) observations.delete(args.observationId);
          stepResults.push({ step: idx, action: act, result: res.result });
        }
        const summary = { completed: stepResults.length, windowId: args.windowId, observationId: args.observationId, steps: stepResults };
        if (args.screenshotAfter) {
          if (stepResults.length && stepResults.at(-1).action !== 'wait') await sleep(120);
          const shotArgs = { windowId: args.windowId, capture: 'window', maxDimension: args.maxDimension ?? 1280, format: args.format ?? 'jpeg' };
          const shotRes = await call({ method: 'observe', ...shotArgs });
          if (!shotRes.ok) return stepError(args.steps.length, shotRes.error);
          const shot = shotRes.result;
          const formatted = formatObserveReply(reply, { ...summary, scope: shot?.scope, screenshot: shot?.screenshot, observationId: shot?.observationId }, shotArgs);
          if (formatted.result.isError) return stepError(args.steps.length, JSON.parse(formatted.result.content[0].text));
          rememberObservation(shot, args.windowId);
          return formatted;
        }
        return reply({ content: [{ type: 'text', text: JSON.stringify(summary) }] });
      }

      // 5. pointer_multi_select (virtual Ctrl+Click 1-20 points or labels)
      if (tool.name === 'pointer_multi_select') {
        const obsErr = checkObservation(args.observationId, args.windowId, true);
        if (obsErr) return toolError(obsErr);
        const items = args.points || args.labels;
        const results = [];
        for (let idx = 0; idx < items.length; idx++) {
          const item = items[idx];
          const pt = args.points ? { x: item.x, y: item.y } : resolveCoords(args.observationId, args.windowId, { label: item });
          if (pt.error) return toolError({ ...pt.error, failedIndex: idx, selected: results.length });
          const keep = idx + 1 < items.length ? true : (args.keepObservation ?? true);
          const payload = { method: 'click', windowId: args.windowId, observationId: args.observationId, x: pt.x, y: pt.y, keepObservation: keep, verify: false };
          if (args.humanize) payload.humanize = true;
          if (idx > 0) payload.modifiers = ['ctrl'];
          const res = await call(payload);
          if (!res.ok) return toolError({ ...res.error, failedIndex: idx, selected: results.length });
          results.push(res.result);
          if (!keep || res.result?.observationReusable === false) observations.delete(args.observationId);
        }
        return reply({ content: [{ type: 'text', text: JSON.stringify({ selected: results.length, results }) }] });
      }

      // 6. pointer_multi_edit (fill 1-20 fields in sequence)
      if (tool.name === 'pointer_multi_edit') {
        const obsErr = checkObservation(args.observationId, args.windowId, true);
        if (obsErr) return toolError(obsErr);
        const results = [];
        for (let idx = 0; idx < args.edits.length; idx++) {
          const entry = args.edits[idx];
          const pt = resolveCoords(args.observationId, args.windowId, entry);
          if (pt.rpcError) return error(-32602, `Edit ${idx}: ${pt.rpcError}`);
          if (pt.error) return toolError({ ...pt.error, failedIndex: idx, edited: results.length });
          const keep = idx + 1 < args.edits.length ? true : (args.keepObservation ?? true);
          const clickRes = await call({ method: 'click', windowId: args.windowId, observationId: args.observationId, x: pt.x, y: pt.y, keepObservation: keep, verify: false, ...(args.humanize ? { humanize: true } : {}) });
          if (!clickRes.ok) return toolError({ ...clickRes.error, failedIndex: idx, edited: results.length });
          if (!keep || clickRes.result?.observationReusable === false) observations.delete(args.observationId);
          if (entry.clear) {
            const clr = await call({ method: 'key', windowId: args.windowId, keys: ['ctrl+a', 'Backspace'], verify: false });
            if (!clr.ok) return toolError({ ...clr.error, failedIndex: idx, edited: results.length });
          }
          const typeRes = await call({ method: 'type', windowId: args.windowId, text: entry.text, newline: entry.newline || 'shift+enter', ...(args.humanize ? { humanize: true } : {}) });
          if (!typeRes.ok) return toolError({ ...typeRes.error, failedIndex: idx, edited: results.length });
          if (entry.pressEnter) {
            const enterRes = await call({ method: 'key', windowId: args.windowId, key: 'Enter', verify: false, ...(args.humanize ? { humanize: true } : {}) });
            if (!enterRes.ok) return toolError({ ...enterRes.error, failedIndex: idx, edited: results.length });
          }
          results.push(typeRes.result);
        }
        return reply({ content: [{ type: 'text', text: JSON.stringify({ edited: results.length, results }) }] });
      }

      // 7. pointer_type (supports optional observationId + click-focus/label + clear + pressEnter)
      if (tool.name === 'pointer_type') {
        const hasTargetPoint = args.x !== undefined || args.label !== undefined;
        if (args.observationId !== undefined) {
          const obsErr = checkObservation(args.observationId, args.windowId, true);
          if (obsErr) return toolError(obsErr);
        } else if (hasTargetPoint && args.windowId.startsWith('browser:')) {
          return error(-32602, 'Invalid arguments: typing at a browser point requires an observationId.');
        }
        let resolvedPoint = hasTargetPoint && !args.observationId ? { x: args.x, y: args.y } : null;
        if (args.observationId && hasTargetPoint) {
          const pt = resolveCoords(args.observationId, args.windowId, args);
          if (pt.rpcError) return error(-32602, pt.rpcError);
          if (pt.error) return toolError(pt.error);
          resolvedPoint = pt;
          const clickRes = await call({ method: 'click', windowId: args.windowId, observationId: args.observationId, x: pt.x, y: pt.y, keepObservation: args.keepObservation ?? true, verify: false, ...(args.humanize ? { humanize: true } : {}) });
          if (!clickRes.ok) return toolError(clickRes.error);
          if (args.keepObservation === false || clickRes.result?.observationReusable === false) observations.delete(args.observationId);
        }
        if (args.clear) {
          const clr = await call({ method: 'key', windowId: args.windowId, ...resolvedPoint, keys: ['ctrl+a', 'Backspace'], verify: false });
          if (!clr.ok) return toolError(clr.error);
        }
        const typePayload = { method: 'type', windowId: args.windowId, text: args.text };
        if (resolvedPoint) Object.assign(typePayload, resolvedPoint);
        if (args.newline !== undefined) typePayload.newline = args.newline;
        if (args.intervalMs !== undefined) typePayload.intervalMs = args.intervalMs;
        if (args.humanize !== undefined) typePayload.humanize = args.humanize;
        if (args.verify !== undefined) typePayload.verify = args.verify;
        const typeRes = await call(typePayload);
        if (!typeRes.ok) return toolError(typeRes.error);
        if (args.pressEnter) {
          const enterRes = await call({ method: 'key', windowId: args.windowId, ...resolvedPoint, key: 'Enter', verify: false, ...(args.humanize ? { humanize: true } : {}) });
          if (!enterRes.ok) return toolError(enterRes.error);
        }
        return reply({ content: [{ type: 'text', text: JSON.stringify(typeRes.result) }] });
      }

      // 8. Standard pointer_* tools (with label resolution & default keepObservation=true)
      if (['pointer_click', 'pointer_drag', 'pointer_scroll'].includes(tool.name) || (tool.name === 'pointer_move' && args.observationId)) {
        const pt = resolveCoords(args.observationId, args.windowId, args);
        if (pt.rpcError) return error(-32602, pt.rpcError);
        if (pt.error) return toolError(pt.error);
        const nextArgs = { ...args, x: pt.x, y: pt.y, keepObservation: args.keepObservation ?? true };
        delete nextArgs.label;
        if (tool.name === 'pointer_drag') {
          const end = resolveCoords(args.observationId, args.windowId, { x: args.toX, y: args.toY, label: args.toLabel }, 'toX', 'toY', 'toLabel');
          if (end.rpcError) return error(-32602, end.rpcError);
          if (end.error) return toolError(end.error);
          nextArgs.toX = end.x;
          nextArgs.toY = end.y;
          delete nextArgs.toLabel;
        }
        args = nextArgs;
      }
      if (tool.name === 'pointer_read_text' || tool.name === 'pointer_scroll_find') observations.clear();
      if (tool.name === 'pointer_pause') { verifiedStatus = null; observations.clear(); }
      if (tool.name === 'pointer_drag' || (tool.name === 'pointer_click' && (args.clickCount > 1 || args.holdMs > 0))) {
        const gErr = await verifyGestureSupport(reply);
        if (gErr) return gErr;
      }
      const response = await call({ method: tool.name.slice('pointer_'.length), ...args });
      if (!response.ok) return toolError(response.error);
      const value = response.result;
      if (['pointer_read_text', 'pointer_scroll_find'].includes(tool.name)) rememberObservation(value, args.windowId);
      if (args.observationId && (args.keepObservation === false || value?.observationReusable === false)) observations.delete(args.observationId);
      const screenshot = value?.screenshot;
      if (!screenshot) return reply({ content: [{ type: 'text', text: JSON.stringify(value) }] });
      const { data, ...metadata } = screenshot;
      return reply({ content: [{ type: 'text', text: JSON.stringify({ ...value, screenshot: metadata }) }, { type: 'image', data, mimeType: screenshot.mimeType }] });
    } catch (error) {
      verifiedStatus = null;
      return reply({ isError: true, content: [{ type: 'text', text: `Connection failed; action outcome may be unknown. Reobserve before retrying. ${error.message}` }] });
    }
  };
}

// Persistent named-pipe client: avoids spawning AgentMouse.Cli.exe on every call (<1ms vs ~150ms).
class PipeConnection {
  constructor(name) {
    this.name = name;
    this.socket = null;
    this.buffer = '';
    this.inflight = null;
    this.queue = Promise.resolve();
    this.verifiedStatus = null;
  }
  close() {
    this.verifiedStatus = null;
    this.buffer = '';
    const sock = this.socket;
    this.socket = null;
    const cur = this.inflight;
    this.inflight = null;
    if (cur) cur.reject(new Error('Pipe closed'));
    if (sock) { try { sock.destroy(); } catch {} }
  }
  open() {
    if (this.socket && !this.socket.destroyed && this.socket.writable) return Promise.resolve(this.socket);
    return new Promise((resolve, reject) => {
      const socket = connectPipe('\\\\.\\pipe\\' + this.name);
      socket.setEncoding('utf8');
      let connected = false;
      let settled = false;
      const drop = err => {
        if (this.socket === socket) this.socket = null;
        this.verifiedStatus = null;
        this.buffer = '';
        const cur = this.inflight; this.inflight = null;
        if (cur) cur.reject(err || new Error('Pipe disconnected'));
      };
      // Always keep a persistent error handler attached from socket creation onward so late/double socket errors never crash Node.
      socket.on('error', error => {
        if (!connected) {
          if (settled) return;
          settled = true;
          if (error.code === 'ENOENT') reject(Object.assign(new Error('AgentMouse 控制器尚未启动。请直接调用 MCP 工具 pointer_open(allowInput=true) 自动启动，切勿搜索磁盘或手动运行 AgentMouse.exe。'), { code: 'not_running' }));
          else reject(error);
          try { socket.destroy(); } catch {}
          return;
        }
        drop(error);
      });
      socket.on('close', () => {
        if (!connected) {
          if (!settled) { settled = true; reject(new Error('Pipe closed before connect')); }
          return;
        }
        drop(new Error('Pipe closed'));
      });
      socket.once('connect', () => {
        if (settled) { try { socket.destroy(); } catch {} return; }
        connected = true;
        settled = true;
        this.socket = socket;
        this.buffer = '';
        socket.on('data', chunk => {
          this.buffer += chunk;
          let idx;
          while ((idx = this.buffer.indexOf('\n')) >= 0) {
            const line = this.buffer.slice(0, idx).replace(/\r$/, '');
            this.buffer = this.buffer.slice(idx + 1);
            const cur = this.inflight; this.inflight = null;
            if (cur) cur.resolve(line);
          }
        });
        resolve(socket);
      });
    });
  }
  async sendOnce(payload, timeoutMs = 15000) {
    const socket = await this.open();
    if (socket.destroyed || !socket.writable) throw new Error('Pipe not writable');
    return new Promise((resolve, reject) => {
      let settled = false;
      const done = line => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        try { resolve(JSON.parse(line)); } catch { reject(new Error('Invalid app response')); }
      };
      const fail = err => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        reject(err);
      };
      const timer = setTimeout(() => {
        if (this.inflight?.reject === fail) this.inflight = null;
        this.close();
        fail(Object.assign(new Error('响应超时，动作结果未知。请先观察，不要自动重试。'), { code: 'response_timeout' }));
      }, timeoutMs);
      this.inflight = { resolve: done, reject: fail };
      try {
        socket.write(payload + '\n', err => {
          if (err) {
            if (this.inflight?.reject === fail) this.inflight = null;
            fail(err);
          }
        });
      } catch (err) {
        if (this.inflight?.reject === fail) this.inflight = null;
        fail(err);
      }
    });
  }
  send(request, timeoutMs = 15000) {
    const payload = JSON.stringify(request);
    const task = this.queue.catch(() => {}).then(async () => {
      const reused = !!(this.socket && !this.socket.destroyed);
      try { return await this.sendOnce(payload, timeoutMs); }
      catch (err) {
        if (err.code === 'not_running') return { ok: false, error: { code: 'not_running', message: err.message } };
        if (reused && err.code !== 'response_timeout') {
          this.close();
          try { return await this.sendOnce(payload, timeoutMs); }
          catch (err2) {
            if (err2.code === 'not_running') return { ok: false, error: { code: 'not_running', message: err2.message } };
            throw err2;
          }
        }
        throw err;
      }
    });
    this.queue = task.catch(() => {});
    return task;
  }
}

const pipePool = new Map();
let defaultPipePromise;
let nativeReady;

function execCli(args, timeout = 15000) {
  return new Promise((resolve, reject) => {
    execFile(join(root, 'dist', 'AgentMouse.Cli.exe'), args, { windowsHide: true, timeout, maxBuffer: 32 * 1024 * 1024 }, (error, stdout) => {
      if (error && !stdout) reject(error);
      else resolve(stdout.trim());
    });
  });
}

async function resolvePipe(pipe) {
  if (pipe) return pipe;
  if (process.env.AGENTMOUSE_PIPE) return process.env.AGENTMOUSE_PIPE;
  if (!defaultPipePromise) defaultPipePromise = execCli(['--pipe-name'], 5000).catch(err => { defaultPipePromise = null; throw err; });
  return defaultPipePromise;
}

function getConnection(name) {
  let conn = pipePool.get(name);
  if (!conn) { conn = new PipeConnection(name); pipePool.set(name, conn); }
  return conn;
}

function sendEphemeral(name, request, timeoutMs = 5000) {
  const conn = new PipeConnection(name);
  return conn.send(request, timeoutMs).finally(() => conn.close());
}

export async function callApp(request, pipe) {
  if (!nativeReady) nativeReady = Promise.resolve().then(async () => {
    if (!existsSync(join(root, 'dist/AgentMouse.Cli.exe')) || !existsSync(join(root, 'dist/AgentMouse.exe'))) (await import('./scripts/build-native.mjs')).buildNative(root, ['ignore', process.stderr, process.stderr]);
  }).catch(error => { nativeReady = null; throw error; });
  await nativeReady;
  if (request.method === 'open') { if (pipe) throw new Error('Opening a GUI is not supported by an isolated fixture transport.'); return openApp(request.allowInput === true); }

  // Read-only queries and background app launch that also work when AgentMouse.exe is not open.
  if (['list_apps', 'inspect_window', 'show_window', 'launch_app'].includes(request.method)) {
    const out = await execCli([...(pipe ? ['--pipe', pipe] : []), '--desktop-query', JSON.stringify(request)]);
    return JSON.parse(out);
  }

  const pipeName = await resolvePipe(pipe);
  const conn = getConnection(pipeName);

  // list_windows uses the fast pipe when controller is running, falling back to --desktop-query when closed.
  if (request.method === 'list_windows') {
    const fast = await conn.send(request);
    if (fast.ok || fast.error?.code !== 'not_running') return fast;
    const out = await execCli([...(pipe ? ['--pipe', pipe] : []), '--desktop-query', JSON.stringify(request)]);
    return JSON.parse(out);
  }

  // Pause runs on a dedicated ephemeral connection so it bypasses any active long drag on the persistent socket.
  if (request.method === 'pause') {
    conn.verifiedStatus = null;
    return sendEphemeral(pipeName, request, 5000);
  }

  const needsGuard = ['click', 'drag', 'scroll', 'hover', 'type', 'key', 'scroll_find'].includes(request.method) || (request.method === 'move' && request.observationId);
  const needsCapture = (request.method === 'observe' && request.capture === 'window') || request.method === 'read_text' || request.method === 'scroll_find';
  if (needsGuard || needsCapture) {
    let status = conn.verifiedStatus;
    if (!status) {
      status = await conn.send({ method: 'status' });
      if (!status.ok) return status;
      if (status.result?.activationGuard === true && ['windowIdentityGuard', 'postActionFrameGuard', 'targetQuarantine', 'isolatedWindowCapture'].every(k => status.result?.[k] === true)) {
        conn.verifiedStatus = status;
      }
    }
    if (needsGuard && status.result?.activationGuard !== true) return { ok: false, error: { code: 'upgrade_required', message: 'Restart the activation-protected AgentMouse controller before native input.' } };
    if (needsCapture && ['windowIdentityGuard', 'postActionFrameGuard', 'targetQuarantine', 'isolatedWindowCapture'].some(key => status.result?.[key] !== true)) return { ok: false, error: { code: 'upgrade_required', message: 'Restart the current capture-isolated controller before native screenshots; no old-controller fallback.' } };
  }

  return conn.send(request, request.method === 'drag' ? Math.max(15000, (request.durationMs || 400) + 10000) : request.method === 'scroll_find' ? 35000 : 15000);
}

async function openApp(allowInput = false) {
  const existing = await callApp({ method: 'status' });
  if (existing.ok) return allowInput ? callApp({ method: 'enable' }) : existing;
  if (existing.error?.code !== 'not_running') return existing;
  await new Promise((resolve, reject) => {
    const child = spawn(join(root, 'dist', 'AgentMouse.exe'), [], { cwd: homedir(), detached: true, stdio: 'ignore', windowsHide: false });
    child.once('error', reject);
    child.once('spawn', () => { child.unref(); resolve(); });
  });
  const deadline = Date.now() + 5000;
  while (true) {
    const res = await callApp({ method: allowInput ? 'enable' : 'status' });
    if (res.ok || !['not_running', 'input_monitor_unavailable'].includes(res.error?.code) || Date.now() >= deadline) return res;
    await new Promise(done => setTimeout(done, 50));
  }
}

function writeLine(output, text) {
  return new Promise(resolve => {
    if (!output || output.destroyed || output.writableEnded) { resolve(false); return; }
    let settled = false;
    const finish = ok => {
      if (settled) return;
      settled = true;
      output.removeListener?.('drain', onDrain);
      output.removeListener?.('error', onErr);
      output.removeListener?.('close', onClose);
      resolve(ok);
    };
    const onDrain = () => finish(true);
    const onErr = () => finish(false);
    const onClose = () => finish(false);
    try {
      const ok = output.write(text);
      if (ok !== false) { resolve(true); return; }
      output.once?.('drain', onDrain);
      output.once?.('error', onErr);
      output.once?.('close', onClose);
    } catch {
      finish(false);
    }
  });
}

export function serve({ input = process.stdin, output = process.stdout, errorOutput = process.stderr, call = callApp } = {}) {
  let usedInput = false, usedCapture = false, closed = false, cleanup;
  const inputMethods = new Set(['move', 'hover', 'click', 'scroll', 'drag', 'type', 'key', 'scroll_find']);
  const handle = createHandler(async request => {
    const capturesWindow = request.method === 'read_text' || (request.method === 'observe' && request.capture === 'window');
    if (closed && (inputMethods.has(request.method) || request.method === 'open' || capturesWindow)) return { ok: false, error: { code: 'session_closed', message: 'MCP connection is closed.' } };
    if (inputMethods.has(request.method)) usedInput = true;
    if (request.method === 'open' && request.allowInput === true) usedInput = true;
    if (capturesWindow) usedCapture = true;
    const response = await call(request);
    if (closed && request.method === 'open' && request.allowInput === true) { await call({ method: 'pause' }); return { ok: false, error: { code: 'session_closed', message: 'Session closed during enable; controller was paused.' } }; }
    if (request.method === 'pause' && response.ok) { usedInput = false; usedCapture = false; }
    return response;
  });
  input.on?.('error', err => { logDiagnostic('stdin-error', err?.message || 'stdin error', err); });
  output.on?.('error', err => { logDiagnostic('stdout-error', err?.message || 'stdout error', err); });
  const lines = createInterface({ input, crlfDelay: Infinity });
  function release() {
    closed = true;
    return cleanup ??= (usedInput || usedCapture ? Promise.resolve().then(() => call({ method: usedInput ? 'pause' : 'release_capture' })).catch(() => {}) : Promise.resolve()).finally(() => {
      for (const conn of pipePool.values()) conn.close();
      pipePool.clear();
    });
  }
  let queue = Promise.resolve();
  lines.on('line', line => {
    const respond = async () => {
      let response;
      try {
        if (line.length > 128 * 1024) throw new Error('Request too large');
        response = await handle(JSON.parse(line));
      } catch { response = { jsonrpc: '2.0', id: null, error: { code: -32700, message: 'Invalid JSON or request too large' } }; }
      if (response) await writeLine(output, `${JSON.stringify(response)}\n`);
    };
    let priorityPause = false;
    try { const request = JSON.parse(line); priorityPause = request.method === 'tools/call' && request.params?.name === 'pointer_pause'; } catch {}
    if (priorityPause) respond().catch(error => { logDiagnostic('respond-error', error?.message || String(error), error); errorOutput.write(`${error.message}\n`); });
    else queue = queue.then(respond).catch(error => { logDiagnostic('queue-error', error?.message || String(error), error); errorOutput.write(`${error.message}\n`); });
  });
  const finished = new Promise(resolve => { lines.once('close', async () => { await release(); await queue; resolve(); }); });
  return { release, finished };
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const { browserRouter } = await import('./browser-router.mjs');
  const server = serve({ call: browserRouter(callApp) });
  process.on('unhandledRejection', reason => {
    logDiagnostic('unhandledRejection', reason?.message || String(reason), reason);
    try { process.stderr.write(`AgentMouse MCP unhandledRejection: ${reason?.message || reason}\n`); } catch {}
  });
  process.on('uncaughtException', error => {
    logDiagnostic('uncaughtException', error?.message || String(error), error);
    try { process.stderr.write(`AgentMouse MCP uncaughtException: ${error?.message || error}\n`); } catch {}
    if (error?.code === 'EPIPE' && process.stdout?.destroyed) {
      server.release().finally(() => process.exit(0));
    }
  });
  for (const signal of ['SIGINT', 'SIGTERM']) process.once(signal, () => { server.release().finally(() => process.exit(0)); });
}
