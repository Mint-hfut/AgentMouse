#!/usr/bin/env node
import { existsSync } from 'node:fs';
import { mkdir, realpath, readFile } from 'node:fs/promises';
import { basename, dirname, join, resolve } from 'node:path';
import { homedir } from 'node:os';
import { fileURLToPath } from 'node:url';
import { execFileSync } from 'node:child_process';
import { createInterface } from 'node:readline/promises';

const root = dirname(fileURLToPath(import.meta.url));
try {
  const options = {};
  for (let i = 2; i < process.argv.length; i++) {
    const key = process.argv[i];
    if (key === '--dry-run') options.dryRun = true;
    else if (key === '--chrome-guide') options.chromeGuide = true;
    else if (['--agent', '--mode', '--browser', '--engine', '--home', '--install-dir', '--profile'].includes(key) && process.argv[i + 1] && !process.argv[i + 1].startsWith('--')) options[key.slice(2)] = process.argv[++i];
    else throw new Error('Usage: node install.mjs [--agent claude-code|codex|zcode|workbuddy|dsh|all] [--mode auto|mcp] [--browser extension|none] [--chrome-guide] [--profile web] [--dry-run] [--home path] [--install-dir path]');
  }
  if (process.platform !== 'win32' || process.arch !== 'x64' || Number(process.versions.node.split('.')[0]) < 18) throw new Error('AgentMouse requires Windows x64 and Node.js 18+.');
  if (options.engine && options.engine !== 'native') throw new Error('AgentMouse now uses a single unified pure-Node MCP engine (no Python/Fusion split).');
  const interactive = !options.agent && process.stdin.isTTY;
  if (!options.agent) {
    if (!process.stdin.isTTY) throw new Error('Use --agent codex (or another supported agent) for unattended installation.');
    const terminal = createInterface({ input: process.stdin, output: process.stdout });
    try {
      console.log('AgentMouse / 选择要接入的 Agent\n1 Claude Code\n2 Codex\n3 ZCode\n4 WorkBuddy\n5 DSH\n6 All / 全部');
      const answer = await terminal.question('Select names or numbers, separated by commas / 输入名称或编号: ');
      options.agent = answer.trim() === '6' ? 'all' : answer.split(',').map(value => ({ 1: 'claude-code', 2: 'codex', 3: 'zcode', 4: 'workbuddy', 5: 'dsh' })[value.trim()] || value.trim()).join(',');
    } finally { terminal.close(); }
  }
  if (!existsSync(join(root, 'node_modules/smol-toml')) || !existsSync(join(root, 'node_modules/yaml'))) {
    if (options.dryRun) throw new Error('Run npm ci --omit=dev --ignore-scripts before a source-checkout dry run. No files were written.');
    const candidates = [process.env.npm_execpath, join(dirname(process.execPath), 'node_modules/npm/bin/npm-cli.js'), ...String(process.env.PATH || '').split(';').map(path => join(path, 'node_modules/npm/bin/npm-cli.js'))].filter(Boolean);
    const npm = candidates.find(path => existsSync(path));
    if (!npm) throw new Error('npm was not found. Install Node.js with npm, or use the complete release ZIP.');
    execFileSync(process.execPath, [npm, 'ci', '--omit=dev', '--ignore-scripts', '--no-audit', '--no-fund'], { cwd: root, stdio: 'inherit', windowsHide: true });
  }
  const { installAgents, normalizeAgents } = await import('./scripts/install-lib.mjs');
  const agents = normalizeAgents(options.agent);
  if (options.mode && !['auto', 'mcp'].includes(options.mode)) throw new Error('--mode must be auto or mcp.');
  if (options.browser && !['extension', 'none'].includes(options.browser)) throw new Error('--browser must be extension or none.');
  if (!options.dryRun && (!existsSync(join(root, 'dist/AgentMouse.exe')) || !existsSync(join(root, 'dist/AgentMouse.Cli.exe')))) (await import('./scripts/build-native.mjs')).buildNative(root);
  const home = options.home ? resolve(options.home) : homedir();
  const version = JSON.parse(await readFile(join(root, 'package.json'), 'utf8')).version;
  let runtimeRoot = resolve(options['install-dir'] || join(options.home ? home : (process.env.LOCALAPPDATA || join(home, 'AppData/Local')), 'AgentMouse/' + version));
  // Keep an existing managed marketplace stable while a previous DLL is resident.
  if (!options['install-dir'] && options.mode !== 'mcp' && agents.includes('codex')) {
    const { parse } = await import('smol-toml');
    try {
      const config = parse(await readFile(join(options.home ? join(home, '.codex') : (process.env.CODEX_HOME || join(home, '.codex')), 'config.toml'), 'utf8'));
      const previous = config.marketplaces?.agentmouse;
      if (previous?.source_type === 'local') {
        const path = await realpath(previous.source);
        if (basename(dirname(path)).toLowerCase() === 'agentmouse' && !basename(path).endsWith('-fusion') && existsSync(join(path, '.agents/plugins/marketplace.json'))) runtimeRoot = path;
      }
    } catch (error) { if (error.code !== 'ENOENT') throw error; }
  }
  // Packaged Windows hosts can redirect LocalAppData; persist the physical path for other processes.
  if (!options.dryRun) { await mkdir(runtimeRoot, { recursive: true }); runtimeRoot = await realpath(runtimeRoot); }
  const env = options.home ? { ...process.env, LOCALAPPDATA: join(home, 'AppData', 'Local'), APPDATA: join(home, 'AppData', 'Roaming'), CODEX_HOME: join(home, '.codex'), ZCODE_STORAGE_DIR: join(home, '.zcode'), CLAUDE_CONFIG_DIR: join(home, '.claude'), DSH_HOME: join(home, '.dsh'), AGENTMOUSE_HOME: join(home, '.agentmouse') } : process.env;
  const { installPlugins, findClient, syncClaudeDesktopMcp, syncClaudeCoworkPlugins, installDshBundle, findDshCli } = await import('./scripts/install-plugins.mjs');
  const native = options.mode === 'mcp' ? [] : agents.filter(name => {
    if (name === 'codex' || name === 'zcode') return true;
    if (name === 'claude-code') { try { findClient('claude-code', env); return true; } catch { return false; } }
    return false;
  });
  const dshProfile = options.profile || 'web';
  const useDshBundle = options.mode !== 'mcp' && agents.includes('dsh') && !!findDshCli(env) && existsSync(join(env.DSH_HOME || join(home, '.dsh'), 'profiles', dshProfile, 'package.json'));
  const mcp = agents.filter(name => !native.includes(name) && !(name === 'dsh' && useDshBundle));
  const plugins = await installPlugins({ agents: native, sourceRoot: root, runtimeRoot, home, dryRun: !!options.dryRun, env });
  const connections = mcp.length ? await installAgents({ agents: mcp, sourceRoot: root, runtimeRoot, home, profile: dshProfile, dryRun: !!options.dryRun, env }) : null;
  if (useDshBundle) {
    if (!options.dryRun && !native.length && !mcp.length) {
      const { copyRuntime } = await import('./scripts/install-lib.mjs');
      await copyRuntime(root, runtimeRoot);
    }
    const activeMcp = join(native.length ? join(runtimeRoot, 'plugin') : runtimeRoot, 'mcp-server.mjs');
    const dshBundle = await installDshBundle({ sourceRoot: root, runtimeRoot, mcpEntryPath: activeMcp, version, profile: dshProfile, home, env, dryRun: !!options.dryRun });
    if (dshBundle) plugins.push(dshBundle);
  }
  const claudeDesktopConfigs = agents.includes('claude-code')
    ? await syncClaudeDesktopMcp({ mcpEntryPath: join(native.length ? join(runtimeRoot, 'plugin') : runtimeRoot, 'mcp-server.mjs'), home, env, dryRun: !!options.dryRun })
    : [];
  const claudeCoworkPlugins = agents.includes('claude-code') && options.mode !== 'mcp'
    ? await syncClaudeCoworkPlugins({ sourceRoot: root, version, home, env, dryRun: !!options.dryRun })
    : [];
  const { setupBrowserBridge, guidedBrowserInstall } = await import('./scripts/browser-setup.mjs');
  const browserSource = options.dryRun ? root : native.length ? join(runtimeRoot, 'plugin') : runtimeRoot;
  const browser = options.browser === 'none' ? null : await setupBrowserBridge({ sourceRoot: browserSource, home, env, dryRun: !!options.dryRun });
  console.log(JSON.stringify({ plugins, connections, ...(claudeDesktopConfigs.length ? { claudeDesktopConfigs } : {}), ...(claudeCoworkPlugins.length ? { claudeCoworkPlugins } : {}), browser }, null, 2));
  if (browser && !options.dryRun) {
    let launchGuide = !!options.chromeGuide;
    if (!launchGuide && interactive) {
      const terminal = createInterface({ input: process.stdin, output: process.stdout });
      try {
        const reply = (await terminal.question('\n现在一键引导加载 Chrome 后台扩展吗？(y/N) / Launch guided Chrome extension setup now? (y/N): ')).trim().toLowerCase();
        launchGuide = reply === 'y' || reply === 'yes';
      } finally { terminal.close(); }
    }
    if (launchGuide) {
      await guidedBrowserInstall({ sourceRoot: browserSource, home, env });
    } else {
      console.log('Chrome extension prepared at: ' + browser.extensionDirectory);
      console.log('Tip: Double-click install-chrome-extension.cmd (or run `node agentmouse.mjs browser-install`) anytime for 5-second guided Chrome extension setup.');
    }
  }
  const nativeList = plugins.map(p => p.agent);
  console.log(options.dryRun ? 'Dry run: no settings or runtime files were changed.' : `Installed. Native plugins: ${nativeList.join(', ') || 'none'}. MCP + skills only: ${mcp.join(', ') || 'none'}. Refresh/restart selected agents. An authorized task can enable input through pointer_open(allowInput=true).`);
} catch (error) { console.error('AgentMouse: ' + error.message); process.exitCode = 1; }
