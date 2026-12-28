// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// One run of a real client against one stdio MCP server, with a scratch configuration, a
// local model stub for Claude Code and no model at all for Codex. Every process is started
// without a window, and the ones this script started are the ones it ends.
//
// Usage: node run.js <run.json>, whose members are:
//   out       an empty folder for this run
//   client    "claude" (claude -p), "stream" (the stream-json transport the VS Code
//             extension drives), "codex" (codex app-server, no model) or "exec" (codex
//             exec with a model's turns from the stub)
//   exe       the client's executable
//   server    { command, args, env }, registered as the one server, named "probe"
//   steps     for "claude", "stream" and "exec", the model's moves in order:
//             "tool:<name>:<json>", "wait:<ms>" (the next move waits), "text:<words>", a
//             tool named mcp__probe__<tool>; for "codex", the calls: { tool, args },
//             { status: true }, { reload: true } or { sleep }
//   env       variables added to the client's environment
//   codexServer  extra lines for the server's table in Codex's config.toml
//   hold      ms a "stream" client's input stays open after its first turn, 0 when absent
//   bound     the hang detector, in ms, 120000 when absent

const { spawn } = require('child_process');
const fs = require('fs');
const http = require('http');
const path = require('path');

const run = JSON.parse(fs.readFileSync(process.argv[2], 'utf8'));
const OUT = path.resolve(run.out);
const SERVER = 'probe';

fs.mkdirSync(OUT, { recursive: true });

const folder = (name) => {
  const made = path.join(OUT, name);
  fs.mkdirSync(made, { recursive: true });
  return made;
};

const cfg = folder('cfg');
const codexHome = folder('codexhome');
const project = folder('proj');
const log = (line) => fs.appendFileSync(path.join(OUT, 'run.log'), `${new Date().toISOString()} ${line}\n`);

// The run's environment, without anything that says it is started under a client.
const environment = { ...process.env };

for (const name of Object.keys(environment)) {
  if (/^(CLAUDE|ANTHROPIC|CODEX|AI_AGENT|BROWSERAI|MCP_)/i.test(name)) {
    delete environment[name];
  }
}

Object.assign(environment, { CLAUDE_CONFIG_DIR: cfg, CODEX_HOME: codexHome });

const env = run.server.env || {};

// The Messages API and the Responses API, answering each turn with the next move.
const moves = [...(run.steps || [])];

function sse(res, event, data) {
  res.write(`event: ${event}\ndata: ${JSON.stringify(data)}\n\n`);
}

function turn(res, id, move) {
  sse(res, 'message_start', { type: 'message_start', message: { id: `msg_${id}`, type: 'message', role: 'assistant', model: 'claude-sonnet-5', content: [], stop_reason: null, stop_sequence: null, usage: { input_tokens: 10, output_tokens: 1 } } });

  if (move.startsWith('tool:')) {
    const rest = move.slice(5);
    const colon = rest.indexOf(':');
    sse(res, 'content_block_start', { type: 'content_block_start', index: 0, content_block: { type: 'tool_use', id: `toolu_${id}`, name: rest.slice(0, colon), input: {} } });
    sse(res, 'content_block_delta', { type: 'content_block_delta', index: 0, delta: { type: 'input_json_delta', partial_json: rest.slice(colon + 1) } });
  } else {
    sse(res, 'content_block_start', { type: 'content_block_start', index: 0, content_block: { type: 'text', text: '' } });
    sse(res, 'content_block_delta', { type: 'content_block_delta', index: 0, delta: { type: 'text_delta', text: move.replace(/^text:/, '') } });
  }

  sse(res, 'content_block_stop', { type: 'content_block_stop', index: 0 });
  sse(res, 'message_delta', { type: 'message_delta', delta: { stop_reason: move.startsWith('tool:') ? 'tool_use' : 'end_turn', stop_sequence: null }, usage: { output_tokens: 20 } });
  sse(res, 'message_stop', { type: 'message_stop' });
  res.end();
}

