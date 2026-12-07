import assert from 'node:assert/strict';
import { BrowserPointer } from './browser-pointer.mjs';

const header = Buffer.alloc(24); Buffer.from([137,80,78,71,13,10,26,10]).copy(header); header.writeUInt32BE(100,16);header.writeUInt32BE(100,20);
const commands = []; let foreground = 'code', failMove = false, controllerClosed = false;
const pointer = new BrowserPointer({ send: async (method, params) => {
  commands.push({ method, params });
  if (method === 'Page.getLayoutMetrics') return { cssVisualViewport: { clientWidth: 100, clientHeight: 100, pageX: 0, pageY: 0, scale: 1 } };
  if (method === 'Page.captureScreenshot') return { data: header.toString('base64') };
  if (method === 'Input.dispatchMouseEvent' && params.type === 'mouseMoved' && params.buttons === 1 && failMove) throw new Error('fixture move failure');
  return {};
}, checkPermission: async () => {
  if(controllerClosed)throw Object.assign(new Error('Controller closed'),{code:'paused'});
  return { armed: true, foregroundWindowId: foreground };
} });
let observed = await pointer.observe('browser:1');
assert.deepEqual(commands[0], { method: 'Emulation.setFocusEmulationEnabled', params: { enabled: true } });
assert.equal(observed.screenshot.captureMethod, 'Chrome.Debugger');assert.equal(observed.coordinateSpace, 'browser-viewport-css');
await pointer.act({ method: 'click', observationId: observed.observationId, x: 20, y: 30, clickCount: 2 });
assert.deepEqual(commands.filter(item => item.params.type === 'mousePressed').map(item => item.params.clickCount), [1, 2]);
await assert.rejects(pointer.act({ method: 'click', observationId: observed.observationId, x: 20, y: 30 }), { code: 'stale_observation' });
observed = await pointer.observe('browser:1');
await assert.rejects(pointer.act({ method: 'click', observationId: observed.observationId, x: 101, y: 30 }), { code: 'offscreen' });
observed = await pointer.observe('browser:1');failMove = true;
await assert.rejects(pointer.act({ method: 'drag', observationId: observed.observationId, x: 10, y: 10, toX: 60, toY: 60, durationMs: 100 }), /fixture move failure/);
assert.equal(pointer.held, null);assert.equal(commands.filter(item => item.method === 'Input.dispatchMouseEvent').at(-1).params.type, 'mouseReleased');failMove = false;
observed = await pointer.observe('browser:1');
const drag = pointer.act({ method: 'drag', observationId: observed.observationId, x: 10, y: 10, toX: 60, toY: 60, durationMs: 500 });
while (!pointer.held) await new Promise(done => setTimeout(done, 1));
await pointer.pause();await assert.rejects(drag, { code: 'paused' });assert.equal(pointer.held, null);
assert.ok(commands.some(item => item.method === 'Input.setInterceptDrags' && item.params.enabled));
observed = await pointer.observe('browser:1');
const interrupted = pointer.act({ method:'drag',observationId:observed.observationId,x:10,y:10,toX:60,toY:60,durationMs:500 });
while(!pointer.held)await new Promise(done=>setTimeout(done,1));
controllerClosed=true;
await assert.rejects(interrupted,{code:'paused'});
assert.equal(pointer.held,null);
assert.equal(commands.filter(item=>item.method==='Input.dispatchMouseEvent').at(-1).params.type,'mouseReleased');
let clock = 0; const moves = [];
const slow = new BrowserPointer({ now: () => clock, checkPermission: async () => { clock += 200; return { armed: true }; }, send: async (method, params) => {
  if (method === 'Page.getLayoutMetrics') return { cssVisualViewport: { clientWidth: 100, clientHeight: 100, scale: 1 } };
  if (method === 'Page.captureScreenshot') return { data: header.toString('base64') };
  if (method === 'Input.dispatchMouseEvent' && params.type === 'mouseMoved' && params.buttons === 1) moves.push(params);
  return {};
} });
observed = await slow.observe('browser:2');
await slow.act({ method: 'drag', observationId: observed.observationId, x: 10, y: 40, toX: 80, toY: 40, path: [{ x: 40, y: 10 }], durationMs: 100 });
assert.ok(moves.length >= 20); assert.ok(moves.some(point => Math.abs(point.x - 40) < 0.001 && Math.abs(point.y - 10) < 0.001));
// Verify new capabilities: humanized drag, middle/triple/modifier clicks, horizontal scroll, keepObservation, and background type/key.
const extra = [];
const rich = new BrowserPointer({ send: async (method, params) => {
  extra.push({ method, params });
  if (method === 'Page.getLayoutMetrics') return { cssVisualViewport: { clientWidth: 200, clientHeight: 200, pageX: 0, pageY: 0, scale: 1 } };
  if (method === 'Page.captureScreenshot') return { data: header.toString('base64') };
  return {};
}, checkPermission: async () => ({ armed: true, foregroundWindowId: 'code', humanInputSequence: 1 }) });
observed = await rich.observe('browser:3');
await rich.act({ method: 'click', observationId: observed.observationId, x: 20, y: 20, button: 'middle', clickCount: 3, modifiers: ['ctrl', 'shift'], keepObservation: true });
await rich.act({ method: 'scroll', observationId: observed.observationId, x: 20, y: 20, delta: -120, deltaX: 240, keepObservation: true });
await rich.act({ method: 'drag', observationId: observed.observationId, x: 10, y: 50, toX: 160, toY: 50, durationMs: 120, humanize: true });
await rich.act({ method: 'type', text: '你好世界\n第二行', newline: 'shift+enter' });
await rich.act({ method: 'key', keys: ['ctrl+a', 'Enter'] });
assert.equal(extra.filter(c => c.method === 'Input.dispatchMouseEvent' && c.params.type === 'mousePressed' && c.params.button === 'middle' && c.params.modifiers === 10).length, 3);
assert.ok(extra.some(c => c.method === 'Input.dispatchMouseEvent' && c.params.type === 'mouseWheel' && c.params.deltaX === 240 && c.params.deltaY === 120));
assert.ok(extra.filter(c => c.method === 'Input.dispatchMouseEvent' && c.params.type === 'mouseMoved' && c.params.buttons === 1).length >= 8);
assert.deepEqual(extra.filter(c => c.method === 'Input.insertText').map(c => c.params.text), ['你好世界', '第二行']);
assert.ok(extra.some(c => c.method === 'Input.dispatchKeyEvent' && c.params.type === 'rawKeyDown' && c.params.key === 'a' && c.params.modifiers === 2));
console.log('PASS browser pointer: pixel coordinates, double/triple-click, middle/modifiers, hwheel, humanized drag, keepObservation, background type/key, drag guard and release after failure/pause/controller close; transport is mocked here');
