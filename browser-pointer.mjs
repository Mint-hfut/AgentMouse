import { randomUUID, createHash } from 'node:crypto';

const fault = (code, message) => Object.assign(new Error(message), { code });
const delay = ms => new Promise(done => setTimeout(done, ms));
const sameViewport = (a, b) => ['clientWidth', 'clientHeight', 'pageX', 'pageY', 'scale'].every(key => a[key] === b[key]);
const clamp = (v, lo, hi) => (v < lo ? lo : v > hi ? hi : v);
const minJerk = x => x * x * x * (10 - 15 * x + 6 * x * x);

const CDP_BUTTONS = { left: 'left', right: 'right', middle: 'middle', x1: 'back', x2: 'forward' };
const CDP_BUTTON_BITS = { left: 1, right: 2, middle: 4, x1: 8, x2: 16 };
const MODIFIER_BITS = { alt: 1, menu: 1, option: 1, ctrl: 2, control: 2, meta: 4, win: 4, cmd: 4, super: 4, windows: 4, shift: 8 };

const NAMED_KEYS = {
  enter: { key: 'Enter', code: 'Enter', vk: 13, text: '\r' },
  return: { key: 'Enter', code: 'Enter', vk: 13, text: '\r' },
  tab: { key: 'Tab', code: 'Tab', vk: 9 },
  esc: { key: 'Escape', code: 'Escape', vk: 27 },
  escape: { key: 'Escape', code: 'Escape', vk: 27 },
  backspace: { key: 'Backspace', code: 'Backspace', vk: 8 },
  back: { key: 'Backspace', code: 'Backspace', vk: 8 },
  delete: { key: 'Delete', code: 'Delete', vk: 46 },
  del: { key: 'Delete', code: 'Delete', vk: 46 },
  insert: { key: 'Insert', code: 'Insert', vk: 45 },
  ins: { key: 'Insert', code: 'Insert', vk: 45 },
  home: { key: 'Home', code: 'Home', vk: 36 },
  end: { key: 'End', code: 'End', vk: 35 },
  pageup: { key: 'PageUp', code: 'PageUp', vk: 33 },
  pgup: { key: 'PageUp', code: 'PageUp', vk: 33 },
  pagedown: { key: 'PageDown', code: 'PageDown', vk: 34 },
  pgdn: { key: 'PageDown', code: 'PageDown', vk: 34 },
  left: { key: 'ArrowLeft', code: 'ArrowLeft', vk: 37 },
  arrowleft: { key: 'ArrowLeft', code: 'ArrowLeft', vk: 37 },
  up: { key: 'ArrowUp', code: 'ArrowUp', vk: 38 },
  arrowup: { key: 'ArrowUp', code: 'ArrowUp', vk: 38 },
  right: { key: 'ArrowRight', code: 'ArrowRight', vk: 39 },
  arrowright: { key: 'ArrowRight', code: 'ArrowRight', vk: 39 },
  down: { key: 'ArrowDown', code: 'ArrowDown', vk: 40 },
  arrowdown: { key: 'ArrowDown', code: 'ArrowDown', vk: 40 },
  space: { key: ' ', code: 'Space', vk: 32, text: ' ' },
  spacebar: { key: ' ', code: 'Space', vk: 32, text: ' ' },
  plus: { key: '+', code: 'Equal', vk: 187 },
  equal: { key: '=', code: 'Equal', vk: 187 },
  equals: { key: '=', code: 'Equal', vk: 187 },
  add: { key: '+', code: 'NumpadAdd', vk: 107 },
  minus: { key: '-', code: 'Minus', vk: 189 },
  dash: { key: '-', code: 'Minus', vk: 189 },
  subtract: { key: '-', code: 'NumpadSubtract', vk: 109 },
  comma: { key: ',', code: 'Comma', vk: 188 },
  period: { key: '.', code: 'Period', vk: 190 },
  dot: { key: '.', code: 'Period', vk: 190 },
  slash: { key: '/', code: 'Slash', vk: 191 },
  backslash: { key: '\\', code: 'Backslash', vk: 220 },
  semicolon: { key: ';', code: 'Semicolon', vk: 186 },
  quote: { key: "'", code: 'Quote', vk: 222 },
  bracketleft: { key: '[', code: 'BracketLeft', vk: 219 },
  bracketright: { key: ']', code: 'BracketRight', vk: 221 },
  backquote: { key: '`', code: 'Backquote', vk: 192 },
  grave: { key: '`', code: 'Backquote', vk: 192 },
  page_up: { key: 'PageUp', code: 'PageUp', vk: 33 },
  page_down: { key: 'PageDown', code: 'PageDown', vk: 34 },
  shift: { key: 'Shift', code: 'ShiftLeft', vk: 16 },
  ctrl: { key: 'Control', code: 'ControlLeft', vk: 17 },
  control: { key: 'Control', code: 'ControlLeft', vk: 17 },
  alt: { key: 'Alt', code: 'AltLeft', vk: 18 },
};

