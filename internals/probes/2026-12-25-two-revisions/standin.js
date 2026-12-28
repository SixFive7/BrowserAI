// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// A stand-in stdio MCP server that can answer at both protocol revisions, and writes every
// frame it reads and sends, whole, to a JSON-lines file. It says what a real client opens
// with, what it asks for after that, and what it does with an answer at 2026-07-28, without
// a BrowserAI in the picture.
//
// Environment:
//   STANDIN_LOG       the JSON-lines file, appended to by every start.
//   STANDIN_MODE      "legacy": server/discover is answered -32601, as a server that never
//                     heard of it. "pinned": -32022 naming 2025-11-25, as BrowserAI answered
//                     from 2026-10-08. "both": served at whichever revision a request names.
//   STANDIN_CHANGED   "1": tools.listChanged is advertised at 2026-07-28.
//   STANDIN_TTL       ttlMs of the tool list at 2026-07-28, 0 when unset.
//   STANDIN_SCOPE     cacheScope of the tool list at 2026-07-28, "private" when unset.
//   STANDIN_DIE       end this server after this many tools/call answers, once per marker.
//   STANDIN_DIED      the marker file that makes it once.
//   STANDIN_CLOSE     what every open subscriptions/listen gets before that end: "result" (or
//                     "1"), its closing result; "cancelled", a notifications/cancelled that
//                     names it; "result+cancelled" or "cancelled+result", both in that order.
//   STANDIN_REFUSE    "1": the first tools/call of a server that was asked for no list is
//                     refused with an isError sentence, with a list-changed notification
//                     first where the revision allows one.
//   STANDIN_BARE      "1": tools/call answers at 2026-07-28 carry no resultType.
//   STANDIN_SLOW      ms after its start before it answers anything, as a server that is slow
//                     to come up: what arrives earlier is logged as it arrives and handled
//                     in order at that moment.

const fs = require('fs');

const LOG = process.env.STANDIN_LOG;
const MODE = process.env.STANDIN_MODE || 'both';
const CHANGED = process.env.STANDIN_CHANGED === '1';
const TTL = Number(process.env.STANDIN_TTL || 0);
const SCOPE = process.env.STANDIN_SCOPE || 'private';
const DIE = Number(process.env.STANDIN_DIE || 0);
const DIED = process.env.STANDIN_DIED || '';
const CLOSE = (process.env.STANDIN_CLOSE || '').replace(/^1$/, 'result').split('+').filter(Boolean);
const REFUSE = process.env.STANDIN_REFUSE === '1';
const BARE = process.env.STANDIN_BARE === '1';
const SLOW = Number(process.env.STANDIN_SLOW || 0);

const MODERN = '2026-07-28';
const LEGACY = '2025-11-25';
const META = 'io.modelcontextprotocol/';

const log = (entry) => fs.appendFileSync(LOG, JSON.stringify({ at: new Date().toISOString(), pid: process.pid, ...entry }) + '\n');

log({ event: 'start', mode: MODE, negotiation: process.env.MCP_PROTOCOL_NEGOTIATION, codex: process.env.CODEX_MCP_PROTOCOL_VERSION });

const info = { name: 'stand-in', version: '1.0.0' };
const tools = [{ name: 'probe', description: 'Answers with a count.', inputSchema: { type: 'object', properties: { word: { type: 'string' } } } }];
const listens = new Map();
let listed = false;
let refused = false;
let calls = 0;

function send(frame) {
  log({ event: 'sent', frame });
  process.stdout.write(JSON.stringify(frame) + '\n');
}

const modernOf = (frame) => {
  const meta = frame.params && frame.params._meta;
  return meta && meta[META + 'protocolVersion'];
};

function answer(frame, result, modern) {
  send({ jsonrpc: '2.0', id: frame.id, result: modern ? { ...result, resultType: 'complete', _meta: { [META + 'serverInfo']: info } } : result });
}

const error = (frame, code, message, data) => send({ jsonrpc: '2.0', id: frame.id, error: { code, message, ...(data ? { data } : {}) } });

function changed() {
  for (const [id, filter] of listens) {
    if (filter.toolsListChanged) {
      send({ jsonrpc: '2.0', method: 'notifications/tools/list_changed', params: { _meta: { [META + 'subscriptionId']: id } } });
    }
  }
}