function response(res, id, move) {
  const write = (event) => res.write(`event: ${event.type}\ndata: ${JSON.stringify(event)}\n\n`);
  write({ type: 'response.created', response: { id: `resp_${id}` } });

  if (move.startsWith('tool:')) {
    const rest = move.slice(5);
    const colon = rest.indexOf(':');
    // mcp__<server>__<tool>, whose tool may carry an underscore of its own.
    const called = rest.slice(0, colon), end = called.indexOf('__', 'mcp__'.length);
    const namespace = called.slice(0, end), name = called.slice(end + 2);
    write({ type: 'response.output_item.done', item: { type: 'function_call', call_id: `call_${id}`, id: `fc_${id}`, namespace, name, arguments: rest.slice(colon + 1) } });
  } else {
    write({ type: 'response.output_item.done', item: { type: 'message', role: 'assistant', id: `msg_${id}`, content: [{ type: 'output_text', text: move.replace(/^text:/, '') }] } });
  }

  write({ type: 'response.completed', response: { id: `resp_${id}`, usage: { input_tokens: 10, input_tokens_details: null, output_tokens: 5, output_tokens_details: null, total_tokens: 15 } } });
  res.end();
}

let turns = 0;

const stub = http.createServer((req, res) => {
  let body = '';
  req.on('data', (chunk) => { body += chunk; });
  req.on('end', async () => {
    const url = req.url.split('?')[0];

    if (!/\/v1\/messages|\/responses$/.test(url) || url.endsWith('/count_tokens')) {
      res.writeHead(200, { 'content-type': 'application/json' });
      res.end(url.endsWith('/count_tokens') ? '{"input_tokens":100}' : '{}');
      return;
    }

    const id = turns++;
    fs.appendFileSync(path.join(OUT, 'model.jsonl'), JSON.stringify({ at: new Date().toISOString(), turn: id, body: JSON.parse(body) }) + '\n');

    let move = moves.shift() || 'text:done';

    while (move.startsWith('wait:')) {
      await new Promise((resolve) => setTimeout(resolve, Number(move.slice(5))));
      move = moves.shift() || 'text:done';
    }

    log(`turn ${id}: ${move.slice(0, 120)}`);
    res.writeHead(200, { 'content-type': 'text/event-stream', 'cache-control': 'no-cache' });
    (url.endsWith('/responses') ? response : turn)(res, id, move);
  });
});

function start(args, cwd) {
  const child = spawn(run.exe, args, { cwd, stdio: ['pipe', 'pipe', 'pipe'], windowsHide: true, env: { ...environment, ...(run.env || {}) } });
  log(`started pid=${child.pid} ${path.basename(run.exe)}`);
  child.stderr.pipe(fs.createWriteStream(path.join(OUT, 'client.stderr.log')));
  const hang = setTimeout(() => {
    log('HANG: ending the client this run started');
    child.kill();
  }, run.bound || 120000);
  child.on('exit', (code, signal) => {
    clearTimeout(hang);
    log(`exited code=${code} signal=${signal}`);
    stub.close();
    stub.closeAllConnections();
  });
  return child;
}

function claude() {
  const mcp = path.join(OUT, 'mcp.json');
  fs.writeFileSync(mcp, JSON.stringify({ mcpServers: { [SERVER]: { type: 'stdio', command: run.server.command, args: run.server.args, env } } }));

  // The client's own recipe for a throwaway configuration, onboarded, with the servers a
  // project folder above this one might name refused.
  fs.writeFileSync(path.join(cfg, '.claude.json'), JSON.stringify({ hasCompletedOnboarding: true, autoUpdates: false, bypassPermissionsModeAccepted: false }));
  fs.writeFileSync(path.join(cfg, 'settings.json'), JSON.stringify({ enableAllProjectMcpServers: false, permissions: { allow: [`mcp__${SERVER}`] } }));

  Object.assign(environment, {
    ANTHROPIC_BASE_URL: `http://127.0.0.1:${stub.address().port}`,
    ANTHROPIC_API_KEY: 'stub-key-not-real',
    CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC: '1',
    DISABLE_AUTOUPDATER: '1',
  });

  const common = ['--output-format', 'stream-json', '--verbose', '--mcp-config', mcp, '--strict-mcp-config', '--tools', '', '--allowedTools', `mcp__${SERVER}`, '--permission-mode', 'acceptEdits', '--model', 'sonnet', '--debug-file', path.join(OUT, 'client.debug.log')];
  const child = start(run.client === 'claude' ? ['-p', ...common, 'Use the probe tools.'] : ['--input-format', 'stream-json', ...common], project);
  const output = fs.createWriteStream(path.join(OUT, 'client.stdout.log'));
  let pending = '';

  child.stdout.on('data', (chunk) => {
    output.write(chunk);
    pending += chunk.toString('utf8');

    let cut;

    while ((cut = pending.indexOf('\n')) >= 0) {
      if (run.client === 'stream' && /"type"\s*:\s*"result"/.test(pending.slice(0, cut))) {
        setTimeout(() => child.stdin.end(), run.hold || 0);
      }

      pending = pending.slice(cut + 1);
    }
  });

  if (run.client === 'claude') {
    child.stdin.end();
  } else {
    child.stdin.write(JSON.stringify({ type: 'user', session_id: '', message: { role: 'user', content: [{ type: 'text', text: 'Use the probe tools.' }] }, parent_tool_use_id: null }) + '\n');
  }
}

