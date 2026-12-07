import { existsSync } from 'node:fs';
import { readFile, writeFile, rm, rename, unlink, mkdir, readdir, lstat, realpath } from 'node:fs/promises';
import { execFileSync } from 'node:child_process';
import { join, dirname, resolve } from 'node:path';
import { homedir } from 'node:os';
import { randomUUID } from 'node:crypto';
import { parse as parseToml, stringify as stringifyToml } from 'smol-toml';
import { parseDocument, isSeq, isMap } from 'yaml';
import { AGENTS, hostPaths, normalizeAgents } from './install-lib.mjs';
import { findClient, findClaudeDesktopConfigPaths, findClaudeCoworkOrgDirs, findDshCli, installedPlugin } from './install-plugins.mjs';
import { bridgeConfig, shutdownBridge } from '../bridge-client.mjs';

export const AGENTMOUSE_SKILLS = ['agentmouse', 'agentmouse-doctor', 'agentmouse-start', 'agentmouse-status', 'agentmouse-stop'];
const yamlOptions = { customTags: [{ tag: 'tag:yaml.org,2002:js', resolve: value => value }] };

async function optionalRead(path) {
  try { return await readFile(path); }
  catch (error) { if (error.code === 'ENOENT') return null; throw error; }
}

async function destinationPath(path) {
  try { const info = await lstat(path); return info.isSymbolicLink() ? await realpath(path) : path; }
  catch (error) { if (error.code === 'ENOENT') return path; throw error; }
}

async function atomicWrite(path, bytes) {
  await mkdir(dirname(path), { recursive: true });
  const temp = path + '.agentmouse-uninstall-' + randomUUID() + '.tmp';
  try {
    await writeFile(temp, bytes, { mode: 0o600, flag: 'wx' });
    await rename(temp, path);
  } finally {
    await unlink(temp).catch(error => { if (error.code !== 'ENOENT') throw error; });
  }
}

export function unmergeJson(text, keys) {
  if (!text.trim()) return { changed: false, text };
  const root = JSON.parse(text.replace(/^\uFEFF/, ''));
  if (!root || typeof root !== 'object' || Array.isArray(root)) return { changed: false, text };
  let current = root;
  for (const key of keys) {
    if (!current[key] || typeof current[key] !== 'object' || Array.isArray(current[key])) return { changed: false, text };
    current = current[key];
  }
  if (!Object.prototype.hasOwnProperty.call(current, 'agentmouse')) return { changed: false, text };
  delete current.agentmouse;
  return { changed: true, text: JSON.stringify(root, null, 2) + '\n' };
}

