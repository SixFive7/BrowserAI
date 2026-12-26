// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// What Chromium does with the minidump a crash leaves in a session's profile. The arms:
//
//   product       a hidden Chromium session through the published BrowserAI: the crash settings are
//                 read first and the run stops there when they allow an upload; then the browser
//                 process is crashed over CDP, the session is resumed, and a page is crashed
//   product-window
//                 the same session with a window, which run.py keeps on the desktop nobody sees
//   url           the payload's own child with the configuration BrowserAI wrote and an upload
//                 address of this rig's own in CHROME_CRASHPAD_SERVER_URL, consent as Chromium set it
//   url-consent   the same with the consent bit written into the database while the browser runs: the
//                 positive control, whose dump has to arrive at this rig's own address
//   named         the same child with no address and with Chromium's own net log on, crashed and started
//                 again in the same profile: every address the browser itself asked for, by name
//
// run.py starts this inside a job on a hidden desktop, with a trace of every process's network
// events around it, and reads the trace by the pids of the job afterwards. Every page is local and
// blank; nothing personal is typed, opened or signed in to. An arm after product needs the configuration
// product kept: in the same run, or named with --config.

import { spawn } from 'node:child_process';
import { createHash, randomBytes } from 'node:crypto';
import { createSocket } from 'node:dgram';
import { createWriteStream } from 'node:fs';
import { copyFile, mkdir, open, readdir, readFile, rm, stat, writeFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { connect } from 'node:net';
import { dirname, join } from 'node:path';
import { EventLog, McpClient, askBackgroundToStop, delay, iso, parseArgs, required } from '../2026-10-13-restore-stall/lib.mjs';

const args = required(parseArgs(process.argv.slice(2)), 'exe', 'data-root', 'scratch', 'out', 'census', 'arms');
const log = new EventLog(join(args.out, 'events.jsonl'));
const payload = join(dirname(args.exe), 'payload');
const sessions = join(args.scratch, 'crash-sessions');
await mkdir(sessions, { recursive: true });

const requests = [];
const server = createServer((request, response) => {
  let bytes = 0;
  let head = Buffer.alloc(0);
  request.on('data', (chunk) => { bytes += chunk.length; if (head.length < 4096) head = Buffer.concat([head, chunk]).subarray(0, 4096); });
  request.on('end', () => {
    const entry = { t: iso(), method: request.method, url: request.url, bytes, type: request.headers['content-type'] ?? null, encoding: request.headers['content-encoding'] ?? null, agent: request.headers['user-agent'] ?? null };
    requests.push(entry);
    log.write('request', entry);
    if (request.url.startsWith('/cr')) { response.writeHead(200, { 'content-type': 'text/plain' }); response.end('0123456789abcdef'); return; }
    response.writeHead(200, { 'content-type': 'text/html; charset=utf-8', 'cache-control': 'no-store' });
    response.end('<!doctype html><title>blank</title>');
  });
});
await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
const origin = `http://127.0.0.1:${server.address().port}`;

// The trace's own controls, made by this process: a connection that is answered, one that is
// refused, and one datagram, each to loopback.
async function traceControls() {
  await fetch(`${origin}/control`).then((answer) => answer.text());
  await new Promise((resolve) => { const socket = connect({ host: '127.0.0.1', port: 9 }); socket.once('error', resolve); socket.once('connect', () => { socket.destroy(); resolve(); }); });
  await new Promise((resolve) => { const socket = createSocket('udp4'); socket.send(Buffer.from('parity'), 9, '127.0.0.1', () => { socket.close(); resolve(); }); });
  log.write('trace-controls', { pid: process.pid, port: server.address().port });
}

// Crashpad's settings.dat, read the way client/settings.cc lays it out at 160.0.8195.19: magic,
// version, options (bit 0 is uploads enabled), padding, the last upload attempt, the client id.
async function readSettings(database) {
  try {
    const data = await readFile(join(database, 'settings.dat'));
    return { bytes: data.length, magic: data.subarray(0, 4).toString('latin1'), version: data.readUInt32LE(4), options: data.readUInt32LE(8), uploadsEnabled: (data.readUInt32LE(8) & 1) !== 0, lastUploadAttempt: Number(data.readBigInt64LE(16)) };
  } catch (error) { return { error: error.code ?? String(error) }; }
}

// The metadata file: a 16-byte header, then one 56-byte record per report (client/crash_report_database_win.cc).
const STATES = ['pending', 'uploading', 'completed'];
async function readMetadata(database) {
  try {
    const data = await readFile(join(database, 'metadata'));
    if (data.length < 16) return { bytes: data.length, records: [] };
    const count = data.readUInt32LE(8);
    const records = [];
    for (let index = 0; index < count; index++) {
      const at = 16 + (index * 56);
      const attributes = data.readUInt8(at + 48);
      records.push({ created: Number(data.readBigInt64LE(at + 24)), lastUploadAttempt: Number(data.readBigInt64LE(at + 32)), uploadAttempts: data.readInt32LE(at + 40), state: STATES[data.readInt32LE(at + 44)] ?? data.readInt32LE(at + 44), uploaded: (attributes & 1) !== 0, uploadRequested: (attributes & 2) !== 0 });
    }
    return { bytes: data.length, magic: data.subarray(0, 4).toString('latin1'), records };
  } catch (error) { return { error: error.code ?? String(error) }; }
}

async function readReports(database) {
  const files = [];
  for (const name of await readdir(join(database, 'reports')).catch(() => [])) {
    const path = join(database, 'reports', name);
    try { files.push({ name, bytes: (await stat(path)).size, sha256: createHash('sha256').update(await readFile(path)).digest('hex') }); } catch (error) { files.push({ name, error: error.code }); }
  }
  return files;
}

// Every process the census has seen so far, and of those the crash handlers of one profile.
async function census() {
  const text = await readFile(args.census, 'utf8').catch(() => '');
  return text.split('\n').filter(Boolean).map((line) => { try { return JSON.parse(line); } catch { return null; } }).filter(Boolean);
}
// Gone is what the census says of this process, because Windows gives a pid out again.
const alive = (entry, all) => !all.some((line) => line.gone === entry.pid && line.t >= entry.created);
async function handlersOf(profile) {
  const lower = profile.toLowerCase();
  const all = await census();
  return all.filter((entry) => /--type=crashpad-handler/.test(entry.cmd ?? '') && entry.cmd.toLowerCase().includes(lower))
    .map((entry) => ({ pid: entry.pid, ppid: entry.ppid, created: entry.created, alive: alive(entry, all), url: /--url=(\S+)/.exec(entry.cmd)?.[1] ?? null, cmd: entry.cmd }));
}
async function browserOf(profile) {
  const lower = profile.toLowerCase();
  const all = await census();
  return all.filter((entry) => /chrome\.exe$/i.test(entry.exe ?? '') && !/--type=/.test(entry.cmd ?? '') && (entry.cmd ?? '').toLowerCase().replaceAll('/', '\\').includes(lower))
    .map((entry) => ({ pid: entry.pid, created: entry.created, alive: alive(entry, all), cmd: entry.cmd }));
}

async function state(profile, label) {
  const database = join(profile, 'Crashpad');
  const reading = { label, t: iso(), settings: await readSettings(database), metadata: await readMetadata(database), reports: await readReports(database), handlers: await handlersOf(profile), browsers: await browserOf(profile) };
  log.write('state', { label, settings: reading.settings, records: reading.metadata.records ?? reading.metadata, reports: reading.reports, handlers: reading.handlers.map(({ pid, alive: up, url }) => ({ pid, up, url })) });
  await writeFile(join(args.out, `state-${label}.json`), JSON.stringify(reading, null, 2));
  return reading;
}

// Reads the database once a second and keeps every change, for as long as asked.
async function watch(profile, label, seconds) {
  const database = join(profile, 'Crashpad');
  const changes = [];
  let last = '';
  for (let second = 0; second < seconds; second++) {
    const now = { metadata: await readMetadata(database), reports: (await readdir(join(database, 'reports')).catch(() => [])).length, handlers: (await handlersOf(profile)).filter((handler) => handler.alive).length, browsers: (await browserOf(profile)).filter((browser) => browser.alive).length };
    const text = JSON.stringify(now);
    if (text !== last) { last = text; changes.push({ second, t: iso(), ...now }); }
    await delay(1000);
  }
  await writeFile(join(args.out, `watch-${label}.json`), JSON.stringify(changes, null, 2));
  return changes;
}

const environment = { ...process.env, PWTEST_SERVER_REGISTRY: join(args.scratch, 'pw-registry'), CLAUDE_CONFIG_DIR: join(args.scratch, 'client', 'claude'), CODEX_HOME: join(args.scratch, 'client', 'codex') };
await mkdir(environment.CLAUDE_CONFIG_DIR, { recursive: true });
await mkdir(environment.CODEX_HOME, { recursive: true });

const crashBrowser = "async (page) => { const s = await page.context().newCDPSession(page); await s.send('Browser.crash'); }";
// A page that crashed never answers its Page.crash, so the call is not waited for.
const crashPage = "async (page) => { const s = await page.context().newCDPSession(page); s.send('Page.crash').catch(() => {}); await new Promise((resolve) => setTimeout(resolve, 3000)); return 'asked'; }";
const outcome = { stopped: null };

async function product(name = 'product', headed = false) {
  const pipe = `\\\\.\\pipe\\BrowserAI-Background-crash-dump-${process.pid}-${randomBytes(6).toString('hex')}`;
  const errors = createWriteStream(join(args.out, 'background.stderr.txt'));
  const background = spawn(args.exe, ['--background', '--pipe', pipe, '--data-root', args['data-root']], { cwd: args['data-root'], env: environment, stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true });
  background.stderr.pipe(errors);
  const ended = new Promise((resolve) => background.once('close', (code) => resolve(code)));
  const relay = new McpClient(args.exe, ['--mcp', '--pipe', pipe, '--data-root', args['data-root']], { cwd: sessions, env: environment, stderrPath: join(args.out, 'relay.stderr.txt'), log, label: 'relay' });
  const opened = await relay.handshake('2025-11-25', 'crash-dump-rig');
  log.write('relay', { pid: relay.pid, background: background.pid, server: opened.server });
  const directory = join(sessions, `${name}-${Date.now()}`);
  const profile = join(directory, 'profile');
  const call = (tool, input) => relay.call(tool, input, 240000);
  const settings = { headed, transcript: false, captureNetwork: false, idleMinutes: 10, debug: true };
  try {
    for (let attempt = 0; attempt < 12; attempt++) { if (!(await call('browserai_list', { directory: sessions })).isError) break; await delay(2000); }
    const made = await call('browserai_init', { directory, purpose: 'crash dump rig, a browser that is crashed on purpose', browser: 'chromium', ...settings });
    if (made.isError) throw new Error(made.text);
    await call('browser_navigate', { session: directory, url: `${origin}/blank`, why: 'a blank local page before the crash' });
    await delay(5000);
    const instances = join(args['data-root'], 'instances');
    for (const folder of await readdir(instances).catch(() => [])) for (const file of await readdir(join(instances, folder)).catch(() => [])) if (/^playwright-mcp-.*\.json$/.test(file)) await copyFile(join(instances, folder, file), join(args.out, 'config.json'));
    const before = await state(profile, `${name}-1-before`);

    // The gate. A dump holds memory of the browser, so nothing is crashed while anything here
    // names an address or the database allows an upload, or while no handler was found to read.
    if (before.handlers.length === 0 || before.handlers.some((handler) => handler.url) || before.settings.uploadsEnabled !== false) {
      outcome.stopped = 'the configuration allows an upload, or could not be read; nothing was crashed';
      return;
    }

    outcome.crash = await call('browser_run_code_unsafe', { session: directory, code: crashBrowser, why: 'crashing this scratch browser on purpose' });
    await watch(profile, `${name}-2-after-crash`, 25);
    await state(profile, `${name}-2-after-crash`);
    outcome.resume = await call('browserai_resume', { directory, why: 'the next start in the same profile', ...settings });
    outcome.next = await call('browser_navigate', { session: directory, url: `${origin}/blank`, why: 'a blank local page after the crash' });
    await watch(profile, `${name}-3-next-start`, 60);
    await state(profile, `${name}-3-next-start`);
    outcome.pageCrash = await call('browser_run_code_unsafe', { session: directory, code: crashPage, why: 'crashing this scratch page on purpose' });
    await watch(profile, `${name}-4-page-crash`, 25);
    const last = await state(profile, `${name}-4-page-crash`);
    await mkdir(join(args.out, 'dumps'), { recursive: true });
    for (const report of last.reports) await copyFile(join(profile, 'Crashpad', 'reports', report.name), join(args.out, 'dumps', report.name));
    await call('browserai_close', { session: directory, why: 'the readings are taken' });
    await state(profile, `${name}-5-after-close`);
    outcome.destroy = await call('browserai_destroy', { directory, why: 'the readings are taken' });
    outcome.profileLeft = await stat(profile).then(() => true, () => false);
  } finally {
    await relay.end(20000);
    outcome.backgroundStop = await askBackgroundToStop(pipe);
    outcome.backgroundExit = await Promise.race([ended, delay(60000).then(() => 'still running')]);
  }
}

// The payload's own child, with the configuration BrowserAI wrote for the session above.
async function payloadChild(name, root, { variables = {}, more = [] } = {}) {
  const profile = join(root, 'profile');
  await mkdir(join(root, 'output'), { recursive: true });
  const config = JSON.parse(await readFile(args.config ?? join(args.out, 'config.json'), 'utf8'));
  config.browser.userDataDir = profile;
  config.browser.launchOptions.downloadsPath = join(root, 'output');
  config.outputDir = join(root, 'output');
  config.browser.launchOptions.args.push(...more);
  await writeFile(join(root, 'config.json'), JSON.stringify(config));
  const child = new McpClient(join(payload, 'node', 'node.exe'), [join(payload, 'mcp', 'node_modules', '@playwright', 'mcp', 'cli.js'), '--config', join(root, 'config.json'), '--sandbox'], {
    cwd: root, stderrPath: join(args.out, `${name}.stderr.txt`), log, label: name,
    env: { ...environment, PLAYWRIGHT_BROWSERS_PATH: join(args['data-root'], 'browsers'), PLAYWRIGHT_SKIP_BROWSER_GC: '1', PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD: '1', ...variables },
  });
  await child.handshake('2025-11-25', 'crash-dump-rig');
  return child;
}

async function control(name, consent) {
  const root = join(sessions, `${name}-${Date.now()}`);
  const profile = join(root, 'profile');
  const child = await payloadChild(name, root, { variables: { CHROME_CRASHPAD_SERVER_URL: `${origin}/cr/${name}` } });
  await child.call('browser_navigate', { url: `${origin}/blank` }, 120000);
  await delay(3000);
  if (consent) {
    const file = await open(join(profile, 'Crashpad', 'settings.dat'), 'r+');
    const options = Buffer.alloc(4);
    options.writeUInt32LE(1);
    await file.write(options, 0, 4, 8);
    await file.close();
  }
  await state(profile, `${name}-1-before`);
  await child.call('browser_run_code_unsafe', { code: crashBrowser }, 60000);
  await watch(profile, `${name}-2-after-crash`, 20);
  await state(profile, `${name}-2-after-crash`);
  await child.end(15000);
  await rm(root, { recursive: true, force: true, maxRetries: 20, retryDelay: 250 });
}

// What Chromium's net log says the browser asked for: every request's address, and every name looked up.
async function readNetLog(path) {
  const text = await readFile(path, 'utf8');
  let log;
  try { log = JSON.parse(text); } catch { log = JSON.parse(`${text.slice(0, text.lastIndexOf('},') + 1)}]}`); }
  const kinds = Object.fromEntries(Object.entries(log.constants.logEventTypes).map(([name, id]) => [id, name]));
  const asked = new Map();
  let sent = 0;
  for (const event of log.events) {
    if (kinds[event.type] === 'URL_REQUEST_START_JOB' && event.params?.url) { const key = `${event.params.method} ${event.params.url.split('?')[0]}`; asked.set(key, (asked.get(key) ?? 0) + 1); }
    if (/^(SOCKET_BYTES_SENT|UDP_BYTES_SENT)$/.test(kinds[event.type]) && event.params?.byte_count) sent += event.params.byte_count;
  }
  return { asked: Object.fromEntries(asked), bytesSentOnAllSockets: sent, events: log.events.length };
}

async function named() {
  const root = join(sessions, `named-${Date.now()}`);
  const reading = {};
  for (const start of ['first', 'next']) {
    const child = await payloadChild('named', root, { more: [`--log-net-log=${join(args.out, `netlog-${start}.json`)}`] });
    await child.call('browser_navigate', { url: `${origin}/blank` }, 120000);
    await delay(start === 'first' ? 15000 : 60000);
    if (start === 'first') { await child.call('browser_run_code_unsafe', { code: crashBrowser }, 60000); await delay(5000); } else await child.call('browser_close', {}, 60000);
    await state(join(root, 'profile'), `named-${start}`);
    await child.end(15000);
    reading[start] = await readNetLog(join(args.out, `netlog-${start}.json`));
  }
  await rm(root, { recursive: true, force: true, maxRetries: 20, retryDelay: 250 });
  outcome.named = reading;
}

let failed = null;
try {
  await traceControls();
  const arms = { product: () => product(), url: () => control('url', false), 'url-consent': () => control('url-consent', true), named, 'product-window': () => product('product-window', true) };
  for (const name of args.arms.split(',')) { if (outcome.stopped) break; await arms[name](); }
} catch (error) { failed = String(error?.stack ?? error); log.write('failed', { failed }); }
await writeFile(join(args.out, 'outcome.json'), JSON.stringify({ ...outcome, failed, requests }, null, 2));
server.closeAllConnections();
server.close();
await log.close();
process.exit(failed ? 1 : outcome.stopped ? 4 : 0);
