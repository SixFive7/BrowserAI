// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// Answers a real Claude Code in place of the Anthropic Messages API, so that a test needs no login and
// every turn is known: it asks for a fixed row of tool calls.
const http = require('http');
const fs = require('fs');
const path = require('path');

const LOGDIR = process.env.STUB_LOGDIR || '.';
const TAG = process.env.STUB_TAG || 'stub';
// The steps, with || between them: "tool:<name>:<arguments as JSON>" or "text:<message>".
const SCRIPT = (process.env.STUB_SCRIPT || '').split('||').filter(Boolean);

fs.mkdirSync(LOGDIR, { recursive: true });
const REQLOG = path.join(LOGDIR, `${TAG}.requests.jsonl`);
const EVLOG = path.join(LOGDIR, `${TAG}.events.log`);
function ev(s) { fs.appendFileSync(EVLOG, `${new Date().toISOString()} ${s}\n`); }

let turn = 0;

function sse(res, event, data) {
  res.write(`event: ${event}\ndata: ${JSON.stringify(data)}\n\n`);
}

function emitToolUse(res, id, name, args) {
  sse(res, 'message_start', { type: 'message_start', message: { id: `msg_${id}`, type: 'message', role: 'assistant', model: 'claude-sonnet-5', content: [], stop_reason: null, stop_sequence: null, usage: { input_tokens: 10, output_tokens: 1 } } });
  sse(res, 'content_block_start', { type: 'content_block_start', index: 0, content_block: { type: 'tool_use', id: `toolu_${id}`, name, input: {} } });
  sse(res, 'content_block_delta', { type: 'content_block_delta', index: 0, delta: { type: 'input_json_delta', partial_json: JSON.stringify(args) } });
  sse(res, 'content_block_stop', { type: 'content_block_stop', index: 0 });
  sse(res, 'message_delta', { type: 'message_delta', delta: { stop_reason: 'tool_use', stop_sequence: null }, usage: { output_tokens: 20 } });
  sse(res, 'message_stop', { type: 'message_stop' });
}

function emitText(res, id, text) {
  sse(res, 'message_start', { type: 'message_start', message: { id: `msg_${id}`, type: 'message', role: 'assistant', model: 'claude-sonnet-5', content: [], stop_reason: null, stop_sequence: null, usage: { input_tokens: 10, output_tokens: 1 } } });
  sse(res, 'content_block_start', { type: 'content_block_start', index: 0, content_block: { type: 'text', text: '' } });
  sse(res, 'content_block_delta', { type: 'content_block_delta', index: 0, delta: { type: 'text_delta', text } });
  sse(res, 'content_block_stop', { type: 'content_block_stop', index: 0 });
  sse(res, 'message_delta', { type: 'message_delta', delta: { stop_reason: 'end_turn', stop_sequence: null }, usage: { output_tokens: 20 } });
  sse(res, 'message_stop', { type: 'message_stop' });
}

const server = http.createServer((req, res) => {
  let body = '';
  req.on('data', (c) => { body += c; });
  req.on('end', () => {
    const url = req.url.split('?')[0];
    ev(`REQ ${req.method} ${req.url} bytes=${body.length}`);
    if (url.endsWith('/count_tokens')) {
      res.writeHead(200, { 'content-type': 'application/json' });
      res.end(JSON.stringify({ input_tokens: 100 }));
      return;
    }
    if (!url.includes('/v1/messages')) {
      if (req.method === 'HEAD' || url === '/api/hello') { res.writeHead(200, { 'content-type': 'application/json' }); res.end('{}'); return; }
      res.writeHead(404, { 'content-type': 'application/json' });
      res.end(JSON.stringify({ type: 'error', error: { type: 'not_found_error', message: `stub has no ${url}` } }));
      return;
    }
    const idx = turn++;
    fs.appendFileSync(REQLOG, JSON.stringify({ turn: idx, at: new Date().toISOString(), url: req.url, body: (() => { try { return JSON.parse(body); } catch (e) { return body; } })() }) + '\n');
    const step = SCRIPT[idx];
    res.writeHead(200, { 'content-type': 'text/event-stream', 'cache-control': 'no-cache', connection: 'keep-alive' });
    if (!step) { ev(`turn ${idx}: no script step, ending turn`); emitText(res, idx, `stub: no script step for turn ${idx}`); res.end(); return; }
    if (step.startsWith('tool:')) {
      const rest = step.slice(5);
      const c = rest.indexOf(':');
      const name = rest.slice(0, c);
      const args = JSON.parse(rest.slice(c + 1));
      ev(`turn ${idx}: emitting tool_use ${name} ${JSON.stringify(args)}`);
      emitToolUse(res, idx, name, args);
    } else {
      ev(`turn ${idx}: emitting text`);
      emitText(res, idx, step.slice(5));
    }
    res.end();
  });
});
// On a port that Windows picks, so that nothing else can have it. The test reads the port from this line, and starts the
// app only then.
server.listen(0, '127.0.0.1', () => ev(`LISTENING on 127.0.0.1:${server.address().port} script=${JSON.stringify(SCRIPT)}`));