function onRequest(frame) {
  const version = modernOf(frame);

  if (frame.method === 'server/discover' && MODE === 'legacy') {
    return error(frame, -32601, "Method 'server/discover' is not available.");
  }

  if (version !== undefined && (MODE !== 'both' || version !== MODERN)) {
    return error(frame, -32022, `Unsupported protocol version '${version}'.`, { supported: [MODE === 'both' ? MODERN : LEGACY], requested: version });
  }

  const modern = version !== undefined;

  switch (frame.method) {
    case 'initialize':
      return answer(frame, { protocolVersion: LEGACY, capabilities: { tools: {} }, serverInfo: info, instructions: 'Stand-in.' }, false);

    case 'server/discover':
      return answer(frame, {
        supportedVersions: [MODERN],
        capabilities: { tools: CHANGED ? { listChanged: true } : {} },
        instructions: 'Stand-in.',
        ttlMs: 0,
        cacheScope: 'private',
      }, true);

    case 'tools/list':
      listed = true;
      return answer(frame, modern ? { tools, ttlMs: TTL, cacheScope: SCOPE } : { tools }, modern);

    case 'tools/call': {
      if (REFUSE && !listed && !refused) {
        refused = true;

        if (modern) {
          changed();
        } else {
          send({ jsonrpc: '2.0', method: 'notifications/tools/list_changed' });
        }

        return answer(frame, { content: [{ type: 'text', text: 'Stand-in refused: this connection asked for no tool list. Call again.' }], isError: true }, modern);
      }

      calls += 1;
      const result = { content: [{ type: 'text', text: `stand-in ${process.pid} answered call ${calls}` }] };

      if (modern && BARE) {
        send({ jsonrpc: '2.0', id: frame.id, result });
      } else {
        answer(frame, result, modern);
      }

      if (DIE > 0 && calls >= DIE && !fs.existsSync(DIED)) {
        fs.writeFileSync(DIED, String(process.pid));
        log({ event: 'ending', after: calls });

        for (const id of listens.keys()) {
          for (const end of CLOSE) {
            send(end === 'result'
              ? { jsonrpc: '2.0', id, result: { resultType: 'complete', _meta: { [META + 'subscriptionId']: id, [META + 'serverInfo']: info } } }
              : { jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: id, reason: 'The server is ending.' } });
          }
        }

        setTimeout(() => process.exit(0), 250);
      }

      return undefined;
    }

    case 'subscriptions/listen': {
      const filter = {};

      if (CHANGED && frame.params.notifications && frame.params.notifications.toolsListChanged) {
        filter.toolsListChanged = true;
      }

      listens.set(frame.id, filter);
      return send({ jsonrpc: '2.0', method: 'notifications/subscriptions/acknowledged', params: { _meta: { [META + 'subscriptionId']: frame.id }, notifications: filter } });
    }

    case 'ping':
      return modern ? error(frame, -32601, "Method 'ping' is not available.") : answer(frame, {}, false);

    default:
      return error(frame, -32601, `Method '${frame.method}' is not available.`);
  }
}

let waiting = SLOW > 0 ? [] : null;

if (waiting) {
  setTimeout(() => {
    const held = waiting;
    waiting = null;
    log({ event: 'up', held: held.length });
    held.forEach(onFrame);
  }, SLOW);
}

function onFrame(frame) {
  if (frame.method && frame.id !== undefined) {
    onRequest(frame);
  } else if (frame.method === 'notifications/cancelled') {
    listens.delete(frame.params && frame.params.requestId);
  }
}

let buffered = '';

process.stdin.on('data', (chunk) => {
  buffered += chunk.toString('utf8');

  let cut;

  while ((cut = buffered.indexOf('\n')) >= 0) {
    const line = buffered.slice(0, cut).trim();
    buffered = buffered.slice(cut + 1);

    if (!line) {
      continue;
    }

    const frame = JSON.parse(line);

    log({ event: 'read', frame });

    if (waiting) {
      waiting.push(frame);
    } else {
      onFrame(frame);
    }
  }
});

process.stdin.on('end', () => {
  log({ event: 'input-ended' });
  process.exit(0);
});
