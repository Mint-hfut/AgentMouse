import { execFile, spawn } from 'node:child_process';
import { connect as connectPipe } from 'node:net';
import { createInterface } from 'node:readline';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { dirname, join } from 'node:path';
import { existsSync, readFileSync } from 'node:fs';

const root = dirname(fileURLToPath(import.meta.url));
const version = existsSync(join(root, 'package.json')) ? JSON.parse(readFileSync(join(root, 'package.json'), 'utf8')).version : 'source';
const integer = { type: 'integer', minimum: -100000, maximum: 100000 };
const observation = { type: 'string', description: 'Fresh observationId returned by pointer_observe or pointer_read_text. Valid for 5 minutes; pass keepObservation=true to reuse up to 200 actions while the window has not changed.' };
const windowAddress = { type: 'string', description: 'Exact intended windowId from pointer_list_windows; must match the observed target. Never substitute the foreground app.' };
const pathPoint = { type: 'object', properties: { x: integer, y: integer }, required: ['x', 'y'], additionalProperties: false };
const modifiersProp = { type: 'array', maxItems: 4, items: { type: 'string', enum: ['ctrl', 'shift', 'alt', 'win', 'control', 'meta'] }, description: 'Virtual modifier keys held only for the target window/tab during this action.' };
const humanizeProp = { type: 'boolean', default: false, description: 'Use human-like minimum-jerk motion, micro-jitter, small overshoot/correction and realistic timing (ideal for sliders/CAPTCHAs).' };
const keepProp = { type: 'boolean', default: false, description: 'Keep the observationId active for consecutive actions on the same unchanged window (up to 1000 uses within 30 minutes).' };
const verifyProp = { type: 'boolean', default: false, description: 'Fast (~60ms, zero image tokens) pixel-diff check before/after action; returns screenChanged, localChanged (around target point), and emits a warning if unchanged.' };
const regionProp = { type: 'object', properties: { x: integer, y: integer, width: { type: 'integer', minimum: 16, maximum: 50000 }, height: { type: 'integer', minimum: 16, maximum: 50000 } }, required: ['x', 'y', 'width', 'height'], additionalProperties: false, description: 'Optional crop region {x,y,width,height} in physical pixels (relative to window origin when regionSpace="window", or screen pixels when regionSpace="screen").' };
const regionSpaceProp = { type: 'string', enum: ['window', 'screen'], default: 'window', description: 'Coordinate origin for region: "window" (offset from captured window top-left) or "screen" (physical screen pixels).' };
const buttons = ['left', 'right', 'middle', 'x1', 'x2'];