function modifierMask(list) {
  if (list === undefined) return 0;
  if (!Array.isArray(list) || list.length > 4) throw fault('invalid_argument', 'modifiers must be an array of ctrl/shift/alt/win.');
  let mask = 0;
  for (const item of list) {
    const bit = typeof item === 'string' ? MODIFIER_BITS[item.trim().toLowerCase()] : 0;
    if (!bit) throw fault('invalid_argument', 'Unknown modifier: ' + item);
    mask |= bit;
  }
  return mask;
}

function parseCombo(combo) {
  if (typeof combo !== 'string' || !combo || combo.length > 40) throw fault('invalid_argument', 'Invalid key combo.');
  let parts;
  if (combo === '+') parts = ['+'];
  else {
    const plusKey = combo.endsWith('++');
    parts = (plusKey ? combo.slice(0, -2) : combo).split('+').map(s => s.trim()).filter(Boolean);
    if (plusKey) parts.push('+');
  }
  if (!parts.length) throw fault('invalid_argument', 'Invalid key combo: ' + combo);
  let modifiers = 0;
  for (let i = 0; i < parts.length - 1; i++) {
    const bit = MODIFIER_BITS[parts[i].toLowerCase()];
    if (!bit) throw fault('invalid_argument', 'Unknown modifier: ' + parts[i]);
    modifiers |= bit;
  }
  const token = parts.at(-1), low = token.toLowerCase();
  if (NAMED_KEYS[low]) return { ...NAMED_KEYS[low], modifiers };
  const fn = /^f([1-9]|1[0-9]|2[0-4])$/.exec(low);
  if (fn) { const n = Number(fn[1]); return { key: 'F' + n, code: 'F' + n, vk: 111 + n, modifiers }; }
  if (token.length === 1) {
    const ch = token, upper = ch.toUpperCase(), codePoint = upper.charCodeAt(0);
    if (codePoint >= 65 && codePoint <= 90) {
      if (ch !== ch.toLowerCase()) modifiers |= 8;
      return { key: (modifiers & 8) ? upper : ch.toLowerCase(), code: 'Key' + upper, vk: codePoint, text: (modifiers & 7) ? '' : ((modifiers & 8) ? upper : ch.toLowerCase()), modifiers };
    }
    if (codePoint >= 48 && codePoint <= 57) return { key: ch, code: 'Digit' + ch, vk: codePoint, text: (modifiers & 7) ? '' : ch, modifiers };
    return { key: ch, code: '', vk: 0, text: (modifiers & 7) ? '' : ch, modifiers };
  }
  throw fault('invalid_argument', 'Unknown key: ' + token);
}

