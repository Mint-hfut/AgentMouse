import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { execFileSync } from 'node:child_process';
import { join, resolve } from 'node:path';
import { homedir } from 'node:os';
import { copyRuntime, mergeJson } from './install-lib.mjs';

function readdirSafe(dir) {
  try { return readdirSync(dir); } catch { return []; }
}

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

function findClaudeDesktopCli(env = process.env) {
  const local = env.LOCALAPPDATA || join(homedir(), 'AppData/Local');
  const roaming = env.APPDATA || join(homedir(), 'AppData/Roaming');
  for (const base of [join(local, 'Claude-3p/claude-code'), join(local, 'Claude/claude-code'), join(roaming, 'Claude/claude-code')]) {
    if (!existsSync(base)) continue;
    const versions = readdirSafe(base).sort((a, b) => b.localeCompare(a, undefined, { numeric: true }));
    for (const ver of versions) {
      const verDir = join(base, ver);
      for (const sub of readdirSafe(verDir)) {
        const exe = join(verDir, sub, 'claude.exe');
        if (existsSync(exe)) return { executable: exe, args: [] };
      }
      const direct = join(verDir, 'claude.exe');
      if (existsSync(direct)) return { executable: direct, args: [] };
    }
  }
  for (const bin of ['claude.exe', 'claude.cmd']) {
    try {
      const found = execFileSync('where.exe', [bin], { encoding: 'utf8', windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'] }).trim().split(/\r?\n/).find(f => existsSync(f));
      if (found) return bin.endsWith('.cmd') ? { executable: 'cmd.exe', args: ['/c', found] } : { executable: found, args: [] };
    } catch {}
  }
  return null;
}

export function findClaudeDesktopConfigPaths(home = homedir(), env = process.env) {
  const local = env.LOCALAPPDATA || join(home, 'AppData/Local');
  const roaming = env.APPDATA || join(home, 'AppData/Roaming');
  const targets = new Set();
  const localCfg = join(local, 'Claude', 'claude_desktop_config.json');
  const local3pDir = join(local, 'Claude-3p');
  if (existsSync(localCfg)) {
    try {
      const parsed = JSON.parse(readFileSync(localCfg, 'utf8').replace(/^\uFEFF/, ''));
      if (parsed?.deploymentMode === '3p' && existsSync(local3pDir)) {
        targets.add(join(local3pDir, 'claude_desktop_config.json'));
      } else {
        targets.add(localCfg);
      }
    } catch {
      targets.add(localCfg);
    }
  } else if (existsSync(join(local3pDir, 'claude_desktop_config.json'))) {
    targets.add(join(local3pDir, 'claude_desktop_config.json'));
  }
  const roamingDir = join(roaming, 'Claude');
  if (existsSync(roamingDir)) {
    targets.add(join(roamingDir, 'claude_desktop_config.json'));
  }
  return [...targets];
}

export async function syncClaudeDesktopMcp({ mcpEntryPath, home = homedir(), env = process.env, dryRun = false } = {}) {
  const paths = findClaudeDesktopConfigPaths(home, env);
  if (!paths.length) return [];
  const server = { command: process.execPath, args: [resolve(mcpEntryPath)] };
  const updated = [];
  for (const file of paths) {
    let before = '';
    try { before = await readFile(file, 'utf8'); } catch (e) { if (e.code !== 'ENOENT') throw e; }
    const after = mergeJson(before, ['mcpServers'], server);
    if (after !== before) {
      if (!dryRun) {
        await writeFile(file + '.agentmouse.bak', before, { mode: 0o600 }).catch(() => {});
        await writeFile(file, after, { mode: 0o600 });
      }
      updated.push(file);
    }
  }
  return updated;
}

export function findClaudeCoworkOrgDirs(home = homedir(), env = process.env) {
  const local = env.LOCALAPPDATA || join(home, 'AppData/Local');
  const roaming = env.APPDATA || join(home, 'AppData/Roaming');
  const bases = [
    join(local, 'Claude-3p', 'local-agent-mode-sessions'),
    join(local, 'Claude', 'local-agent-mode-sessions'),
    join(roaming, 'Claude', 'local-agent-mode-sessions'),
  ];
  const dirs = [];
  for (const base of bases) {
    if (!existsSync(base)) continue;
    for (const account of readdirSafe(base)) {
      if (account === 'plugin-cache' || account === 'skills-plugin' || !/^[a-f0-9-]{8,}$/i.test(account)) continue;
      const acctDir = join(base, account);
      for (const org of readdirSafe(acctDir)) {
        if (!/^[a-f0-9-]{8,}$/i.test(org)) continue;
        const orgDir = join(acctDir, org);
        if (existsSync(join(orgDir, 'cowork_account_settings.json')) || existsSync(join(orgDir, 'cowork_settings.json')) || existsSync(join(orgDir, 'cowork_plugins'))) {
          dirs.push(orgDir);
        }
      }
    }
  }
  return dirs;
}

export async function syncClaudeCoworkPlugins({ sourceRoot, version, home = homedir(), env = process.env, dryRun = false } = {}) {
  const orgDirs = findClaudeCoworkOrgDirs(home, env);
  if (!orgDirs.length) return [];
  const updated = [];
  const now = new Date().toISOString();
  for (const orgDir of orgDirs) {
    const pluginsDir = join(orgDir, 'cowork_plugins');
    const marketDir = join(pluginsDir, 'marketplaces', 'agentmouse');
    const marketPluginDir = join(marketDir, 'plugin');
    const cacheDir = join(pluginsDir, 'cache', 'agentmouse', 'agentmouse', version);
    if (!dryRun) {
      await mkdir(join(marketDir, '.claude-plugin'), { recursive: true });
      await copyRuntime(sourceRoot, marketPluginDir);
      await writeFile(join(marketDir, '.claude-plugin', 'marketplace.json'), JSON.stringify({
        name: 'agentmouse',
        owner: { name: 'Mint-hfut' },
        description: 'Background Windows computer use with an independent Agent pointer.',
        plugins: [{ name: 'agentmouse', version, source: './plugin', description: 'Background Windows computer use with an independent Agent pointer.' }],
      }, null, 2) + '\n', { mode: 0o600 });
      await copyRuntime(sourceRoot, cacheDir);

      // 1) cowork_plugins/known_marketplaces.json
      const knownFile = join(pluginsDir, 'known_marketplaces.json');
      let known = {};
      try { known = JSON.parse((await readFile(knownFile, 'utf8')).replace(/^\uFEFF/, '')); } catch {}
      known.agentmouse = {
        source: { source: 'directory', path: marketDir },
        installLocation: marketDir,
        lastUpdated: now,
      };
      await writeFile(knownFile, JSON.stringify(known, null, 2) + '\n', { mode: 0o600 });

      // 2) cowork_plugins/installed_plugins.json
      const installedFile = join(pluginsDir, 'installed_plugins.json');
      let installed = { version: 2, plugins: {} };
      try {
        const parsed = JSON.parse((await readFile(installedFile, 'utf8')).replace(/^\uFEFF/, ''));
        if (parsed && typeof parsed === 'object') installed = { version: 2, plugins: { ...(parsed.plugins || {}) } };
      } catch {}
      installed.plugins['agentmouse@agentmouse'] = [{
        scope: 'user',
        installPath: cacheDir,
        version,
        installedAt: installed.plugins['agentmouse@agentmouse']?.[0]?.installedAt || now,
        lastUpdated: now,
      }];
      await writeFile(installedFile, JSON.stringify(installed, null, 2) + '\n', { mode: 0o600 });

      // 3) cowork_settings.json (enabledPlugins)
      const settingsFile = join(orgDir, 'cowork_settings.json');
      let settings = {};
      try { settings = JSON.parse((await readFile(settingsFile, 'utf8')).replace(/^\uFEFF/, '')); } catch {}
      settings.enabledPlugins = { ...(settings.enabledPlugins || {}), 'agentmouse@agentmouse': true };
      await writeFile(settingsFile, JSON.stringify(settings, null, 2) + '\n', { mode: 0o600 });
    }
    updated.push(pluginsDir);
  }
  return updated;
}

export function findDshCli(env = process.env) {
  const pathDirs = String(env.PATH || '').split(';').filter(Boolean);
  const candidates = [
    join(env.APPDATA || join(homedir(), 'AppData/Roaming'), 'npm/node_modules/@deepseek-ai/dsh/lib/bin.js'),
    ...pathDirs.map(dir => join(dir, 'node_modules/@deepseek-ai/dsh/lib/bin.js')),
  ];
  const entry = candidates.find(file => existsSync(file));
  if (entry) return { executable: process.execPath, args: [entry] };
  for (const bin of ['dsh.exe', 'dsh.cmd']) {
    try {
      const found = execFileSync('where.exe', [bin], { encoding: 'utf8', windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'] }).trim().split(/\r?\n/).find(f => existsSync(f));
      if (found) return bin.endsWith('.cmd') ? { executable: 'cmd.exe', args: ['/c', found] } : { executable: found, args: [] };
    } catch {}
  }
  return null;
}

export async function installDshBundle({ sourceRoot, runtimeRoot, mcpEntryPath, version, profile = 'web', home = homedir(), env = process.env, dryRun = false, run = execFileSync } = {}) {
  const dshCli = findDshCli(env);
  if (!dshCli) return null;
  const dshHome = env.DSH_HOME || join(home, '.dsh');
  const profileDir = join(dshHome, 'profiles', profile);
  if (!existsSync(join(profileDir, 'package.json'))) return null;
  const bundleDir = join(resolve(runtimeRoot), 'dsh-bundle');
  const result = { agent: 'dsh', mode: 'plugin-bundle', package: '@local/agentmouse', profile, bundleDir, dryRun };
  if (dryRun) return result;

  await mkdir(join(bundleDir, 'locale'), { recursive: true });
  await writeFile(join(bundleDir, 'package.json'), JSON.stringify({
    name: '@local/agentmouse',
    version,
    private: true,
    type: 'module',
    exports: { './locale/*.json': './locale/*.json', './icon': './icon.svg' },
    files: ['cordis.patch.yml', 'locale/*.json', 'icon.svg'],
    dsh: { bundle: { patch: './cordis.patch.yml' } },
  }, null, 2) + '\n', { mode: 0o600 });

  const iconSrc = join(sourceRoot, 'assets', 'icon.svg');
  if (existsSync(iconSrc)) await writeFile(join(bundleDir, 'icon.svg'), await readFile(iconSrc));
  await writeFile(join(bundleDir, 'locale', 'zh.json'), JSON.stringify({
    meta: {
      title: 'AgentMouse 后台操控',
      description: '真后台不抢鼠标、不抢前台的 Windows 桌面与 Chrome 标签页自动化（20 个 MCP 工具）。',
    },
  }, null, 2) + '\n', { mode: 0o600 });
  await writeFile(join(bundleDir, 'locale', 'en.json'), JSON.stringify({
    meta: {
      title: 'AgentMouse',
      description: 'Background Windows desktop and Chrome tab automation without hijacking your cursor or focus (20 MCP tools).',
    },
  }, null, 2) + '\n', { mode: 0o600 });

  const { stringify: stringifyYaml } = await import('yaml');
  const patchYaml = stringifyYaml([{
    insert: [{
      id: 'agentmouse-mcp',
      name: '@deepseek-ai/dsh-mcp-client',
      config: {
        serverName: 'agentmouse',
        transport: 'stdio',
        command: process.execPath,
        args: [resolve(mcpEntryPath)],
        failOnStartupError: true,
      },
    }],
  }]);
  await writeFile(join(bundleDir, 'cordis.patch.yml'), patchYaml, { mode: 0o600 });

  const dshEnv = { ...env, USERPROFILE: home, HOME: home, DSH_HOME: dshHome };
  const linkSpec = 'link:' + bundleDir.replace(/\\/g, '/');
  run(dshCli.executable, [...dshCli.args, 'plugin', '--profile', profile, 'add', linkSpec], {
    cwd: runtimeRoot,
    env: dshEnv,
    encoding: 'utf8',
    stdio: ['ignore', 'pipe', 'pipe'],
    windowsHide: true,
    timeout: 120000,
    maxBuffer: 8 * 1024 * 1024,
  });

  // Remove any legacy raw cordis.patch.yml entry so agentmouse-mcp is not mounted twice.
  const patchPath = join(profileDir, 'cordis.patch.yml');
  if (existsSync(patchPath)) {
    const { unmergeDsh } = await import('./uninstall-lib.mjs');
    const before = await readFile(patchPath, 'utf8');
    const cleaned = unmergeDsh(before);
    if (cleaned.changed) await writeFile(patchPath, cleaned.text, { mode: 0o600 });
  }
  // Ensure AgentMouse skills are also synced into ~/.dsh/skills/
  const { readdir } = await import('node:fs/promises');
  const skillsSrc = join(sourceRoot, 'skills');
  for (const entry of await readdir(skillsSrc, { withFileTypes: true })) {
    if (!entry.isDirectory()) continue;
    const dstDir = join(dshHome, 'skills', entry.name);
    await mkdir(dstDir, { recursive: true });
    for (const file of await readdir(join(skillsSrc, entry.name), { withFileTypes: true })) {
      if (file.isFile()) await writeFile(join(dstDir, file.name), await readFile(join(skillsSrc, entry.name, file.name)));
    }
  }
  result.installed = true;
  return result;
}

export function findClient(agent, env = process.env) {
  if (agent === 'codex') {
    const desktop = findCodexDesktop(env);
    if (desktop) return { executable: desktop, args: [] };
  }
  if (agent === 'claude-code') {
    const claude = findClaudeDesktopCli(env);
    if (claude) return claude;
    throw new Error('claude-code plugin CLI was not found. Install Claude Desktop or Claude Code CLI, or choose --mode mcp.');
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
  const names = agents.filter(name => ['codex', 'zcode', 'claude-code'].includes(name));
  if (!names.length) return [];
  // Resolve every selected client before installing any one; never silently downgrade to MCP-only.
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
  await mkdir(join(runtimeRoot, '.claude-plugin'), { recursive: true });
  await writeFile(join(runtimeRoot, '.claude-plugin/marketplace.json'), JSON.stringify({ name: 'agentmouse', owner: { name: 'Mint-hfut' }, description: 'Background Windows computer use with an independent Agent pointer.', plugins: [{ name: 'agentmouse', version, source: './plugin', description: 'Background Windows computer use with an independent Agent pointer.' }] }, null, 2));
  await writeFile(join(runtimeRoot, 'marketplace.json'), JSON.stringify({ name: 'agentmouse', plugins: [{ name: 'agentmouse', version, source: './plugin', description: 'Background Windows computer use with an independent Agent pointer.' }] }, null, 2));
  for (const result of results) {
    const { agent } = result;
    const client = clients[agent];
    const clientEnv = {
      ...env,
      USERPROFILE: home,
      HOME: home,
      ...(agent === 'codex'
        ? { CODEX_HOME: env.CODEX_HOME || join(home, '.codex') }
        : agent === 'zcode'
          ? { ZCODE_STORAGE_DIR: env.ZCODE_STORAGE_DIR || join(home, '.zcode'), ZCODE_DATA_BASE_DIR: home }
          : { CLAUDE_CONFIG_DIR: env.CLAUDE_CONFIG_DIR || join(home, '.claude') }),
    };
    await mkdir(agent === 'codex' ? clientEnv.CODEX_HOME : agent === 'zcode' ? clientEnv.ZCODE_STORAGE_DIR : clientEnv.CLAUDE_CONFIG_DIR, { recursive: true });
    const stateFiles = agent === 'codex'
      ? [join(clientEnv.CODEX_HOME, 'config.toml')]
      : agent === 'zcode'
        ? ['config.json', 'plugins/known_marketplaces.json', 'plugins/installed_plugins.json'].map(file => join(clientEnv.ZCODE_STORAGE_DIR, 'cli', file))
        : ['settings.json', 'plugins/known_marketplaces.json', 'plugins/installed_plugins.json'].map(file => join(clientEnv.CLAUDE_CONFIG_DIR, file));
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
      let alreadyCurrent = false;
      if (agent === 'zcode') {
        const old = installedPlugin(agent, JSON.parse(call(['plugins', 'list', '--json'])));
        const markets = JSON.parse(call(['plugins', 'marketplace', 'list', '--json']));
        const market = markets.find(item => (item.id || item.name) === 'agentmouse');
        const sameSource = market?.source?.path && resolve(market.source.path).toLowerCase() === runtimeRoot.toLowerCase();
        alreadyCurrent = !!old && old.version === version && sameSource && !old.diagnostics?.some(item => item.severity === 'error');
        if (!alreadyCurrent) {
          // ZCode's Windows cache replacement can fail on an existing source; retain plugin data during its managed reinstall.
          if (old) call(['plugins', 'uninstall', result.plugin, '--keep-data', '--force']);
          if (market) call(['plugins', 'marketplace', 'remove', 'agentmouse']);
        }
      } else if (agent === 'claude-code') {
        const old = installedPlugin(agent, JSON.parse(call(['plugin', 'list', '--json'])));
        const markets = JSON.parse(call(['plugin', 'marketplace', 'list', '--json']));
        const market = markets.find(item => (item.id || item.name) === 'agentmouse');
        const marketPath = market?.installLocation || market?.path || market?.source?.path;
        const sameSource = marketPath && resolve(marketPath).toLowerCase() === runtimeRoot.toLowerCase();
        alreadyCurrent = !!old && old.version === version && sameSource;
        if (!alreadyCurrent) {
          if (old) call(['plugin', 'uninstall', result.plugin]);
          if (market) call(['plugin', 'marketplace', 'remove', 'agentmouse']);
        }
      }
      const addMarketplace = agent === 'codex'
        ? ['plugin', 'marketplace', 'add', runtimeRoot, '--json']
        : agent === 'claude-code'
          ? ['plugin', 'marketplace', 'add', runtimeRoot]
          : ['plugins', 'marketplace', 'add', runtimeRoot];
      try { if (!alreadyCurrent) call(addMarketplace); }
      catch (error) {
        if (agent !== 'codex' || !/marketplace 'agentmouse' is already added from a different source/.test(error.message)) throw error;
        const previous=installedPlugin('codex',JSON.parse(call(['plugin','list','--marketplace','agentmouse','--json'])));
        if(previous?.installed)call(['plugin','remove',result.plugin,'--json']);
        // Versioned runtime upgrades relocate only this installer's own marketplace.
        call(['plugin', 'marketplace', 'remove', 'agentmouse']); call(addMarketplace);
      }
      if (!alreadyCurrent) call(agent === 'codex' ? ['plugin', 'add', result.plugin, '--json'] : agent === 'claude-code' ? ['plugin', 'install', result.plugin] : ['plugins', 'install', result.plugin]);
      if (agent === 'zcode') call(['plugins', 'enable', result.plugin]);
      if (agent === 'claude-code') {
        try { call(['plugin', 'enable', result.plugin]); }
        catch (err) { if (!/already enabled/i.test(err.message)) throw err; }
      }
      const listing = JSON.parse(call(agent === 'codex' ? ['plugin', 'list', '--marketplace', 'agentmouse', '--json'] : agent === 'claude-code' ? ['plugin', 'list', '--json'] : ['plugins', 'list', '--json']));
      const installed = installedPlugin(agent, listing);
      if (!installed || installed.version !== version || installed.enabled !== true || (agent === 'codex' && installed.installed !== true) || installed.diagnostics?.some(item => item.severity === 'error')) throw new Error('The requested plugin version was not reported installed and enabled without errors.');
      if (agent === 'claude-code') {
        // Avoid duplicate user-scope MCP conflict when installed as a native Claude plugin.
        const claudeJson = join(home, '.claude.json');
        if (existsSync(claudeJson)) {
          try {
            const raw = await readFile(claudeJson, 'utf8');
            const parsed = JSON.parse(raw.replace(/^\uFEFF/, ''));
            if (parsed?.mcpServers?.agentmouse) {
              delete parsed.mcpServers.agentmouse;
              await writeFile(claudeJson, JSON.stringify(parsed, null, 2) + '\n', { mode: 0o600 });
            }
          } catch {}
        }
      }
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