const tools = [
  ['open', 'Open the local controller without requesting foreground activation. Starts paused by default. Set allowInput=true only when the user explicitly authorizes AgentMouse input for the current task; this enables the controller after input monitoring is ready. Pause still stops input.', { allowInput: { type: 'boolean', default: false } }, []],
  ['status', 'Read arming state, backend, capabilities and compatibility limits.', {}, []],
  ['list_windows', 'Read window inventory, including minimized/hidden app windows: HWND, PID, owner, class, physical bounds, foreground, front-to-back zOrder and overlapping windows above. A running tray app may have no listed window; check pointer_list_apps before launching anything.', {}, []],
  ['list_apps', 'Find running app processes by name/title, even when minimized, hidden or in the tray. Check before launching/relaunching. WeChat/Weixin/微信 aliases are supported. Read-only; does not start or activate apps.', { query: { type: 'string' } }, ['query']],
  ['inspect_window', 'Read the named native window accessibility tree (control names, roles and bounds) and window layers. Bounded read-only UIAutomation in an isolated process; never focuses, invokes or types. Some custom apps expose little/no tree. These nodes cannot authorize a mouse action; observe a real image before input.', { windowId: windowAddress }, ['windowId']],
  ['observe', 'Observe a real background window with windowId (defaults to capture=window), or the whole visible desktop without a windowId. Defaults to maxDimension=1280 to save tokens; supports format="jpeg"|"png", region crop (window or screen physical pixels), and local Windows OCR (ocr=true, screenshot=false for zero image tokens).', { screenshot: { type: 'boolean', default: true }, windowId: { type: 'string', description: 'Window ID from pointer_list_windows.' }, capture: { type: 'string', enum: ['desktop', 'window'], default: 'desktop' }, maxDimension: { type: 'integer', minimum: 200, maximum: 4096, default: 1280 }, format: { type: 'string', enum: ['png', 'jpeg'], default: 'png' }, region: regionProp, regionSpace: regionSpaceProp, ocr: { type: 'boolean', default: false }, query: { type: 'string' } }, []],
  ['read_text', 'Run fast local Windows OCR (auto-tiled for large windows, Chinese/English/digits) on a background native window without sending any screenshot image (saves ~95% tokens). Returns direct physical screen (x,y) coordinates ready for pointer_click plus a 5-minute observationId.', { windowId: windowAddress, query: { type: 'string', description: 'Optional substring to match (case/space-insensitive). Omit to list all visible text lines with coordinates.' }, region: regionProp, regionSpace: regionSpaceProp }, ['windowId']],
  ['scroll_find', 'Scroll a background native window list and run local Windows OCR after each step until query text appears (or list ends). Returns direct physical screen (x,y) coordinates + usable observationId in ONE tool call with zero screenshots.', { windowId: windowAddress, query: { type: 'string' }, x: integer, y: integer, delta: { type: 'integer', minimum: -2400, maximum: 2400, default: -360 }, maxScrolls: { type: 'integer', minimum: 1, maximum: 30, default: 12 }, delayMs: { type: 'integer', minimum: 80, maximum: 1500, default: 220 }, region: regionProp, regionSpace: regionSpaceProp }, ['windowId', 'query', 'x', 'y']],
  ['move', 'Without observationId, update only the invisible Agent coordinates. With observationId and matching windowId (native or browser:), perform background hover/motion along optional path/duration without moving the real cursor.', { x: integer, y: integer, observationId: observation, windowId: windowAddress, durationMs: { type: 'integer', minimum: 0, maximum: 5000, default: 0 }, path: { type: 'array', items: pathPoint, maxItems: 128 }, modifiers: modifiersProp, humanize: humanizeProp, keepObservation: keepProp }, ['x', 'y']],
  ['click', 'Background click/double-click/triple-click/long-press on any button (left/right/middle/x1/x2) with optional virtual modifiers, humanized timing and default verify=true localized+window pixel-diff confirmation.', { windowId: windowAddress, observationId: observation, x: integer, y: integer, button: { type: 'string', enum: buttons, default: 'left' }, clickCount: { type: 'integer', minimum: 1, maximum: 3, default: 1 }, holdMs: { type: 'integer', minimum: 0, maximum: 5000, default: 0 }, modifiers: modifiersProp, humanize: humanizeProp, keepObservation: keepProp, verify: { ...verifyProp, default: true } }, ['windowId', 'observationId', 'x', 'y']],
  ['drag', 'Background intra-window drag (sliders, CAPTCHAs, selection, scrollbar drag): press, move along optional intermediate path, then release. Set humanize=true for natural acceleration, micro-jitter and overshoot. Does not move the real pointer.', { windowId: windowAddress, observationId: observation, x: integer, y: integer, toX: integer, toY: integer, button: { type: 'string', enum: ['left', 'right', 'middle'], default: 'left' }, durationMs: { type: 'integer', minimum: 50, maximum: 10000, default: 400 }, path: { type: 'array', items: pathPoint, maxItems: 128, description: 'Optional intermediate points between x/y and toX/toY.' }, modifiers: modifiersProp, humanize: humanizeProp, keepObservation: keepProp, verify: verifyProp }, ['windowId', 'observationId', 'x', 'y', 'toX', 'toY']],
  ['scroll', 'Background vertical (delta) and/or horizontal (deltaX) wheel at coordinates in any protected native window or browser tab. Negative delta scrolls down, positive up; 120 is one notch. Defaults to verify=true for standalone scrolls.', { windowId: windowAddress, observationId: observation, x: integer, y: integer, delta: { type: 'integer', minimum: -12000, maximum: 12000, default: 0 }, deltaX: { type: 'integer', minimum: -12000, maximum: 12000, default: 0 }, modifiers: modifiersProp, humanize: humanizeProp, keepObservation: keepProp, verify: { ...verifyProp, default: true } }, ['windowId', 'observationId', 'x', 'y']],
  ['type', 'Type Unicode text (including Chinese/emoji) directly into a background native window (e.g. WeChat/Qt/Win32/Chrome) or browser tab without activating it. Defaults to verify=true (localized crop diff around click/caret point + local OCR text check, immune to sidebar animations/ads) so missed focus immediately returns localChanged=false, textVerified=false, businessResultVerified=false + warning.', { windowId: windowAddress, text: { type: 'string' }, x: integer, y: integer, newline: { type: 'string', enum: ['shift+enter', 'enter', 'char'], default: 'shift+enter' }, intervalMs: { type: 'integer', minimum: 0, maximum: 1000, default: 0 }, humanize: humanizeProp, verify: { ...verifyProp, default: true } }, ['windowId', 'text']],
  ['key', 'Send a key or shortcut combo (e.g. Enter, ctrl+a, ctrl+plus, ctrl+Enter, Backspace, Tab, ArrowDown, F5) directly to a background native window or browser tab using virtual modifiers. Defaults to verify=true (localChanged + screenChanged).', { windowId: windowAddress, key: { type: 'string' }, keys: { type: 'array', items: { type: 'string' }, maxItems: 50 }, x: integer, y: integer, modifiers: modifiersProp, repeat: { type: 'integer', minimum: 1, maximum: 100, default: 1 }, intervalMs: { type: 'integer', minimum: 0, maximum: 1000, default: 0 }, humanize: humanizeProp, verify: { ...verifyProp, default: true } }, ['windowId']],
  ['pause', 'Immediately request input pause. Cannot be used to enable input.', {}, []],
].map(([method, description, properties, required]) => ({
  name: `pointer_${method}`, description,
  inputSchema: { type: 'object', properties, required, additionalProperties: false },
}));

