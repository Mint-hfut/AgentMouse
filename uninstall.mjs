#!/usr/bin/env node
import { createInterface } from 'node:readline/promises';
import { resolve } from 'node:path';
import { homedir } from 'node:os';
import { join } from 'node:path';
import { uninstallAgentMouse } from './scripts/uninstall-lib.mjs';

try {
  const options = {};
  for (let i = 2; i < process.argv.length; i++) {
    const key = process.argv[i];
    if (key === '--dry-run') options.dryRun = true;
    else if (key === '--keep-runtime') options.purgeRuntime = false;
    else if (key === '--purge') options.purgeRuntime = true;
    else if (key === '--yes' || key === '-y') options.yes = true;
    else if (['--agent', '--home', '--profile'].includes(key) && process.argv[i + 1] && !process.argv[i + 1].startsWith('--')) options[key.slice(2)] = process.argv[++i];
    else throw new Error('Usage: node uninstall.mjs [--agent claude-code|codex|zcode|workbuddy|dsh|all] [--profile web] [--keep-runtime] [--purge] [--dry-run] [--yes] [--home path]');
  }

  const interactive = !options.agent && process.stdin.isTTY;
  if (!options.agent) {
    if (!process.stdin.isTTY) throw new Error('Use --agent all (or another supported agent) for unattended uninstallation.');
    const terminal = createInterface({ input: process.stdin, output: process.stdout });
    try {
      console.log('AgentMouse / 选择要卸载的 Agent\n1 Claude Code\n2 Codex\n3 ZCode\n4 WorkBuddy\n5 DSH\n6 All / 全部卸载（同时清理本机运行目录与浏览器桥接）');
      const answer = await terminal.question('Select names or numbers, separated by commas / 输入名称或编号 [6]: ');
      const trimmed = answer.trim() || '6';
      options.agent = trimmed === '6'
        ? 'all'
        : trimmed.split(',').map(value => ({ 1: 'claude-code', 2: 'codex', 3: 'zcode', 4: 'workbuddy', 5: 'dsh' })[value.trim()] || value.trim()).join(',');
      if (!options.yes && !options.dryRun) {
        const confirm = (await terminal.question(`确认卸载 (${options.agent})？将只移除 AgentMouse 相关配置与文件，不影响其他插件 (y/N): `)).trim().toLowerCase();
        if (confirm !== 'y' && confirm !== 'yes') {
          console.log('已取消卸载。');
          process.exit(0);
        }
      }
    } finally {
      terminal.close();
    }
  }

  const home = options.home ? resolve(options.home) : homedir();
  const env = options.home
    ? {
        ...process.env,
        LOCALAPPDATA: join(home, 'AppData', 'Local'),
        CODEX_HOME: join(home, '.codex'),
        ZCODE_STORAGE_DIR: join(home, '.zcode'),
        CLAUDE_CONFIG_DIR: join(home, '.claude'),
        DSH_HOME: join(home, '.dsh'),
        AGENTMOUSE_HOME: join(home, '.agentmouse'),
      }
    : process.env;

  const report = await uninstallAgentMouse({
    agents: options.agent,
    home,
    env,
    profile: options.profile || null,
    purgeRuntime: options.purgeRuntime,
    dryRun: !!options.dryRun,
  });

  console.log(JSON.stringify(report, null, 2));
  if (report.warnings.length) {
    console.log('\n注意 / Warnings:');
    for (const w of report.warnings) console.log('  - ' + w);
  }
  console.log(options.dryRun
    ? '\nDry run complete: no files or settings were modified.'
    : '\nAgentMouse 卸载完成。如在 Chrome 中加载过扩展，可在 chrome://extensions 页面顺手点「移除」；重启对应 Agent 客户端即可生效。');
  if (interactive && report.warnings.length) process.exitCode = 0;
} catch (error) {
  console.error('AgentMouse uninstall: ' + error.message);
  process.exitCode = 1;
}