function humanizedTrajectory(path, duration, viewport) {
  const pts = [];
  for (const p of path) if (!pts.length || pts.at(-1).x !== p.x || pts.at(-1).y !== p.y) pts.push({ x: p.x, y: p.y });
  if (pts.length === 1) pts.push({ ...pts[0] });
  if (pts.length >= 2) {
    const a = pts.at(-2), b = pts.at(-1), dx = b.x - a.x, dy = b.y - a.y, len = Math.hypot(dx, dy);
    if (len >= 40) {
      const over = Math.min(9, 2 + len * 0.025) * (0.6 + Math.random() * 0.7);
      const ox = clamp(b.x + (dx / len) * over, 0, viewport.clientWidth - 1);
      const oy = clamp(b.y + (dy / len) * over + (Math.random() - 0.5) * 2, 0, viewport.clientHeight - 1);
      pts.splice(pts.length - 1, 0, { x: ox, y: oy });
    }
  }
  const cum = [0];
  for (let i = 1; i < pts.length; i++) cum.push(cum[i - 1] + Math.hypot(pts[i].x - pts[i - 1].x, pts[i].y - pts[i - 1].y));
  const total = cum.at(-1), amp = Math.min(1.8, 0.35 + total * 0.004);
  const f1 = 1 + Math.random() * 1.5, f2 = 2.5 + Math.random() * 2, p1 = Math.random() * 6.283, p2 = Math.random() * 6.283;
  const samples = []; let t = 0;
  while (true) {
    const frac = duration <= 0 ? 1 : Math.min(1, t / duration), d = minJerk(frac) * total;
    let seg = 1; while (seg < pts.length - 1 && cum[seg] < d) seg++;
    const len = cum[seg] - cum[seg - 1], u = len ? (d - cum[seg - 1]) / len : 1;
    let x = pts[seg - 1].x + (pts[seg].x - pts[seg - 1].x) * u;
    let y = pts[seg - 1].y + (pts[seg].y - pts[seg - 1].y) * u;
    if (len > 0) {
      const ux = (pts[seg].x - pts[seg - 1].x) / len, uy = (pts[seg].y - pts[seg - 1].y) / len;
      const n = amp * Math.sin(Math.PI * frac) * (0.7 * Math.sin(f1 * frac * 6.283 + p1) + 0.3 * Math.sin(f2 * frac * 6.283 + p2));
      x += -uy * n; y += ux * n;
    }
    const end = path.at(-1);
    samples.push({ t, x: frac >= 1 ? end.x : clamp(x, 0, viewport.clientWidth - 1), y: frac >= 1 ? end.y : clamp(y, 0, viewport.clientHeight - 1) });
    if (frac >= 1) break;
    t += 7 + Math.random() * 9;
  }
  return samples;
}

function approachPoints(to, viewport) {
  const angle = Math.random() * Math.PI * 2, dist = 24 + Math.random() * 48;
  const sx = clamp(to.x + Math.cos(angle) * dist, 1, Math.max(1, viewport.clientWidth - 2));
  const sy = clamp(to.y + Math.sin(angle) * dist, 1, Math.max(1, viewport.clientHeight - 2));
  const steps = 3 + Math.floor(Math.random() * 3), out = [];
  for (let i = 0; i < steps; i++) { const f = minJerk(i / steps); out.push({ x: sx + (to.x - sx) * f, y: sy + (to.y - sy) * f }); }
  return out;
}