function codex() {
  const quote = (value) => JSON.stringify(value);
  fs.writeFileSync(path.join(codexHome, 'config.toml'), [
    'approval_policy = "never"',
    'sandbox_mode = "read-only"',
    'project_doc_max_bytes = 0',
    ...(run.client === 'exec' ? ['model = "stub-model"', 'model_provider = "stub"', '', '[model_providers.stub]', 'name = "stub"', `base_url = "http://127.0.0.1:${stub.address().port}"`, 'wire_api = "responses"', 'env_key = "STUB_KEY"'] : []),
    '',
    `[mcp_servers.${SERVER}]`,
    `command = ${quote(run.server.command)}`,
    `args = [${run.server.args.map(quote).join(', ')}]`,
    `env = { ${Object.entries(env).map(([name, value]) => `${name} = ${quote(value)}`).join(', ')} }`,
    'startup_timeout_sec = 60',
    'tool_timeout_sec = 120',
    'default_tools_approval_mode = "approve"',
    ...(run.codexServer || []),
    '',
  ].join('\n'));

  if (run.client === 'exec') {
    environment.STUB_KEY = 'stub-key-not-real';
    const turn = start(['exec', '--skip-git-repo-check', '--json', 'Use the probe tools.'], project);
    turn.stdout.pipe(fs.createWriteStream(path.join(OUT, 'client.stdout.log')));
    turn.stdin.end();
    return;
  }

  const child = start(['app-server', '--listen', 'stdio://'], project);
  const wire = path.join(OUT, 'codex.jsonl');
  const waiting = new Map();
  let next = 1;
  let pending = '';

  child.stdout.on('data', (chunk) => {
    pending += chunk.toString('utf8');

    let cut;

    while ((cut = pending.indexOf('\n')) >= 0) {
      const line = pending.slice(0, cut).trim();
      pending = pending.slice(cut + 1);

      if (!line) {
        continue;
      }

      fs.appendFileSync(wire, line + '\n');
      const frame = JSON.parse(line);

      if (frame.method && frame.id !== undefined) {
        child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: frame.id, result: {} }) + '\n');
      } else if (frame.id !== undefined && waiting.has(frame.id)) {
        waiting.get(frame.id)(frame);
        waiting.delete(frame.id);
      }
    }
  });

  const ask = (method, params) => new Promise((resolve) => {
    const id = next++;
    waiting.set(id, resolve);
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
  });

  (async () => {
    await ask('initialize', { clientInfo: { name: 'browserai-probe', title: 'probe', version: '1' } });
    const thread = await ask('thread/start', {});
    const threadId = thread.result && (thread.result.threadId || (thread.result.thread && thread.result.thread.id));

    for (const step of run.steps || []) {
      if (step.sleep) {
        await new Promise((resolve) => setTimeout(resolve, step.sleep));
        continue;
      }

      const status = step.status ? await ask('mcpServerStatus/list', {}) : step.reload ? await ask('config/mcpServer/reload', {}) : await ask('mcpServer/tool/call', { threadId, server: SERVER, tool: step.tool, arguments: step.args || {} });
      log(`${step.status ? 'status' : step.reload ? 'reload' : step.tool}: ${JSON.stringify(status.result || status.error).slice(0, 600)}`);
    }

    child.stdin.end();
  })();
}

stub.listen(0, '127.0.0.1', () => (run.client === 'codex' || run.client === 'exec' ? codex() : claude()));