export function unmergeCodex(text) {
  if (!text.trim()) return { changed: false, text };
  const cleaned = text.replace(/\r?\n*^# BEGIN AgentMouse MCP \(managed by installer\)\r?\n[\s\S]*?^# END AgentMouse MCP[^\r\n]*\r?\n?/gm, '\n');
  if (cleaned !== text) {
    const normalized = cleaned.replace(/^\r?\n+/, '').replace(/\n{3,}/g, '\n\n');
    try {
      const parsed = parseToml(normalized.replace(/^\uFEFF/, ''));
      if (!parsed.mcp_servers?.agentmouse) return { changed: true, text: normalized ? normalized.trimEnd() + '\n' : '' };
    } catch {}
  }
  const parsed = parseToml(text.replace(/^\uFEFF/, ''));
  if (!parsed.mcp_servers || !Object.prototype.hasOwnProperty.call(parsed.mcp_servers, 'agentmouse')) return { changed: false, text };
  delete parsed.mcp_servers.agentmouse;
  if (!Object.keys(parsed.mcp_servers).length) delete parsed.mcp_servers;
  const output = stringifyToml(parsed).trimEnd();
  return { changed: true, text: output ? output + '\n' : '' };
}

export function unmergeDsh(text) {
  if (!text.trim()) return { changed: false, text };
  const doc = parseDocument(text, yamlOptions);
  if (doc.errors.length || !isSeq(doc.contents)) return { changed: false, text };
  let changed = false;
  for (const item of doc.contents.items) {
    if (!isMap(item)) continue;
    const inserted = item.get('insert', true);
    if (isSeq(inserted)) {
      const before = inserted.items.length;
      inserted.items = inserted.items.filter(node => !isMap(node) || node.get('id') !== 'agentmouse-mcp');
      if (inserted.items.length !== before) changed = true;
    }
  }
  if (!changed) return { changed: false, text };
  doc.contents.items = doc.contents.items.filter(item => !(isMap(item) && item.items.length === 1 && isSeq(item.get('insert', true)) && !item.get('insert', true).items.length));
  const output = doc.toString();
  if (parseDocument(output, yamlOptions).errors.length) throw new Error('Generated DSH patch did not validate after removal.');
  return { changed: true, text: output };
}

export async function stopAgentMouseProcesses({ env = process.env, dryRun = false } = {}) {
  const stopped = [];
  if (dryRun) return stopped;
  try {
    const cfg = await bridgeConfig(env);
    if (cfg && await shutdownBridge(cfg)) stopped.push('bridge-daemon (graceful /shutdown)');
  } catch {}
  if (process.platform === 'win32') {
    const ps = `
$targets = Get-CimInstance Win32_Process | Where-Object {
  $_.ProcessId -ne $PID -and (
    $_.Name -in @('AgentMouse.exe', 'AgentMouse.Cli.exe') -or
    ($_.Name -eq 'node.exe' -and ($_.CommandLine -like '*bridge-daemon.mjs*' -or $_.CommandLine -like '*\\AgentMouse\\*mcp-server.mjs*' -or $_.CommandLine -like '*plugins\\cache\\agentmouse*'))
  )
}
foreach ($p in $targets) {
  Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue
  Write-Output ("$($p.Name):$($p.ProcessId)")
}`;
    try {
      const out = execFileSync('powershell.exe', ['-NoProfile', '-Command', ps], { encoding: 'utf8', windowsHide: true, timeout: 10000, stdio: ['ignore', 'pipe', 'ignore'] }).trim();
      if (out) stopped.push(...out.split(/\r?\n/).map(s => s.trim()).filter(Boolean));
    } catch {}
  }
  return stopped;
}

async function safeRemovePath(targetPath, { dryRun, removed, warnings }) {
  if (!existsSync(targetPath)) return;
  if (dryRun) { removed.push(targetPath); return; }
  try {
    await rm(targetPath, { recursive: true, force: true, maxRetries: 3, retryDelay: 250 });
    removed.push(targetPath);
  } catch (error) {
    warnings.push(`Could not fully remove ${targetPath} (${error.code || error.message}). If a loaded DLL or open desktop app holds it, close that app or restart Windows and delete it.`);
  }
}

export async function uninstallAgentMouse({
  agents = 'all',
  home = homedir(),
  env = process.env,
  profile = null,
  purgeRuntime = null,
  dryRun = false,
  skipStop = false,
  clients = {},
  run = execFileSync,
} = {}) {
  const names = normalizeAgents(Array.isArray(agents) ? agents.join(',') : agents);
  const allSelected = names.length === AGENTS.length;
  const shouldPurge = purgeRuntime ?? allSelected;
  home = resolve(home);

  const report = {
    agents: names,
    dryRun: !!dryRun,
    stopped: [],
    pluginsRemoved: [],
    configsUpdated: [],
    pathsRemoved: [],
    warnings: [],
  };

  if (!skipStop) {
    report.stopped = await stopAgentMouseProcesses({ env, dryRun });
  }

  // 1. Uninstall native plugins (Codex, ZCode, and Claude Code if installed as plugin)
  for (const agent of names) {
    if (!['codex', 'zcode', 'claude-code'].includes(agent)) continue;
    let client = clients[agent];
    if (!client) {
      try { client = findClient(agent, env); } catch {}
    }
    if (!client) continue;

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
    const call = args => run(client.executable, [...client.args, ...args], {
      cwd: home,
      env: clientEnv,
      encoding: 'utf8',
      stdio: ['ignore', 'pipe', 'pipe'],
      windowsHide: true,
      timeout: 60000,
      maxBuffer: 8 * 1024 * 1024,
    });

    try {
      if (agent === 'codex') {
        const list = JSON.parse(call(['plugin', 'list', '--marketplace', 'agentmouse', '--json']));
        const old = installedPlugin('codex', list);
        if (old?.installed) {
          if (!dryRun) call(['plugin', 'remove', 'agentmouse@agentmouse', '--json']);
          report.pluginsRemoved.push('codex:agentmouse@agentmouse');
        }
        try {
          const toml = await optionalRead(join(clientEnv.CODEX_HOME, 'config.toml'));
          if (toml && /\[marketplaces\.agentmouse\]/.test(toml.toString('utf8'))) {
            if (!dryRun) call(['plugin', 'marketplace', 'remove', 'agentmouse']);
            report.pluginsRemoved.push('codex:marketplace:agentmouse');
          }
        } catch {}
      } else if (agent === 'zcode') {
        const list = JSON.parse(call(['plugins', 'list', '--json']));
        const old = installedPlugin('zcode', list);
        if (old) {
          if (!dryRun) call(['plugins', 'uninstall', 'agentmouse@agentmouse', '--force']);
          report.pluginsRemoved.push('zcode:agentmouse@agentmouse');
        }
        const markets = JSON.parse(call(['plugins', 'marketplace', 'list', '--json']));
        if (Array.isArray(markets) && markets.some(m => (m.id || m.name) === 'agentmouse')) {
          if (!dryRun) call(['plugins', 'marketplace', 'remove', 'agentmouse']);
          report.pluginsRemoved.push('zcode:marketplace:agentmouse');
        }
      } else if (agent === 'claude-code') {
        const list = JSON.parse(call(['plugin', 'list', '--json']));
        const old = installedPlugin('claude-code', list);
        if (old) {
          if (!dryRun) call(['plugin', 'uninstall', 'agentmouse@agentmouse']);
          report.pluginsRemoved.push('claude-code:agentmouse@agentmouse');
        }
        const markets = JSON.parse(call(['plugin', 'marketplace', 'list', '--json']));
        if (Array.isArray(markets) && markets.some(m => (m.id || m.name) === 'agentmouse')) {
          if (!dryRun) call(['plugin', 'marketplace', 'remove', 'agentmouse']);
          report.pluginsRemoved.push('claude-code:marketplace:agentmouse');
        }
      }
    } catch (error) {
      const lockHint = /os error 32|另一个程序正在使用此文件|being used by another process|EBUSY|EPERM/i.test(error.message)
        ? ` (Close ${agent} desktop/CLI app including tray, then re-run uninstall)`
        : '';
      report.warnings.push(`${agent} plugin removal warning: ${error.message}${lockHint}`);
    }
  }

  // 2. Clean host MCP configs, skills, and commands surgically
  for (const agent of names) {
    if (agent === 'dsh') {
      const dshHome = env.DSH_HOME || join(home, '.dsh');
      const profilesToCheck = new Set(profile ? [profile] : ['web', 'desktop']);
      try {
        for (const entry of await readdir(join(dshHome, 'profiles'), { withFileTypes: true })) {
          if (entry.isDirectory() && entry.name !== 'node_modules') profilesToCheck.add(entry.name);
        }
      } catch {}
      for (const prof of profilesToCheck) {
        const pkgPath = join(dshHome, 'profiles', prof, 'package.json');
        if (existsSync(pkgPath) && prof !== 'desktop') {
          try {
            const pkg = JSON.parse((await readFile(pkgPath, 'utf8')).replace(/^\uFEFF/, ''));
            if (pkg?.dependencies?.['@local/agentmouse'] || pkg?.dsh?.profile?.bundles?.includes('@local/agentmouse')) {
              const dshCli = clients.dsh || findDshCli(env);
              if (dshCli) {
                if (!dryRun) {
                  run(dshCli.executable, [...dshCli.args, 'plugin', '--profile', prof, 'remove', '@local/agentmouse'], {
                    cwd: home,
                    env: { ...env, USERPROFILE: home, HOME: home, DSH_HOME: dshHome },
                    encoding: 'utf8',
                    stdio: ['ignore', 'pipe', 'pipe'],
                    windowsHide: true,
                    timeout: 60000,
                    maxBuffer: 8 * 1024 * 1024,
                  });
                }
                report.pluginsRemoved.push(`dsh:${prof}:@local/agentmouse`);
              }
            }
          } catch (error) {
            report.warnings.push(`dsh (${prof}) bundle removal warning: ${error.message}`);
          }
        }
        const patchPath = join(dshHome, 'profiles', prof, 'cordis.patch.yml');
        const resolved = await destinationPath(patchPath);
        const before = await optionalRead(resolved);
        if (!before) continue;
        const result = unmergeDsh(before.toString('utf8'));
        if (result.changed) {
          if (!dryRun) await atomicWrite(resolved, Buffer.from(result.text, 'utf8'));
          report.configsUpdated.push(resolved);
        }
      }
      for (const skill of AGENTMOUSE_SKILLS) {
        await safeRemovePath(join(dshHome, 'skills', skill), { dryRun, removed: report.pathsRemoved, warnings: report.warnings });
      }
      continue;
    }

    const paths = hostPaths(agent, home, 'web', env);
    const configPath = await destinationPath(paths.config);
    const before = await optionalRead(configPath);
    if (before) {
      const text = before.toString('utf8');
      const result = paths.format === 'toml' ? unmergeCodex(text) : unmergeJson(text, paths.keys);
      if (result.changed) {
        if (!dryRun) await atomicWrite(configPath, Buffer.from(result.text, 'utf8'));
        report.configsUpdated.push(configPath);
      }
    }
    for (const skill of AGENTMOUSE_SKILLS) {
      await safeRemovePath(join(paths.skills, skill), { dryRun, removed: report.pathsRemoved, warnings: report.warnings });
    }
    if (paths.commands) {
      await safeRemovePath(paths.commands, { dryRun, removed: report.pathsRemoved, warnings: report.warnings });
    }
    if (agent === 'claude-code') {
      for (const desktopCfg of findClaudeDesktopConfigPaths(home, env)) {
        const resolvedDesktop = await destinationPath(desktopCfg);
        const beforeDesktop = await optionalRead(resolvedDesktop);
        if (!beforeDesktop) continue;
        const desktopRes = unmergeJson(beforeDesktop.toString('utf8'), ['mcpServers']);
        if (desktopRes.changed) {
          if (!dryRun) await atomicWrite(resolvedDesktop, Buffer.from(desktopRes.text, 'utf8'));
          report.configsUpdated.push(resolvedDesktop);
        }
      }
      for (const orgDir of findClaudeCoworkOrgDirs(home, env)) {
        const coworkDir = join(orgDir, 'cowork_plugins');
        for (const [file, keys] of [
          [join(coworkDir, 'known_marketplaces.json'), []],
          [join(coworkDir, 'installed_plugins.json'), ['plugins']],
          [join(orgDir, 'cowork_settings.json'), ['enabledPlugins']],
        ]) {
          const beforeFile = await optionalRead(file);
          if (!beforeFile) continue;
          const targetKey = keys.length === 0 ? 'agentmouse' : 'agentmouse@agentmouse';
          try {
            const parsed = JSON.parse(beforeFile.toString('utf8').replace(/^\uFEFF/, ''));
            let cur = parsed;
            for (const k of keys) cur = cur?.[k];
            if (cur && Object.prototype.hasOwnProperty.call(cur, targetKey)) {
              delete cur[targetKey];
              if (!dryRun) await atomicWrite(file, Buffer.from(JSON.stringify(parsed, null, 2) + '\n', 'utf8'));
              report.configsUpdated.push(file);
            }
          } catch {}
        }
        await safeRemovePath(join(coworkDir, 'marketplaces', 'agentmouse'), { dryRun, removed: report.pathsRemoved, warnings: report.warnings });
        await safeRemovePath(join(coworkDir, 'cache', 'agentmouse'), { dryRun, removed: report.pathsRemoved, warnings: report.warnings });
      }
    }
  }

  // 3. Remove AgentMouse local runtime & browser bridge state when purging / uninstalling all
  if (shouldPurge) {
    const localAppData = env.LOCALAPPDATA || join(home, 'AppData/Local');
    const agentMouseHome = env.AGENTMOUSE_HOME || join(home, '.agentmouse');
    await safeRemovePath(join(localAppData, 'AgentMouse'), { dryRun, removed: report.pathsRemoved, warnings: report.warnings });
    await safeRemovePath(agentMouseHome, { dryRun, removed: report.pathsRemoved, warnings: report.warnings });
  }

  return report;
}