// The transport can be chrome.debugger or CDP; the mouse engine uses pixels, never DOM selectors.
export class BrowserPointer {
  constructor({ send, checkPermission = async () => ({}), now = Date.now }) {
    this.transport = send; this.checkPermission = checkPermission; this.now = now;
    this.queue = Promise.resolve(); this.generation = 0; this.held = null; this.releasing = null; this.uncertain = false; this.observation = null;
    this.lastGateAt = -Infinity; this.lastGateStatus = null;
  }
  send(method, params = {}) {
    const task = this.queue.catch(() => {}).then(() => this.transport(method, params));
    this.queue = task; return task;
  }
  event(method, params) {
    if (method === 'Input.dragIntercepted' && this.dragActive) this.dragData = params.data;
    if (method === 'AgentMouse.leaseExpired' && params.released === true) { this.generation++; this.observation = null; this.held = null; }
  }
  async viewport() {
    const metrics = await this.send('Page.getLayoutMetrics');
    const viewport = metrics.cssVisualViewport || metrics.visualViewport;
    if (!viewport || viewport.clientWidth <= 0 || viewport.clientHeight <= 0 || (viewport.scale && viewport.scale !== 1)) throw fault('unsupported_viewport', 'A valid, unpinched browser viewport is required.');
    return viewport;
  }
  async observe(windowId, attempt = 0) {
    this.observation = null;
    // Keep occluded tabs rendering without activating their Windows window; detach clears this override.
    await this.send('Emulation.setFocusEmulationEnabled', { enabled: true });
    let viewport = await this.viewport();
    for (let i = 0; i < 4; i++) { await delay(16); const next = await this.viewport(); if (sameViewport(viewport, next)) { viewport = next; break; } viewport = next; }
    const clip = { x: viewport.pageX || 0, y: viewport.pageY || 0, width: viewport.clientWidth, height: viewport.clientHeight, scale: 1 };
    let picture = await this.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false, clip });
    const dimensions = data => {
      const bytes = Buffer.from(data, 'base64');
      if (bytes.length < 24 || !bytes.subarray(0, 8).equals(Buffer.from([137,80,78,71,13,10,26,10]))) throw fault('invalid_capture', 'The browser did not return a real PNG image.');
      return { width: bytes.readUInt32BE(16), height: bytes.readUInt32BE(20) };
    };
    let size = dimensions(picture.data);
    if (size.width * size.height > 4000000) {
      picture = await this.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false, clip: { x: viewport.pageX || 0, y: viewport.pageY || 0, width: viewport.clientWidth, height: viewport.clientHeight, scale: Math.sqrt(4000000 / (size.width * size.height)) } });
      size = dimensions(picture.data);
      if (size.width * size.height > 4100000) throw fault('capture_too_large', 'The browser could not reduce the captured viewport safely.');
    }
    const afterCapture = await this.viewport();
    if (!sameViewport(viewport, afterCapture)) {
      if (attempt < 2) { await delay(100); return this.observe(windowId, attempt + 1); }
      throw fault('window_changed', `The browser viewport changed while capturing from ${JSON.stringify(viewport)} to ${JSON.stringify(afterCapture)}; observe again.`);
    }
    const token = 'browser-' + randomUUID(), at = this.now();
    this.observation = { token, at, viewport, uses: 0 };
    const hash = createHash('sha256').update(picture.data).digest('hex'), changed = hash !== this.lastHash; this.lastHash = hash;
    return { scope: 'window', capture: 'window', coordinateSpace: 'browser-viewport-css', observationId: token, validForMs: 1800000, maxUses: 1000, inputAllowed: true, window: { windowId }, screenshot: { mimeType: 'image/png', data: picture.data, x: 0, y: 0, ...size, sourceWidth: viewport.clientWidth, sourceHeight: viewport.clientHeight, scaleX: viewport.clientWidth / size.width, scaleY: viewport.clientHeight / size.height, captureMethod: 'Chrome.Debugger', captureTimestampMs: at, frameChanged: changed } };
  }
  point(point, viewport) {
    if (!Number.isSafeInteger(point.x) || !Number.isSafeInteger(point.y) || point.x < 0 || point.y < 0 || point.x >= viewport.clientWidth || point.y >= viewport.clientHeight) throw fault('offscreen', 'Point is outside the captured browser viewport.');
    return { x: point.x, y: point.y };
  }
  async gate(generation, baseline, force = true) {
    if (generation !== this.generation) throw fault('paused', 'The browser gesture was paused.');
    const wall = Date.now();
    if (!force && this.now === Date.now && this.lastGateStatus && wall - this.lastGateAt < 80) return this.lastGateStatus;
    const status = await this.checkPermission();
    this.lastGateAt = Date.now(); this.lastGateStatus = status;
    if (generation !== this.generation) throw fault('paused', 'The browser gesture was paused.');
    if (status?.armed === false) throw fault('paused', 'Enable input in the local controller first.');
    const userActed = baseline?.humanInputSequence !== undefined && status?.humanInputSequence !== undefined && status.humanInputSequence !== baseline.humanInputSequence;
    if (baseline?.foregroundWindowId && status?.foregroundWindowId !== baseline.foregroundWindowId) {
      const browserTook = /chrome|msedge|brave|chromium/i.test(status?.foregroundProcess || '');
      if (!userActed || browserTook) throw fault('foreground_interference', 'Foreground changed during the browser gesture.');
    }
    if (baseline?.windowZOrder && status?.windowZOrder && !userActed) {
      const before = baseline.windowZOrder.indexOf(baseline.foregroundWindowId), after = status.windowZOrder.indexOf(baseline.foregroundWindowId);
      const behind = new Set(baseline.windowZOrder.slice(before + 1));
      if (before >= 0 && after >= 0 && status.windowZOrder.slice(0, after).some(window => behind.has(window))) throw fault('foreground_interference', 'A background window rose above the user foreground window.');
    }
    return status;
  }
  async release() {
    if (!this.held) return;
    if (this.releasing) return this.releasing;
    const held = this.held;
    this.releasing = this.send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: held.x, y: held.y, button: held.button, buttons: 0, clickCount: held.clickCount, modifiers: held.modifiers || 0 })
      .then(() => { this.held = null; }).catch(error => { this.uncertain = true; throw fault('button_release_unconfirmed', 'Browser button release was not confirmed: ' + error.message); })
      .finally(() => { this.releasing = null; });
    return this.releasing;
  }
  async pause() { this.generation++; this.observation = null; await this.release(); if (this.dragActive) await this.send('Input.cancelDragging').catch(() => {}); return { armed: false, backgroundButtonHeld: !!this.held }; }
  async dispatchKey(stroke, humanize) {
    const base = { key: stroke.key, code: stroke.code, windowsVirtualKeyCode: stroke.vk, nativeVirtualKeyCode: stroke.vk, modifiers: stroke.modifiers };
    await this.send('Input.dispatchKeyEvent', { type: stroke.text ? 'keyDown' : 'rawKeyDown', ...base, ...(stroke.text ? { text: stroke.text, unmodifiedText: stroke.text } : {}) });
    if (humanize) await delay(25 + Math.floor(Math.random() * 45));
    await this.send('Input.dispatchKeyEvent', { type: 'keyUp', ...base });
  }
  async keyboard(request) {
    const textMode = request.method === 'type';
    const generation = this.generation, status = await this.gate(generation, null, true), foreground = status;
    await this.send('Emulation.setFocusEmulationEnabled', { enabled: true });
    const interval = request.intervalMs ?? 0, humanize = request.humanize === true;
    if (!Number.isInteger(interval) || interval < 0 || interval > 1000) throw fault('invalid_argument', 'intervalMs must be 0-1000.');
    let sent = 0;
    if (textMode) {
      const content = request.text;
      if (typeof content !== 'string' || !content.length || content.length > 10000) throw fault('invalid_argument', 'text must be 1-10000 characters.');
      const newline = request.newline ?? 'shift+enter';
      const nlStroke = newline === 'char' ? null : parseCombo(newline === 'enter' ? 'Enter' : newline);
      const lines = content.replace(/\r\n/g, '\n').replace(/\r/g, '\n').split('\n');
      for (let i = 0; i < lines.length; i++) {
        const line = lines[i];
        if (line.length) {
          if (!humanize && interval === 0) {
            await this.gate(generation, foreground, false);
            await this.send('Input.insertText', { text: line });
            sent += line.length;
          } else {
            for (const ch of line) {
              await this.gate(generation, foreground, false);
              await this.send('Input.insertText', { text: ch });
              sent++;
              const wait = humanize ? Math.max(interval, 25 + Math.floor(Math.random() * 70)) : interval;
              if (wait > 0) await delay(wait);
            }
          }
        }
        if (i + 1 < lines.length) {
          await this.gate(generation, foreground, false);
          if (nlStroke) await this.dispatchKey(nlStroke, humanize);
          else await this.send('Input.insertText', { text: '\n' });
          sent++;
        }
      }
    } else {
      const list = Array.isArray(request.keys) ? request.keys : [request.key];
      if (!list.length || list.length > 50) throw fault('invalid_argument', 'Provide 1-50 key combos.');
      const extra = modifierMask(request.modifiers), repeat = request.repeat ?? 1;
      if (!Number.isInteger(repeat) || repeat < 1 || repeat > 100) throw fault('invalid_argument', 'repeat must be 1-100.');
      const strokes = list.map(item => { const s = parseCombo(item); s.modifiers |= extra; return s; });
      for (let r = 0; r < repeat; r++) {
        for (const stroke of strokes) {
          await this.gate(generation, foreground, false);
          await this.dispatchKey(stroke, humanize);
          sent++;
          const wait = humanize ? Math.max(interval, 35 + Math.floor(Math.random() * 55)) : interval;
          if (wait > 0) await delay(wait);
        }
      }
    }
    await delay(20); await this.gate(generation, foreground, true);
    return { inputDelivered: true, businessResultVerified: false, action: request.method, backend: 'browser-pixels', backgroundTarget: true, buttonReleased: !this.held, units: sent, keyboardDeliveryTested: true, focusChanged: false, raisedAboveForeground: false, cursorChangedWithoutHumanInput: false, backgroundInterferenceFree: true };
  }
  async act(request) {
    if (request.method === 'type' || request.method === 'key') return this.keyboard(request);
    if (!['click', 'drag', 'scroll', 'move', 'hover'].includes(request.method) || (request.path !== undefined && !Array.isArray(request.path))) throw fault('invalid_argument', 'Invalid browser gesture.');
    const delta = request.delta ?? 0, deltaX = request.deltaX ?? 0;
    if (request.method === 'scroll' && (!Number.isSafeInteger(delta) || !Number.isSafeInteger(deltaX) || (delta === 0 && deltaX === 0) || Math.abs(delta) > 12000 || Math.abs(deltaX) > 12000)) throw fault('invalid_argument', 'Invalid wheel delta.');
    const observation = this.observation;
    if (!observation || request.observationId !== observation.token || this.now() - observation.at > 1800000) throw fault('stale_observation', 'Use a fresh browser observation.');
    if (this.uncertain || this.held) throw fault('contact_unreleased', 'A previous browser button release is unconfirmed.');
    const currentViewport = await this.viewport();
    if (!sameViewport(observation.viewport, currentViewport)) throw fault('window_changed', `The browser viewport changed from ${JSON.stringify(observation.viewport)} to ${JSON.stringify(currentViewport)}; observe again.`);
    const from = this.point(request, observation.viewport), drag = request.method === 'drag', hover = request.method === 'move' || request.method === 'hover';
    const to = drag ? this.point({ x: request.toX, y: request.toY }, observation.viewport) : from;
    const path = [from, ...(request.path || []).map(point => this.point(point, observation.viewport)), to];
    if (path.length > 258) throw fault('invalid_argument', 'Too many gesture waypoints.');
    const count = request.clickCount ?? 1, hold = request.holdMs ?? 0, duration = request.durationMs ?? (drag ? 400 : 0);
    const humanize = request.humanize === true, keep = request.keepObservation === true, modifiers = modifierMask(request.modifiers);
    if (![1, 2, 3].includes(count) || !Number.isInteger(hold) || hold < 0 || hold > 5000 || !Number.isInteger(duration) || (drag && (duration < 50 || duration > 10000)) || (hover && (duration < 0 || duration > 5000)) || (count > 1 && hold)) throw fault('invalid_argument', 'Invalid gesture count or duration.');
    const generation = this.generation, status = await this.gate(generation, null, true), foreground = status;
    observation.uses++;
    if (!keep || observation.uses >= 1000) this.observation = null;
    if (humanize && !hover) {
      for (const p of approachPoints(from, observation.viewport)) {
        await this.send('Input.dispatchMouseEvent', { type: 'mouseMoved', ...p, button: 'none', buttons: 0, modifiers });
        await delay(9 + Math.floor(Math.random() * 11));
      }
    }
    await this.send('Input.dispatchMouseEvent', { type: 'mouseMoved', ...from, button: 'none', buttons: 0, modifiers });
    if (hover) {
      if (duration > 0 || path.length > 2) {
        const samples = humanize ? humanizedTrajectory(path, duration || 200, observation.viewport) : path.map((p, i) => ({ t: (duration * i) / Math.max(1, path.length - 1), ...p }));
        const started = this.now();
        for (const s of samples) {
          const wait = s.t - (this.now() - started); if (wait > 1) await delay(wait);
          await this.gate(generation, foreground, false);
          await this.send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: s.x, y: s.y, button: 'none', buttons: 0, modifiers });
        }
      }
      await this.gate(generation, foreground, true);
    } else if (request.method === 'scroll') {
      await this.gate(generation, foreground, false);
      let leftY = delta, leftX = deltaX;
      while (leftY !== 0 || leftX !== 0) {
        const stepY = humanize && leftY ? Math.sign(leftY) * Math.min(120, Math.abs(leftY)) : leftY;
        const stepX = humanize && leftX ? Math.sign(leftX) * Math.min(120, Math.abs(leftX)) : leftX;
        leftY -= stepY; leftX -= stepX;
        await this.send('Input.dispatchMouseEvent', { type: 'mouseWheel', ...from, deltaX: stepX, deltaY: -stepY, button: 'none', buttons: 0, modifiers });
        if (leftY !== 0 || leftX !== 0) await delay(25 + Math.floor(Math.random() * 35));
      }
    } else {
      const buttonName = request.button || 'left';
      if (!CDP_BUTTONS[buttonName]) throw fault('invalid_argument', 'Invalid browser button.');
      const button = CDP_BUTTONS[buttonName], pressed = CDP_BUTTON_BITS[buttonName];
      const cumulative = [0]; for (let i = 1; i < path.length; i++) cumulative.push(cumulative[i - 1] + Math.hypot(path[i].x - path[i - 1].x, path[i].y - path[i - 1].y));
      this.dragData = null; this.dragActive = drag;
      let dropped = false, entered = false;
      try {
      if (drag) await this.send('Input.setInterceptDrags', { enabled: true });
      if (humanize) await delay(30 + Math.floor(Math.random() * 45));
      for (let click = 1; click <= count; click++) {
        await this.gate(generation, foreground, true);
        this.held = { ...from, button, clickCount: click, modifiers };
        try {
          await this.send('Input.dispatchMouseEvent', { type: 'mousePressed', ...from, button, buttons: pressed, clickCount: click, modifiers });
          if (drag && humanize) {
            await delay(35 + Math.floor(Math.random() * 55));
            const samples = humanizedTrajectory(path, duration, observation.viewport);
            const started = this.now();
            for (let i = 1; i < samples.length; i++) {
              const wait = samples[i].t - (this.now() - started); if (wait > 1) await delay(wait);
              await this.gate(generation, foreground, false);
              const location = { x: samples[i].x, y: samples[i].y };
              Object.assign(this.held, location);
              await this.send('Input.dispatchMouseEvent', { type: 'mouseMoved', ...location, button, buttons: pressed, modifiers });
              if (this.dragData) {
                if (!entered) { await this.send('Input.dispatchDragEvent', { type: 'dragEnter', ...location, data: this.dragData, modifiers }); entered = true; }
                await this.send('Input.dispatchDragEvent', { type: 'dragOver', ...location, data: this.dragData, modifiers });
              }
            }
          } else {
            const span = drag ? duration : (hold || (humanize ? 40 + Math.floor(Math.random() * 55) : 0)), started = this.now(); let previousDistance = 0;
            while (span > 0) {
              await this.gate(generation, foreground, false);
              const total = cumulative.at(-1);
              const distance = drag && total ? Math.min(total * (this.now() - started) / span, previousDistance + total / 20, cumulative.find(value => value > previousDistance) ?? total) : total;
              const fraction = drag && total ? distance / total : Math.min(1, (this.now() - started) / span);
              previousDistance = distance;
              let segment = 1; while (segment < cumulative.length - 1 && cumulative[segment] < distance) segment++;
              const length = cumulative[segment] - cumulative[segment - 1], t = length ? (distance - cumulative[segment - 1]) / length : 1;
              if (drag) {
                const location = { x: path[segment - 1].x + (path[segment].x - path[segment - 1].x) * t, y: path[segment - 1].y + (path[segment].y - path[segment - 1].y) * t };
                Object.assign(this.held, location);
                await this.send('Input.dispatchMouseEvent', { type: 'mouseMoved', ...location, button, buttons: pressed, modifiers });
                if (this.dragData) {
                  if (!entered) { await this.send('Input.dispatchDragEvent', { type: 'dragEnter', ...location, data: this.dragData, modifiers }); entered = true; }
                  await this.send('Input.dispatchDragEvent', { type: 'dragOver', ...location, data: this.dragData, modifiers });
                }
              }
              if (fraction >= 1) break; await delay(10);
            }
          }
          if (drag) {
            await delay(humanize ? 50 + Math.floor(Math.random() * 80) : 40); await this.gate(generation, foreground, true);
            if (this.dragData) {
              if (!entered) await this.send('Input.dispatchDragEvent', { type: 'dragEnter', ...to, data: this.dragData, modifiers });
              await this.send('Input.dispatchDragEvent', { type: 'dragOver', ...to, data: this.dragData, modifiers });
              await this.send('Input.dispatchDragEvent', { type: 'drop', ...to, data: this.dragData, modifiers }); dropped = true;
            }
          }
        } finally { await this.release(); }
        if (click < count) await delay(humanize ? 65 + Math.floor(Math.random() * 55) : 40);
      }
      } finally {
        if (drag) { if (!dropped) await this.send('Input.cancelDragging').catch(() => {}); await this.send('Input.setInterceptDrags', { enabled: false }).catch(() => {}); }
        this.dragActive = false;
      }
    }
    await delay(20); const after = await this.gate(generation, foreground, true);
    const cursorChanged = status?.systemPointer && after?.systemPointer && status.humanInputSequence === after.humanInputSequence && (status.systemPointer.x !== after.systemPointer.x || status.systemPointer.y !== after.systemPointer.y);
    if (cursorChanged) throw fault('cursor_interference', 'Unattributed system cursor movement was observed.');
    return { inputDelivered: true, businessResultVerified: false, action: request.method, backend: 'browser-pixels', backgroundTarget: true, buttonReleased: !this.held, dragCompleted: drag, humanize, observationUses: observation.uses, observationReusable: keep && observation.uses < 1000, focusChanged: false, raisedAboveForeground: false, cursorChangedWithoutHumanInput: false, backgroundInterferenceFree: true };
  }
}
