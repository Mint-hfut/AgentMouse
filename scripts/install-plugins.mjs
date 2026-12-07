import { existsSync } from 'node:fs';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { execFileSync } from 'node:child_process';
import { join, resolve } from 'node:path';
import { homedir } from 'node:os';
import { copyRuntime } from './install-lib.mjs';

function findCodexDesktop(env = process.env) {
  const direct = [
    join(env.LOCALAPPDATA || join(homedir(), 'AppData/Local'), 'Programs/Codex/resources/codex.exe'),
    join(env.ProgramFiles || 'C:/Program Files', 'Codex/resources/codex.exe'),
  ].find(file => existsSync(file));
  if (direct) return direct;
  try {
    const location = execFileSync('powershell.exe', ['-NoProfile', '-Command', "(Get-AppxPackage -Name 'OpenAI.Codex' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty InstallLocation)"], { encoding: 'utf8', windowsHide: true, timeout: 5000, stdio: ['ignore', 'pipe', 'ignore'] }).trim();
    if (location) {
      const bundled = join(location, 'app', 'resources', 'codex.exe');
      if (existsSync(bundled)) return bundled;
    }
  } catch {}
  return null;
}

export function findClient(agent, env = process.env) {
  if (agent === 'codex') {
    const desktop = findCodexDesktop(env);
    if (desktop) return { executable: desktop, args: [] };
  }
  const pathDirs = String(env.PATH || '').split(';').filter(Boolean);
  const candidates = agent === 'codex'
    ? [join(env.APPDATA || join(homedir(), 'AppData/Roaming'), 'npm/node_modules/@openai/codex/bin/codex.js'), ...pathDirs.map(dir => join(dir, 'node_modules/@openai/codex/bin/codex.js'))]
    : [join(env.ProgramFiles || 'C:/Program Files', 'ZCode/resources/glm/zcode.cjs'), join(env.LOCALAPPDATA || join(homedir(), 'AppData/Local'), 'Programs/ZCode/resources/glm/zcode.cjs')];
  const entry = candidates.find(file => existsSync(file));
  if (entry) return { executable: process.execPath, args: [entry] };
  try {
    const native = execFileSync('where.exe', [agent + '.exe'], { encoding: 'utf8', windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'] }).trim().split(/\r?\n/).find(file => existsSync(file));
    if (native) return { executable: native, args: [] };
  } catch {}
  throw new Error(`${agent} plugin CLI was not found. Install its desktop app/CLI, or explicitly choose --mode mcp (MCP + skills only; no plugin card).`);
}

export function installedPlugin(agent, listing) {
  const records = agent === 'codex' ? listing.installed : listing;
  if (!Array.isArray(records)) throw new Error('Unexpected plugin list response from ' + agent);
  return records.find(item => (item.name || item.plugin?.name) === 'agentmouse' || (item.id || item.pluginId || '').startsWith('agentmouse@'));
}

export async function installPlugins({ agents, sourceRoot, runtimeRoot, home = homedir(), env = process.env, dryRun = false, clients, run = execFileSync } = {}) {
  const names = agents.filter(name => ['codex', 'zcode'].includes(name));
  if (!names.length) return [];
  // Resolve every selected client before installing either one; never silently downgrade to MCP-only.
  clients ??= Object.fromEntries(names.map(name => [name, findClient(name, env)]));
  runtimeRoot = resolve(runtimeRoot); home = resolve(home);
  const results = names.map(agent => ({ agent, mode: 'plugin', plugin: 'agentmouse@agentmouse', marketplace: runtimeRoot, dryRun }));
  if (dryRun) return results;
  const pluginRoot = join(runtimeRoot, 'plugin');
  await copyRuntime(sourceRoot, pluginRoot);
  const version = JSON.parse(await readFile(join(sourceRoot, 'plugin.json'), 'utf8')).version;
  const catalog = { name: 'agentmouse', interface: { displayName: 'AgentMouse' }, plugins: [{ name: 'agentmouse', version, source: { source: 'local', path: './plugin' }, policy: { installation: 'AVAILABLE', authentication: 'ON_INSTALL' }, category: 'Productivity' }] };
  await mkdir(join(runtimeRoot, '.agents/plugins'), { recursive: true });
  await writeFile(join(runtimeRoot, '.agents/plugins/marketplace.json'), JSON.stringify(catalog, null, 2));
  await writeFile(join(runtimeRoot, 'marketplace.json'), JSON.stringify({ name: 'agentmouse', plugins: [{ name: 'agentmouse', version, source: './plugin', description: 'Background Windows computer use with an independent Agent pointer.' }] }, null, 2));
  for (const result of results) {
    const { agent } = result;
    const client = clients[agent];
    const clientEnv = { ...env, USERPROFILE: home, HOME: home, ...(agent === 'codex' ? { CODEX_HOME: env.CODEX_HOME || join(home, '.codex') } : { ZCODE_STORAGE_DIR: env.ZCODE_STORAGE_DIR || join(home, '.zcode'), ZCODE_DATA_BASE_DIR: home }) };
    await mkdir(agent === 'codex' ? clientEnv.CODEX_HOME : clientEnv.ZCODE_STORAGE_DIR, { recursive: true });
    const stateFiles = agent === 'codex' ? [join(clientEnv.CODEX_HOME, 'config.toml')] : ['config.json', 'plugins/known_marketplaces.json', 'plugins/installed_plugins.json'].map(file => join(clientEnv.ZCODE_STORAGE_DIR, 'cli', file));
    const backups = [];
    const backupRoot = join(runtimeRoot, 'backups', 'native-' + agent + '-' + Date.now());
    for (const file of stateFiles) {
      if (!existsSync(file)) continue;
      await mkdir(backupRoot, { recursive: true });
      const backup = join(backupRoot, backups.length + '.bak');
      await writeFile(backup, await readFile(file), { mode: 0o600 }); backups.push({ path: file, backup });
    }
    if (backups.length) { await writeFile(join(backupRoot, 'index.json'), JSON.stringify(backups, null, 2), { mode: 0o600 }); result.backupRoot = backupRoot; }
    const call = args => run(client.executable, [...client.args, ...args], { cwd: runtimeRoot, env: clientEnv, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true, timeout: 120000, maxBuffer: 8 * 1024 * 1024 });
    try {
      let zcodeCurrent = false;
      if (agent === 'zcode') {
        const old = installedPlugin(agent, JSON.parse(call(['plugins', 'list', '--json'])));
        const markets = JSON.parse(call(['plugins', 'marketplace', 'list', '--json']));
        const market = markets.find(item => (item.id || item.name) === 'agentmouse');
        const sameSource = market?.source?.path && resolve(market.source.path).toLowerCase() === runtimeRoot.toLowerCase();
        zcodeCurrent = !!old && old.version === version && sameSource && !old.diagnostics?.some(item => item.severity === 'error');
        if (!zcodeCurrent) {
          // ZCode's Windows cache replacement can fail on an existing source; retain plugin data during its managed reinstall.
          if (old) call(['plugins', 'uninstall', result.plugin, '--keep-data', '--force']);
          if (market) call(['plugins', 'marketplace', 'remove', 'agentmouse']);
        }
      }
      const addMarketplace = agent === 'codex' ? ['plugin', 'marketplace', 'add', runtimeRoot, '--json'] : ['plugins', 'marketplace', 'add', runtimeRoot];
      try { if (!zcodeCurrent) call(addMarketplace); }
      catch (error) {
        if (agent !== 'codex' || !/marketplace 'agentmouse' is already added from a different source/.test(error.message)) throw error;
        const previous=installedPlugin('codex',JSON.parse(call(['plugin','list','--marketplace','agentmouse','--json'])));
        if(previous?.installed)call(['plugin','remove',result.plugin,'--json']);
        // Versioned runtime upgrades relocate only this installer's own marketplace.
        call(['plugin', 'marketplace', 'remove', 'agentmouse']); call(addMarketplace);
      }
      if (!zcodeCurrent) call(agent === 'codex' ? ['plugin', 'add', result.plugin, '--json'] : ['plugins', 'install', result.plugin]);
      if (agent === 'zcode') call(['plugins', 'enable', result.plugin]);
      const listing = JSON.parse(call(agent === 'codex' ? ['plugin', 'list', '--marketplace', 'agentmouse', '--json'] : ['plugins', 'list', '--json']));
      const installed = installedPlugin(agent, listing);
      if (!installed || installed.version !== version || installed.enabled !== true || (agent === 'codex' && installed.installed !== true) || installed.diagnostics?.some(item => item.severity === 'error')) throw new Error('The requested plugin version was not reported installed and enabled without errors.');
      result.installed = installed;
    } catch (error) {
      const lockHint = /os error 32|另一个程序正在使用此文件|being used by another process|EBUSY|EPERM/i.test(error.message)
        ? ` Close the ${agent} desktop/CLI app (including system tray) so old AgentMouse plugin cache processes exit, then re-run install.`
        : '';
      throw new Error(`${agent} plugin installation failed: ${error.message}.${lockHint} Some registration steps may have completed; inspect ${agent}'s plugin list. No MCP-only success was reported.`);
    }
  }
  return results;
}
