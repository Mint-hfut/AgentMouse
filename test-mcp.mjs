import assert from 'node:assert/strict';
import { createHandler, callApp, serve } from './mcp-server.mjs';
import { createServer as createPipeServer } from 'node:net';
import { randomUUID } from 'node:crypto';
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { fileURLToPath } from 'node:url';

let calls = [];
const handler = createHandler(async request => {
  calls.push(request);
  if (request.method === 'status') return { ok: true, result: { isolatedWindowCapture: true, windowIdentityGuard: true, targetQuarantine: true, postActionFrameGuard: true, backgroundWindowCapture: true } };
  return request.method === 'observe'
    ? { ok: true, result: { scope: request.capture === 'window' ? 'window' : 'desktop', windowId: '1234', observationId: 'token', screenshot: { data: 'iVBORw==', mimeType: 'image/png', x: 10, y: 20, captureMethod: request.capture === 'window' ? 'Windows.Graphics.Capture' : 'desktop' } } }
    : { ok: false, error: { code: 'paused', message: 'paused' } };
});
let id = 0;
const ask = (method, params) => handler({ jsonrpc: '2.0', id: ++id, method, params });
assert.equal((await ask('tools/list')).error.code, -32000);
const initRes = await ask('initialize', { protocolVersion: '2025-06-18' });
assert.equal(initRes.result.protocolVersion, '2025-06-18');
assert.match(initRes.result.instructions, /pointer_batch/);
assert.equal(await handler({ jsonrpc: '2.0', method: 'notifications/initialized' }), null);
assert.equal((await ask('tools/list')).result.tools.length, 20);
assert.equal((await ask('tools/call', { name: 'pointer_click', arguments: { x: 1, y: 2 } })).error.code, -32602);
assert.equal((await ask('tools/call', { name: 'pointer_move', arguments: { x: 1.5, y: 2 } })).error.code, -32602);
assert.equal((await ask('tools/call', { name: 'pointer_move', arguments: { x: 1, y: 2, arm: true } })).error.code, -32602);
assert.equal(calls.length, 0);
for (const path of [[{ x: 1.2, y: 3 }], [{ x: 1, y: 2, extra: true }], Array.from({ length: 129 }, () => ({ x: 1, y: 2 })), [{ x: 100001, y: 2 }], [null], 'not-an-array']) {
  assert.equal((await ask('tools/call', { name: 'pointer_drag', arguments: { windowId: '1234', observationId: 'token', x: 1, y: 2, toX: 4, toY: 5, path } })).error.code, -32602);
}
assert.equal(calls.length, 0);
assert.equal((await ask('tools/call', { name: 'pointer_observe', arguments: { capture: 'screen-magic' } })).error.code, -32602);
assert.equal(calls.length, 0);
const image = (await ask('tools/call', { name: 'pointer_observe' })).result.content;
assert.equal(image[1].type, 'image');
assert.equal(image[1].data, 'iVBORw==');
assert.equal(JSON.parse(image[0].text).screenshot.data, undefined);
assert.equal((await ask('tools/call', { name: 'pointer_click', arguments: { windowId: '1234', observationId: 'token', x: 1, y: 2 } })).result.isError, true);
assert.deepEqual(calls[1], { method: 'click', windowId: '1234', observationId: 'token', x: 1, y: 2, keepObservation: true });
await ask('tools/call', { name: 'pointer_observe', arguments: { windowId: '1234', capture: 'window' } });
assert.deepEqual(calls.at(-1), { method: 'observe', windowId: '1234', capture: 'window' });
await ask('tools/call', { name: 'pointer_observe', arguments: { windowId: '1234' } });
assert.deepEqual(calls.at(-1), { method: 'observe', windowId: '1234', capture: 'window' });
const beforeWrong = calls.length;
const wrong = await ask('tools/call', { name: 'pointer_click', arguments: { windowId: 'other-app', observationId: 'token', x: 1, y: 2 } });
assert.equal(JSON.parse(wrong.result.content[0].text).code, 'wrong_target'); assert.equal(calls.length, beforeWrong);
let unsafeCalls = 0;
const frozen = createHandler(async request => {
  if (request.method === 'status') return { ok: true, result: { isolatedWindowCapture: true, windowIdentityGuard: true, targetQuarantine: true, postActionFrameGuard: true, backgroundWindowCapture: true } };
  if (request.method === 'observe') return { ok: true, result: { window: { windowId: 'wechat' }, scope: 'window', inputAllowed: false, observationId: 'frozen', screenshot: { data: 'iVBORw==', mimeType: 'image/png', captureMethod: 'Windows.Graphics.Capture' } } };
  unsafeCalls++; return { ok: true, result: {} };
});
await frozen({ jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18' } });
await frozen({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'pointer_observe', arguments: { windowId: 'wechat' } } });
const blockedFrozen = await frozen({ jsonrpc: '2.0', id: 3, method: 'tools/call', params: { name: 'pointer_click', arguments: { windowId: 'wechat', observationId: 'frozen', x: 1, y: 2 } } });
assert.equal(JSON.parse(blockedFrozen.result.content[0].text).code, 'unverified_frame'); assert.equal(unsafeCalls, 0);
for (const claimed of [false, true]) {
  const bad = createHandler(async request => request.method === 'status' ? { ok: true, result: { isolatedWindowCapture: true, windowIdentityGuard: true, targetQuarantine: true, postActionFrameGuard: true, backgroundWindowCapture: claimed } } : { ok: true, result: { scope: 'desktop', screenshot: { data: 'iVBORw==', captureMethod: 'desktop' } } });
  await bad({ jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18' } });
  const rejected = await bad({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'pointer_observe', arguments: { capture: 'window', windowId: '1234' } } });
  assert.equal(rejected.result.isError, true);
  assert.equal(JSON.parse(rejected.result.content[0].text).code, claimed ? 'background_capture_missing' : 'upgrade_required');
}
{
  const opening=[];const opened=createHandler(async request=>{opening.push(request);return {ok:true,result:{armed:request.allowInput===true}};});
  await opened({jsonrpc:'2.0',id:1,method:'initialize',params:{protocolVersion:'2025-06-18'}});
  await opened({jsonrpc:'2.0',id:2,method:'tools/call',params:{name:'pointer_open',arguments:{}}});assert.equal(opening.at(-1).allowInput,undefined);
  await opened({jsonrpc:'2.0',id:3,method:'tools/call',params:{name:'pointer_open',arguments:{allowInput:true}}});assert.equal(opening.at(-1).allowInput,true);
}

{
  const pipe='agentmouse-old-controller-'+randomUUID(),seen=[];
  const server=createPipeServer(socket=>{let line='';socket.on('data',chunk=>{line+=chunk;if(line.includes('\n')){seen.push(JSON.parse(line.trim()).method);socket.end(JSON.stringify({ok:true,result:{windowIdentityGuard:true,postActionFrameGuard:true,targetQuarantine:true,isolatedWindowCapture:false}})+'\n');}});});
  await new Promise(done=>server.listen('\\\\.\\pipe\\'+pipe,done));
  try{const result=await callApp({method:'observe',capture:'window',windowId:'1'},pipe);assert.equal(result.error.code,'upgrade_required');assert.deepEqual(seen,['status']);}
  finally{await new Promise(done=>server.close(done));}
}
const child = spawn(process.execPath, [fileURLToPath(new URL('./mcp-server.mjs', import.meta.url))], { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
const responses = createInterface({ input: child.stdout });
let sequence = 0;
const pending = new Map();
responses.on('line', line => { const response = JSON.parse(line); pending.get(response.id)?.(response); pending.delete(response.id); });
function live(method, params) {
  const id = ++sequence;
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => { pending.delete(id); reject(new Error(`Timed out: ${method}`)); }, 20000);
    pending.set(id, response => { clearTimeout(timer); resolve(response); });
    child.stdin.write(`${JSON.stringify({ jsonrpc: '2.0', id, method, params })}\n`);
  });
}
// Unified pure-Node tools: pointer_app, pointer_observe(useUiTree=true) + label, pointer_batch, pointer_multi_select, pointer_multi_edit, pointer_type(clear/pressEnter), pointer_wait
{
  const unifiedCalls = [];
  let ocrAttempt = 0;
  const unified = createHandler(async request => {
    unifiedCalls.push(request);
    if (request.method === 'status') return { ok: true, result: { isolatedWindowCapture: true, windowIdentityGuard: true, targetQuarantine: true, postActionFrameGuard: true, backgroundWindowCapture: true, windowMessageGestures: true } };
    if (request.method === 'launch_app') return { ok: true, result: { launched: true, target: request.target, windowId: '555' } };
    if (request.method === 'show_window') return { ok: true, result: { restored: true, windowId: request.windowId } };
    if (request.method === 'list_apps') return { ok: true, result: [{ pid: 42, process: 'Weixin' }] };
    if (request.method === 'inspect_window') return { ok: true, result: { window: { windowId: '555', pid: 42, bounds: { x: 100, y: 100, width: 800, height: 600 } }, nodes: [{ index: 0, name: 'Search', controlType: 'ControlType.Edit', enabled: true, offscreen: false, bounds: { x: 120, y: 140, width: 200, height: 40 } }, { index: 1, name: 'Send', controlType: 'ControlType.Button', enabled: true, offscreen: false, bounds: { x: 500, y: 500, width: 100, height: 40 } }], truncated: false } };
    if (request.method === 'observe') return { ok: true, result: { scope: 'window', window: { windowId: '555', pid: 42, bounds: { x: 100, y: 100, width: 800, height: 600 } }, observationId: 'obs-' + unifiedCalls.length, inputAllowed: true, screenshot: { data: 'iVBORw==', mimeType: 'image/jpeg', x: 100, y: 100, captureMethod: 'Windows.Graphics.Capture' } } };
    if (request.method === 'read_text') {
      ocrAttempt++;
      return { ok: true, result: { observationId: 'ocr-1', window: { windowId: '555' }, matches: ocrAttempt >= 2 ? [{ text: 'Ready', x: 220, y: 160 }] : [] } };
    }
    return { ok: true, result: { inputDelivered: true, method: request.method } };
  });
  await unified({ jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18' } });
  const launched = JSON.parse((await unified({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'pointer_app', arguments: { mode: 'launch', target: '微信' } } })).result.content[0].text);
  assert.equal(launched.launched, true); assert.equal(launched.target, '微信');
  const shown = JSON.parse((await unified({ jsonrpc: '2.0', id: 3, method: 'tools/call', params: { name: 'pointer_app', arguments: { mode: 'show', windowId: '555' } } })).result.content[0].text);
  assert.equal(shown.restored, true);
  const obsResp = await unified({ jsonrpc: '2.0', id: 4, method: 'tools/call', params: { name: 'pointer_observe', arguments: { windowId: '555', useUiTree: true, format: 'jpeg' } } });
  const obsMeta = JSON.parse(obsResp.result.content[0].text);
  assert.equal(obsMeta.controls.providerSucceeded, true);
  assert.equal(obsMeta.controls.elements.length, 2);
  assert.deepEqual(obsMeta.controls.elements[0].center, { x: 220, y: 160 });
  // Click by label
  const clickLabel = await unified({ jsonrpc: '2.0', id: 5, method: 'tools/call', params: { name: 'pointer_click', arguments: { windowId: '555', observationId: obsMeta.observationId, label: 1 } } });
  assert.equal(clickLabel.result.isError, undefined);
  assert.deepEqual(unifiedCalls.at(-1), { method: 'click', windowId: '555', observationId: obsMeta.observationId, x: 550, y: 520, keepObservation: true });
  // Type with observationId + label + clear + pressEnter
  const beforeType = unifiedCalls.length;
  const typed = await unified({ jsonrpc: '2.0', id: 6, method: 'tools/call', params: { name: 'pointer_type', arguments: { windowId: '555', observationId: obsMeta.observationId, label: 0, text: '你好', clear: true, pressEnter: true } } });
  assert.equal(typed.result.isError, undefined);
  assert.deepEqual(unifiedCalls.slice(beforeType).map(c => c.method), ['click', 'key', 'type', 'key']);
  // Batch with label click + type + scroll + wait + screenshotAfter
  const batchResp = await unified({ jsonrpc: '2.0', id: 7, method: 'tools/call', params: { name: 'pointer_batch', arguments: { windowId: '555', observationId: obsMeta.observationId, screenshotAfter: true, steps: [{ action: 'click', label: 0 }, { action: 'type', text: 'QQ邮箱', clear: true, pressEnter: true }, { action: 'scroll', label: 1, direction: 'down', wheelTimes: 2 }, { action: 'wait', ms: 10 }] } } });
  assert.equal(batchResp.result.isError, undefined);
  assert.equal(batchResp.result.content[1].type, 'image');
  const batchSummary = JSON.parse(batchResp.result.content[0].text);
  assert.equal(batchSummary.completed, 4);
  // MultiSelect & MultiEdit
  const ms = JSON.parse((await unified({ jsonrpc: '2.0', id: 8, method: 'tools/call', params: { name: 'pointer_multi_select', arguments: { windowId: '555', observationId: batchSummary.observationId, points: [{ x: 150, y: 150 }, { x: 150, y: 200 }] } } })).result.content[0].text);
  assert.equal(ms.selected, 2);
  const me = JSON.parse((await unified({ jsonrpc: '2.0', id: 9, method: 'tools/call', params: { name: 'pointer_multi_edit', arguments: { windowId: '555', observationId: batchSummary.observationId, edits: [{ x: 220, y: 160, text: 'abc', clear: true, pressEnter: true }] } } })).result.content[0].text);
  assert.equal(me.edited, 1);
  // Compound input requires an observation from the same window, even for keyboard-only steps.
  const unifiedTool = (name, args) => unified({ jsonrpc: '2.0', id: 20, method: 'tools/call', params: { name, arguments: args } });
  const beforeRejected = unifiedCalls.length;
  const staleBatch = await unifiedTool('pointer_batch', { windowId: '555', observationId: 'unknown', steps: [{ action: 'key', key: 'Enter' }] });
  assert.equal(JSON.parse(staleBatch.result.content[0].text).code, 'stale_observation');
  const invalidText = await unifiedTool('pointer_type', { windowId: '555', text: '', clear: true });
  assert.equal(invalidText.error.code, -32602);
  const unobservedBrowserPoint = await unifiedTool('pointer_type', { windowId: 'browser:2', text: 'text', x: 10, y: 20 });
  assert.equal(unobservedBrowserPoint.error.code, -32602);
  assert.equal(unifiedCalls.length, beforeRejected);

  const targetedType = await unifiedTool('pointer_type', { windowId: '555', text: 'text', x: 125, y: 150, clear: true, pressEnter: true });
  assert.equal(targetedType.result.isError, undefined);
  assert.deepEqual(unifiedCalls.slice(beforeRejected).map(({method, x, y}) => [method, x, y]), [['key', 125, 150], ['type', 125, 150], ['key', 125, 150]]);
  const partialBatch = await unifiedTool('pointer_batch', { windowId: '555', observationId: batchSummary.observationId, steps: [{ action: 'click', x: 125, y: 150, verify: true }, { action: 'click', x: 125 }] });
  const partial = JSON.parse(partialBatch.result.content[0].text);
  assert.equal(partial.failedStep, 1);
  assert.equal(partial.completedSteps.length, 1);
  assert.equal(unifiedCalls.at(-1).verify, true);
  // Wait (OCR text_visible polling)
  const waited = JSON.parse((await unified({ jsonrpc: '2.0', id: 10, method: 'tools/call', params: { name: 'pointer_wait', arguments: { windowId: '555', text: 'Ready', condition: 'text_visible', pollMs: 150, timeoutMs: 2000 } } })).result.content[0].text);
  assert.equal(waited.matched, true); assert.equal(waited.polls, 2);
}

{
  // Backpressure-safe large response over low-highWaterMark stdio streams
  const { PassThrough } = await import('node:stream');
  const inp = new PassThrough(), out = new PassThrough({ highWaterMark: 1024 }), errOut = new PassThrough();
  const bigData = 'A'.repeat(256 * 1024);
  const srv = serve({
    input: inp,
    output: out,
    errorOutput: errOut,
    call: async req => req.method === 'status'
      ? { ok: true, result: { backgroundWindowCapture: true, isolatedWindowCapture: true, windowIdentityGuard: true, postActionFrameGuard: true, targetQuarantine: true } }
      : { ok: true, result: { scope: 'window', observationId: 'obs-big', screenshot: { captureMethod: 'Windows.Graphics.Capture', mimeType: 'image/jpeg', data: bigData } } },
  });
  let received = '';
  out.on('data', chunk => { received += chunk.toString('utf8'); });
  inp.write(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18' } }) + '\n');
  inp.write(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'pointer_observe', arguments: { windowId: '100', capture: 'window' } } }) + '\n');
  inp.end();
  await srv.finished;
  const parsedLines = received.trim().split('\n').map(l => JSON.parse(l));
  assert.equal(parsedLines.length, 2);
  assert.equal(parsedLines[1].result.content[1].data.length, bigData.length);
}

try {
  assert.equal((await live('initialize', { protocolVersion: '2025-06-18' })).result.serverInfo.name, 'agentmouse');
  assert.equal((await live('tools/list')).result.tools.length, 20);
  if (process.argv.includes('--live')) {
    const status = await live('tools/call', { name: 'pointer_status' });
    assert.equal(status.result.isError, undefined);
    assert.equal(JSON.parse(status.result.content[0].text).armed, false);
    console.log('PASS live MCP -> CLI -> named pipe -> Windows app');
  }
} finally { child.stdin.end(); responses.close(); child.kill(); }
console.log('PASS MCP validation, initialization, image results, errors and stdio transport');
