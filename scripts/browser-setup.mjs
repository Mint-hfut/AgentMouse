import { existsSync } from 'node:fs';
import { readFile, writeFile, mkdir, cp, realpath } from 'node:fs/promises';
import { createServer } from 'node:net';
import { createHash, randomBytes } from 'node:crypto';
import { spawn, spawnSync } from 'node:child_process';
import { join, resolve } from 'node:path';
import { homedir } from 'node:os';

export const browserHome = (home = homedir(), env = process.env) => resolve(env.AGENTMOUSE_HOME || join(home, '.agentmouse'), 'browser');

export async function setupBrowserBridge({ sourceRoot, home = homedir(), env = process.env, dryRun = false } = {}) {
  let stateRoot = browserHome(home, env);
  const manifest = JSON.parse(await readFile(join(sourceRoot, 'browser-extension/manifest.json'), 'utf8'));
  const digest = createHash('sha256').update(Buffer.from(manifest.key, 'base64')).digest('hex').slice(0, 32);
  const extensionId = [...digest].map(value => String.fromCharCode(97 + parseInt(value, 16))).join('');
  if (dryRun) return { stateRoot, extensionDirectory: join(stateRoot, 'extension'), extensionId, manualChromeLoad: true, dryRun: true };
  await mkdir(stateRoot, { recursive: true }); stateRoot = await realpath(stateRoot);
  const configFile = join(stateRoot, 'config.json'); let previous;
  try { previous = JSON.parse(await readFile(configFile, 'utf8')); } catch (error) { if (error.code !== 'ENOENT') throw error; }
  if (previous && (!/^[a-f0-9]{64}$/.test(previous.token) || previous.extensionId !== extensionId || !Number.isInteger(previous.port) || previous.port < 1 || previous.port > 65535)) throw new Error('Existing browser pairing is invalid or belongs to another extension; it was not overwritten.');
  let port = previous?.port;
  if (!port) { const probe = createServer(); await new Promise((done, fail) => { probe.once('error', fail); probe.listen(0, '127.0.0.1', done); }); port = probe.address().port; await new Promise(done => probe.close(done)); }
  const controllerRoot = join(stateRoot, 'controller'); await mkdir(join(controllerRoot, 'dist'), { recursive: true });
  for (const file of ['mcp-server.mjs', 'dist/AgentMouse.exe', 'dist/AgentMouse.Cli.exe']) await cp(join(sourceRoot, file), join(controllerRoot, file));
  try {
    const { guardFiles } = await import('./build-guard.mjs');
    for (const file of guardFiles(sourceRoot)) { await mkdir(join(controllerRoot, file, '..'), { recursive: true }); await cp(join(sourceRoot, file), join(controllerRoot, file)); }
  } catch {}
  for (const file of ['bridge-server.mjs', 'browser-pointer.mjs', 'scripts/bridge-daemon.mjs']) await cp(join(sourceRoot, file), join(stateRoot, file.split('/').at(-1)));
  await cp(join(sourceRoot, 'browser-extension'), join(stateRoot, 'extension'), { recursive: true });
  const config = { version: manifest.version_name || manifest.version, port, token: previous?.token || randomBytes(32).toString('hex'), extensionId, controllerRoot, node: process.execPath };
  await writeFile(configFile, JSON.stringify(config, null, 2) + '\n', { mode: 0o600 });
  await writeFile(join(stateRoot, 'extension/config.js'), `export const BASE_URL = ${JSON.stringify('http://127.0.0.1:' + port)};\nexport const TOKEN = ${JSON.stringify(config.token)};\n`, { mode: 0o600 });
  return { stateRoot, extensionDirectory: join(stateRoot, 'extension'), extensionId, manualChromeLoad: true, note: 'Load this generated directory in Chrome extensions. No browser settings, profiles, or enterprise policies were changed.' };
}

export function findChromiumBrowser(preferred = 'auto', env = process.env) {
  const pf = env.ProgramFiles || 'C:\\Program Files';
  const pf86 = env['ProgramFiles(x86)'] || 'C:\\Program Files (x86)';
  const local = env.LOCALAPPDATA || join(homedir(), 'AppData\\Local');
  const chromePaths = [
    join(pf, 'Google\\Chrome\\Application\\chrome.exe'),
    join(pf86, 'Google\\Chrome\\Application\\chrome.exe'),
    join(local, 'Google\\Chrome\\Application\\chrome.exe'),
  ];
  const edgePaths = [
    join(pf86, 'Microsoft\\Edge\\Application\\msedge.exe'),
    join(pf, 'Microsoft\\Edge\\Application\\msedge.exe'),
    join(local, 'Microsoft\\Edge\\Application\\msedge.exe'),
  ];
  const tryFind = (name, paths, url) => {
    const exe = paths.find(p => existsSync(p));
    return exe ? { name, executable: exe, extensionsUrl: url } : null;
  };
  if (preferred === 'chrome') return tryFind('Chrome', chromePaths, 'chrome://extensions');
  if (preferred === 'edge') return tryFind('Edge', edgePaths, 'edge://extensions');
  return tryFind('Chrome', chromePaths, 'chrome://extensions') || tryFind('Edge', edgePaths, 'edge://extensions');
}

