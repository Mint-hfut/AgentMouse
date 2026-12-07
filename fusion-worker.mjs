import { createInterface } from 'node:readline';
import { callApp } from './mcp-server.mjs';
import { browserRouter } from './browser-router.mjs';

// Prevent any stray socket or async error from terminating the persistent fusion worker.
process.on('uncaughtException', error => { process.stderr.write(`[fusion-worker] uncaughtException: ${error?.stack || error}\n`); });
process.on('unhandledRejection', error => { process.stderr.write(`[fusion-worker] unhandledRejection: ${error?.stack || error}\n`); });

const call = browserRouter(callApp);
let owned = false, closed = false;
const tasks = new Set();
async function cleanup() { if (closed) return; closed = true; if (owned) await call({ method: 'pause' }).catch(() => {}); }
const lines = createInterface({ input: process.stdin });
lines.on('line', line => {
  const task = (async () => {
    let id;
    try {
      if (Buffer.byteLength(line) > 2 * 1024 * 1024) throw new Error('Request too large');
      const request = JSON.parse(line); id = request.id;
      if (closed) throw new Error('Background worker is closed');
      if (['click','drag','move','hover','scroll','type','key','scroll_find'].includes(request.method) || (request.method === 'observe' && request.capture === 'window') || request.method === 'read_text' || (request.method==='open'&&request.allowInput===true)) owned = true;
      const result = await call(request);
      if(closed&&request.method==='open'&&request.allowInput===true){await call({method:'pause'}).catch(()=>{});throw new Error('Session closed during enable; controller was paused.');}
      if (request.method === 'pause' && result.ok) owned = false;
      process.stdout.write(JSON.stringify({ id, ...result }) + '\n');
    } catch (error) {
      try { process.stdout.write(JSON.stringify({ id, ok: false, error: { code: error?.code || 'worker_error', message: error?.message || String(error) } }) + '\n'); } catch {}
    }
  })();
  tasks.add(task); task.finally(() => tasks.delete(task));
});
lines.once('close', async () => { await cleanup(); await Promise.allSettled(tasks); });
for (const signal of ['SIGINT','SIGTERM']) process.once(signal, () => cleanup().finally(() => process.exit(0)));
