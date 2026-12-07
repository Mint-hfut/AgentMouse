import assert from 'node:assert/strict';
import { existsSync } from 'node:fs';
import { mkdtemp, rm, mkdir, writeFile, readFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, dirname, basename, resolve } from 'node:path';
import { installAgents } from './scripts/install-lib.mjs';
import { unmergeJson, unmergeCodex, unmergeDsh, uninstallAgentMouse } from './scripts/uninstall-lib.mjs';

const temp = await mkdtemp(join(tmpdir(), 'agentmouse-uninstall-test-'));
try {
  // 1. Pure config unmerge unit checks
  const jsonIn = JSON.stringify({ mcpServers: { keepMe: { command: 'x' }, agentmouse: { command: 'node' } }, other: true }, null, 2);
  const jsonOut = unmergeJson(jsonIn, ['mcpServers']);
  assert.equal(jsonOut.changed, true);
  assert.deepEqual(JSON.parse(jsonOut.text), { mcpServers: { keepMe: { command: 'x' } }, other: true });
  assert.equal(unmergeJson(jsonOut.text, ['mcpServers']).changed, false);

  const tomlIn = 'model = "gpt-5"\n\n# BEGIN AgentMouse MCP (managed by installer)\n[mcp_servers.agentmouse]\ncommand = "node"\nargs = ["mcp-server.mjs"]\n# END AgentMouse MCP\n\n[projects."e:/foo"]\ntrust_level = "trusted"\n';
  const tomlOut = unmergeCodex(tomlIn);
  assert.equal(tomlOut.changed, true);
  assert.ok(!tomlOut.text.includes('agentmouse'));
  assert.ok(tomlOut.text.includes('model = "gpt-5"'));
  assert.ok(tomlOut.text.includes('trust_level = "trusted"'));
  assert.equal(unmergeCodex(tomlOut.text).changed, false);

  const dshIn = '# keep comment\n- id: keep-plugin\n  config:\n    expr: !!js process.execPath\n- insert:\n    - id: agentmouse-mcp\n      name: "@deepseek-ai/dsh-mcp-client"\n      config:\n        serverName: agentmouse\n';
  const dshOut = unmergeDsh(dshIn);
  assert.equal(dshOut.changed, true);
  assert.ok(!dshOut.text.includes('agentmouse-mcp'));
  assert.ok(dshOut.text.includes('keep comment'));
  assert.ok(dshOut.text.includes('!!js process.execPath'));
  assert.equal(unmergeDsh(dshOut.text).changed, false);

  // 2. Full end-to-end install -> dry-run uninstall -> real uninstall preserving unrelated data
  const home = join(temp, 'home');
  const runtimeRoot = join(home, 'AppData', 'Local', 'AgentMouse', '0.8.0');
  const env = {
    LOCALAPPDATA: join(home, 'AppData', 'Local'),
    CODEX_HOME: join(home, '.codex'),
    ZCODE_STORAGE_DIR: join(home, '.zcode'),
    CLAUDE_CONFIG_DIR: join(home, '.claude'),
    DSH_HOME: join(home, '.dsh'),
    AGENTMOUSE_HOME: join(home, '.agentmouse'),
  };

  await mkdir(join(home, '.claude', 'skills', 'keep-skill'), { recursive: true });
  await writeFile(join(home, '.claude', 'skills', 'keep-skill', 'SKILL.md'), 'keep');
  await writeFile(join(home, '.claude.json'), JSON.stringify({ mcpServers: { unrelated: { command: 'echo' } } }, null, 2));
  await mkdir(join(home, '.dsh', 'profiles', 'web'), { recursive: true });
  await writeFile(join(home, '.dsh', 'profiles', 'web', 'cordis.patch.yml'), '- id: other\n  config:\n    val: !!js process.platform\n');
  await mkdir(join(home, '.agentmouse', 'browser'), { recursive: true });
  await writeFile(join(home, '.agentmouse', 'browser', 'config.json'), '{}');

  await installAgents({ agents: 'all', sourceRoot: resolve('.'), runtimeRoot, home, env });
  assert.ok(existsSync(join(home, '.claude', 'skills', 'agentmouse', 'SKILL.md')));
  assert.ok(existsSync(join(home, '.dsh', 'skills', 'agentmouse', 'SKILL.md')));
  assert.ok(existsSync(runtimeRoot));

  const mockPluginCalls = [];
  const mockClients = {
    codex: { executable: 'mock-codex', args: [] },
    zcode: { executable: 'mock-zcode', args: [] },
    'claude-code': { executable: 'mock-claude', args: [] },
  };
  const mockRun = (exe, args) => {
    mockPluginCalls.push(`${exe}:${args.join(' ')}`);
    if (exe === 'mock-codex' && args[1] === 'list') return JSON.stringify({ installed: [{ name: 'agentmouse', installed: true }] });
    if (exe === 'mock-zcode' && args[1] === 'list') return JSON.stringify([{ name: 'agentmouse', id: 'agentmouse@agentmouse' }]);
    if (exe === 'mock-zcode' && args[1] === 'marketplace' && args[2] === 'list') return JSON.stringify([{ id: 'agentmouse' }]);
    if (exe === 'mock-claude' && args[1] === 'list') return JSON.stringify([{ id: 'agentmouse@agentmouse', version: '0.8.1', enabled: true }]);
    if (exe === 'mock-claude' && args[1] === 'marketplace' && args[2] === 'list') return JSON.stringify([{ name: 'agentmouse' }]);
    return '{}';
  };

  // Dry run must not change anything
  const dry = await uninstallAgentMouse({ agents: 'all', home, env, dryRun: true, skipStop: true, clients: mockClients, run: mockRun });
  assert.equal(dry.dryRun, true);
  assert.ok(dry.configsUpdated.length >= 4);
  assert.ok(existsSync(join(home, '.claude', 'skills', 'agentmouse', 'SKILL.md')));
  assert.ok(existsSync(runtimeRoot));
  assert.ok(!mockPluginCalls.some(c => c.includes('remove') || c.includes('uninstall')));

  // Real uninstall
  mockPluginCalls.length = 0;
  const done = await uninstallAgentMouse({ agents: 'all', home, env, dryRun: false, skipStop: true, clients: mockClients, run: mockRun });
  assert.equal(done.warnings.length, 0);
  assert.ok(mockPluginCalls.includes('mock-codex:plugin remove agentmouse@agentmouse --json'));
  assert.ok(mockPluginCalls.includes('mock-zcode:plugins uninstall agentmouse@agentmouse --force'));
  assert.ok(mockPluginCalls.includes('mock-zcode:plugins marketplace remove agentmouse'));
  assert.ok(mockPluginCalls.includes('mock-claude:plugin uninstall agentmouse@agentmouse'));
  assert.ok(mockPluginCalls.includes('mock-claude:marketplace remove agentmouse') || mockPluginCalls.includes('mock-claude:plugin marketplace remove agentmouse'));

  // AgentMouse removed, unrelated data intact
  assert.ok(!existsSync(join(home, '.claude', 'skills', 'agentmouse')));
  assert.ok(existsSync(join(home, '.claude', 'skills', 'keep-skill', 'SKILL.md')));
  assert.deepEqual(JSON.parse(await readFile(join(home, '.claude.json'), 'utf8')), { mcpServers: { unrelated: { command: 'echo' } } });
  const dshAfter = await readFile(join(home, '.dsh', 'profiles', 'web', 'cordis.patch.yml'), 'utf8');
  assert.ok(!dshAfter.includes('agentmouse-mcp'));
  assert.ok(dshAfter.includes('!!js process.platform'));
  assert.ok(!existsSync(join(home, 'AppData', 'Local', 'AgentMouse')));
  assert.ok(!existsSync(join(home, '.agentmouse')));

  console.log('PASS uninstaller: surgical JSON/TOML/YAML removal, plugin/marketplace cleanup, dry-run safety, unrelated settings preserved, runtime and browser state purged');
} finally {
  assert.equal(dirname(resolve(temp)), resolve(tmpdir()));
  assert.ok(basename(temp).startsWith('agentmouse-uninstall-test-'));
  await rm(temp, { recursive: true, force: true });
}