function copyPathToClipboard(text) {
  if (process.platform !== 'win32') return false;
  try {
    const res = spawnSync('powershell.exe', ['-NoProfile', '-Command', '$ErrorActionPreference = "Stop"; [Console]::InputEncoding = [Text.Encoding]::UTF8; Set-Clipboard -Value ([Console]::In.ReadToEnd())'], { input: text, windowsHide: true, timeout: 4000 });
    return res.status === 0;
  } catch { return false; }
}

function launchDetached(executable, args) {
  return new Promise(resolve => {
    const child = spawn(executable, args, { cwd: homedir(), detached: true, stdio: 'ignore', windowsHide: false });
    child.once('error', () => resolve(false));
    child.once('spawn', () => { child.unref(); resolve(true); });
  });
}

export async function guidedBrowserInstall({ sourceRoot, home = homedir(), env = process.env, browser = 'auto', openUi = true, waitSeconds = 90, log = console.log } = {}) {
  const setup = await setupBrowserBridge({ sourceRoot, home, env });
  const extDir = setup.extensionDirectory;
  const { bridgeConfig, browserCall, bridgeRequest, ensureBridge } = await import('../bridge-client.mjs');
  const bridgeEnv = { ...env, AGENTMOUSE_HOME: env.AGENTMOUSE_HOME || join(home, '.agentmouse') };
  const config = await bridgeConfig(bridgeEnv);
  await ensureBridge(config);
  const alreadyConnected = (await bridgeRequest(config, '/health')).connected;

  if (alreadyConnected) {
    let tabCount = 0;
    try { const tabs = await browserCall({ method: 'list_tabs' }, bridgeEnv); tabCount = Array.isArray(tabs) ? tabs.length : 0; } catch {}
    log(`\n[AgentMouse] Chrome 扩展已处于连接状态！(Extension ID: ${setup.extensionId}, 当前检测到 ${tabCount} 个网页标签页)`);
    log(`扩展目录: ${extDir}`);
    return { ...setup, connected: true, tabs: tabCount };
  }

  const copied = openUi ? copyPathToClipboard(extDir) : false;
  const detected = openUi && browser !== 'none' ? findChromiumBrowser(browser, env) : null;
  const openedBrowser = detected ? await launchDetached(detected.executable, [detected.extensionsUrl]) : false;
  const openedExplorer = openUi && process.platform === 'win32' ? await launchDetached('explorer.exe', [extDir]) : false;

  log('\n======================================================================');
  log('  AgentMouse Chrome 扩展一键引导安装 / Guided Chrome Extension Setup');
  log('======================================================================');
  log(`扩展目录 / Extension folder:\n  ${extDir}`);
  if (copied) console.log('✓ 扩展目录路径已自动复制到剪贴板 (Path copied to clipboard)');
  if (openedBrowser) console.log(`✓ 已为您打开 ${detected.name} 扩展管理页 (${detected.extensionsUrl})`);
  else console.log('• 请在 Chrome 打开 chrome://extensions，或在 Edge 打开 edge://extensions');
  if (openedExplorer) console.log('✓ 已打开资源管理器定位到扩展目录 (Explorer opened)');
  log('\n请完成最后 3 步（约 5 秒，只需做一次）：');
  log('  1. 打开页面右上角「开发者模式」(Developer mode)');
  log('  2. 点击左上角「加载已解压的扩展程序」(Load unpacked)');
  log('  3. 在弹出的文件夹选择框输入或粘贴上面的路径，点「选择文件夹」');
  log('----------------------------------------------------------------------');

  if (!openUi || waitSeconds <= 0 || !config) {
    return { ...setup, connected: false, copied, openedBrowser, openedExplorer };
  }

  log(`正在等待扩展自动连入（最多等待 ${waitSeconds} 秒，按 Ctrl+C 可随时退出）...`);
  const deadline = Date.now() + waitSeconds * 1000;
  while (Date.now() < deadline) {
    await new Promise(done => setTimeout(done, 1000));
    try {
      const health = await bridgeRequest(config, '/health');
      if (health?.connected) {
        let tabCount = 0;
        try { const tabs = await browserCall({ method: 'list_tabs' }, bridgeEnv); tabCount = Array.isArray(tabs) ? tabs.length : 0; } catch {}
        log(`\n✓ 连接成功！AgentMouse Browser Bridge 已就绪（发现 ${tabCount} 个网页标签页）。`);
        log('  现在可对受支持的后台浏览器标签页截图和发送输入。');
        return { ...setup, connected: true, tabs: tabCount, copied, openedBrowser, openedExplorer };
      }
    } catch {}
  }
  log('\n等待超时（扩展文件与配对已就绪）。您稍后在 chrome://extensions 加载上述目录即可自动连入。');
  return { ...setup, connected: false, timedOut: true, copied, openedBrowser, openedExplorer };
}