function validArgument(schema, value) {
  if (schema.type === 'array') return Array.isArray(value) && (schema.maxItems === undefined || value.length <= schema.maxItems) && value.every(item => validArgument(schema.items, item));
  if (schema.type === 'object') return !!value && typeof value === 'object' && !Array.isArray(value) && schema.required.every(key => Object.hasOwn(value, key)) && Object.keys(value).every(key => Object.hasOwn(schema.properties, key) && validArgument(schema.properties[key], value[key]));
  const type = schema.type === 'integer' ? Number.isSafeInteger(value) : typeof value === schema.type;
  return type && (!schema.enum || schema.enum.includes(value)) && (schema.minimum === undefined || value >= schema.minimum) && (schema.maximum === undefined || value <= schema.maximum);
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
  return async function handle(request) {
    const id = request?.id ?? null;
    const error = (code, message) => ({ jsonrpc: '2.0', id, error: { code, message } });
    if (!request || request.jsonrpc !== '2.0' || typeof request.method !== 'string' || Array.isArray(request)) return error(-32600, 'Invalid Request');
    if (!Object.hasOwn(request, 'id')) return null;
    if (typeof id !== 'number' && typeof id !== 'string') return error(-32600, 'Invalid request id');
    const reply = result => ({ jsonrpc: '2.0', id, result });
    if (request.method === 'initialize') {
      if (initialized) return error(-32600, 'Already initialized');
      const versions = ['2024-11-05', '2025-03-26', '2025-06-18', '2025-11-25'];
      const requested = request.params?.protocolVersion;
      if (typeof requested !== 'string') return error(-32602, 'Missing protocolVersion');
      initialized = true;
      return reply({ protocolVersion: versions.includes(requested) ? requested : '2025-06-18', capabilities: { tools: {} }, serverInfo: { name: 'agentmouse', version } });
    }
    if (!initialized) return error(-32000, 'Initialize first');
    if (request.method === 'ping') return reply({});
    if (request.method === 'tools/list') return reply({ tools });
    if (request.method !== 'tools/call') return error(-32601, 'Method not found');
    const tool = tools.find(tool => tool.name === request.params?.name);
    if (!tool) return error(-32602, 'Unknown tool');
    let args = request.params.arguments ?? {};
    if (!args || Array.isArray(args) || typeof args !== 'object') return error(-32602, 'arguments must be an object');
    if (!validArgument(tool.inputSchema, args)) return error(-32602, 'Invalid arguments: check required fields, types, coordinate ranges and path length.');
    if (tool.name === 'pointer_scroll' && !(args.delta || args.deltaX)) return error(-32602, 'Invalid arguments: scroll requires a non-zero delta or deltaX.');
    if (tool.name === 'pointer_key' && !args.key && !args.keys?.length) return error(-32602, 'Invalid arguments: pointer_key requires key or keys.');
    try {
      if (tool.name === 'pointer_observe') args = { ...args, capture: args.capture ?? (args.windowId ? 'window' : 'desktop') };
      if (['pointer_click', 'pointer_drag', 'pointer_scroll'].includes(tool.name) || (tool.name === 'pointer_move' && args.observationId)) {
        const observed = observations.get(args.observationId);
        if (observed?.windowId && observed.windowId !== args.windowId) return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify({ code: 'wrong_target', message: 'The intended windowId differs from the observed window. No input was sent.' }) }] });
        if (observed?.inputAllowed === false) return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify({ code: 'unverified_frame', message: 'No new target frame after previous input. Stop and inspect; do not retry or click the foreground app.' }) }] });
      }
      if (tool.name === 'pointer_observe' || tool.name === 'pointer_read_text' || tool.name === 'pointer_scroll_find') observations.clear();
      if (tool.name === 'pointer_pause') verifiedStatus = null;
      if (tool.name === 'pointer_drag' || (tool.name === 'pointer_click' && (args.clickCount > 1 || args.holdMs > 0))) {
        const controller = await controllerStatus();
        if (!controller.ok) return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify(controller.error) }] });
        if (controller.result?.windowMessageGestures !== true) return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify({ code: 'upgrade_required', message: 'Restart the updated controller before using drag/double-click/hold gestures.' }) }] });
      }
      if (tool.name === 'pointer_observe' && args.capture === 'window') {
        const controller = await controllerStatus();
        if (!controller.ok) return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify(controller.error) }] });
        if (!args.windowId?.startsWith('browser:') && (controller.result?.windowIdentityGuard !== true || controller.result?.postActionFrameGuard !== true || controller.result?.targetQuarantine !== true || controller.result?.isolatedWindowCapture !== true)) return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify({ code: 'upgrade_required', message: 'Close the older AgentMouse controller and open the capture-isolated build before native screenshots.' }) }] });
        if (controller.result?.backgroundWindowCapture !== true) return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify({ code: 'upgrade_required', message: 'The running controller does not support real background capture. Close the old AgentMouse controller and reopen the updated version; no desktop-crop fallback was used.' }) }] });
      }
      const response = await call({ method: tool.name.slice('pointer_'.length), ...args });
      if (!response.ok) return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify(response.error) }] });
      const value = response.result;
      if (['pointer_observe', 'pointer_read_text', 'pointer_scroll_find'].includes(tool.name) && value?.observationId) observations.set(value.observationId, { windowId: value.window?.windowId || args.windowId, inputAllowed: value.inputAllowed ?? true });
      const screenshot = value?.screenshot;
      if (tool.name === 'pointer_observe' && args.capture === 'window' && args.screenshot !== false && (value?.scope !== 'window' || !['Windows.Graphics.Capture', 'Chrome.Debugger'].includes(screenshot?.captureMethod) || !screenshot?.data)) return reply({ isError: true, content: [{ type: 'text', text: JSON.stringify({ code: 'background_capture_missing', message: 'A real background image was required; no screen-crop or image-free fallback is accepted.' }) }] });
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
    if (this.socket) { try { this.socket.destroy(); } catch {} this.socket = null; }
  }
  open() {
    if (this.socket && !this.socket.destroyed) return Promise.resolve(this.socket);
    return new Promise((resolve, reject) => {
      const socket = connectPipe('\\\\.\\pipe\\' + this.name);
      socket.setEncoding('utf8');
      const onError = error => {
        if (error.code === 'ENOENT') reject(Object.assign(new Error('AgentMouse 控制器尚未启动。请直接调用 MCP 工具 pointer_open(allow_input=true)（Core 版 allowInput=true）自动启动，切勿搜索磁盘或手动运行 AgentMouse.exe。'), { code: 'not_running' }));
        else reject(error);
      };
      socket.once('error', onError);
      socket.once('connect', () => {
        socket.removeListener('error', onError);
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
        const drop = err => {
          if (this.socket === socket) this.socket = null;
          this.verifiedStatus = null;
          const cur = this.inflight; this.inflight = null;
          if (cur) cur.reject(err || new Error('Pipe disconnected'));
        };
        socket.on('error', drop);
        socket.on('close', () => drop(new Error('Pipe closed')));
        resolve(socket);
      });
    });
  }
  async sendOnce(payload, timeoutMs = 15000) {
    const socket = await this.open();
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        if (this.inflight?.reject === fail) this.inflight = null;
        this.close();
        reject(Object.assign(new Error('响应超时，动作结果未知。请先观察，不要自动重试。'), { code: 'response_timeout' }));
      }, timeoutMs);
      const done = line => { clearTimeout(timer); try { resolve(JSON.parse(line)); } catch { reject(new Error('Invalid app response')); } };
      const fail = err => { clearTimeout(timer); reject(err); };
      this.inflight = { resolve: done, reject: fail };
      try {
        socket.write(payload + '\n', err => { if (err) { this.inflight = null; fail(err); } });
      } catch (err) {
        this.inflight = null; fail(err);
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
    const child = spawn(join(root, 'dist', 'AgentMouse.exe'), [], { detached: true, stdio: 'ignore', windowsHide: false });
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

export function serve({ input = process.stdin, output = process.stdout, errorOutput = process.stderr, call = callApp } = {}) {
  let usedInput = false, usedCapture = false, closed = false, cleanup;
  const inputMethods = new Set(['move', 'hover', 'click', 'scroll', 'drag', 'type', 'key', 'scroll_find']);
  const handle = createHandler(async request => {
    if (closed && (inputMethods.has(request.method) || request.method === 'open' || (request.method === 'observe' && request.capture === 'window'))) return { ok: false, error: { code: 'session_closed', message: 'MCP connection is closed.' } };
    if (inputMethods.has(request.method)) usedInput = true;
    if (request.method === 'open' && request.allowInput === true) usedInput = true;
    if (request.method === 'observe' && request.capture === 'window') usedCapture = true;
    const response = await call(request);
    if (closed && request.method === 'open' && request.allowInput === true) { await call({ method: 'pause' }); return { ok: false, error: { code: 'session_closed', message: 'Session closed during enable; controller was paused.' } }; }
    if (request.method === 'pause' && response.ok) { usedInput = false; usedCapture = false; }
    return response;
  });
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
      if (response) output.write(`${JSON.stringify(response)}\n`);
    };
    let priorityPause = false;
    try { const request = JSON.parse(line); priorityPause = request.method === 'tools/call' && request.params?.name === 'pointer_pause'; } catch {}
    if (priorityPause) respond().catch(error => { errorOutput.write(`${error.message}\n`); });
    else queue = queue.then(respond).catch(error => { errorOutput.write(`${error.message}\n`); });
  });
  const finished = new Promise(resolve => { lines.once('close', async () => { await release(); await queue; resolve(); }); });
  return { release, finished };
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const { browserRouter } = await import('./browser-router.mjs');
  const server = serve({ call: browserRouter(callApp) });
  for (const signal of ['SIGINT', 'SIGTERM']) process.once(signal, () => { server.release().finally(() => process.exit(0)); });
}
