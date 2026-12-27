// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// The three listeners every arm is read by, all on loopback:
//
//   http   the page (collect.js), the headers each request carried and in which order, and the reports
//   hello  reads one TLS ClientHello off the raw socket and answers it with an alert, so no
//          certificate is ever offered and any browser gives its hello
//   h2     a real TLS server with a certificate of its own making, for the opening frames of HTTP/2;
//          only a browser told to accept that certificate gets here
//
// 'localhost' and '127.0.0.1' are two sites to a browser, which is what the third-party readings use.

import { createHash, generateKeyPairSync, randomBytes, sign } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { createServer as createHttp } from 'node:http';
import { performServerHandshake } from 'node:http2';
import { createServer as createTcp } from 'node:net';
import { Duplex } from 'node:stream';
import { createServer as createTls } from 'node:tls';

const HERE = new URL('.', import.meta.url);

// --- a certificate for localhost, signed by itself, made anew for every run and kept in memory -------
const der = (tag, ...parts) => {
  const body = Buffer.concat(parts);
  const size = body.length < 128 ? Buffer.from([body.length]) : body.length < 256 ? Buffer.from([0x81, body.length]) : Buffer.from([0x82, body.length >> 8, body.length & 255]);
  return Buffer.concat([Buffer.from([tag]), size, body]);
};
const oid = (...bytes) => der(0x06, Buffer.from(bytes));
const utcTime = (date) => der(0x17, Buffer.from(`${date.toISOString().replace(/[-:T]/g, '').slice(2, 14)}Z`));
export function makeCertificate() {
  const { privateKey, publicKey } = generateKeyPairSync('ec', { namedCurve: 'prime256v1' });
  const spki = publicKey.export({ type: 'spki', format: 'der' });
  const algorithm = der(0x30, oid(0x2a, 0x86, 0x48, 0xce, 0x3d, 0x04, 0x03, 0x02));
  const name = der(0x30, der(0x31, der(0x30, oid(0x55, 0x04, 0x03), der(0x0c, Buffer.from('localhost')))));
  const names = der(0x30, der(0x82, Buffer.from('localhost')), der(0x87, Buffer.from([127, 0, 0, 1])));
  const extensions = der(0xa3, der(0x30, der(0x30, oid(0x55, 0x1d, 0x11), der(0x04, names))));
  const now = Date.now();
  const tbs = der(0x30, der(0xa0, der(0x02, Buffer.from([2]))), der(0x02, Buffer.concat([Buffer.from([0x41]), randomBytes(8)])), algorithm, name, der(0x30, utcTime(new Date(now - 86400000)), utcTime(new Date(now + 86400000 * 30))), name, spki, extensions);
  const certificate = der(0x30, tbs, algorithm, der(0x03, Buffer.concat([Buffer.from([0]), sign('sha256', tbs, privateKey)])));
  const pem = `-----BEGIN CERTIFICATE-----\n${certificate.toString('base64').match(/.{1,64}/g).join('\n')}\n-----END CERTIFICATE-----\n`;
  return { key: privateKey.export({ type: 'pkcs8', format: 'pem' }), cert: pem, spkiHash: createHash('sha256').update(spki).digest('base64'), fingerprint: createHash('sha256').update(certificate).digest('hex').toUpperCase().match(/../g).join(':') };
}

// --- the ClientHello ----------------------------------------------------------------------------------
const isGrease = (value) => (value & 0x0f0f) === 0x0a0a && (value >> 8) === (value & 255);
const hash12 = (text) => createHash('sha256').update(text).digest('hex').slice(0, 12);
const hex4 = (value) => value.toString(16).padStart(4, '0');

// The handshake message out of the records that carry it, or null while it is not all there.
function helloFrom(data) {
  let at = 0;
  const parts = [];
  while (at + 5 <= data.length && data[at] === 0x16) {
    const size = data.readUInt16BE(at + 3);
    if (at + 5 + size > data.length) return null;
    parts.push(data.subarray(at + 5, at + 5 + size));
    at += 5 + size;
    const message = Buffer.concat(parts);
    if (message.length >= 4 && message.length >= 4 + message.readUIntBE(1, 3)) return { message, records: parts.length };
  }
  return null;
}

export function readHello(data) {
  const found = helloFrom(data);
  if (!found || found.message[0] !== 1) return null;
  const message = found.message;
  let at = 4;
  const legacyVersion = message.readUInt16BE(at); at += 34;
  const session = message[at]; at += 1 + session;
  const ciphers = [];
  const cipherBytes = message.readUInt16BE(at); at += 2;
  for (let index = 0; index < cipherBytes; index += 2) ciphers.push(message.readUInt16BE(at + index));
  at += cipherBytes;
  const compressions = [...message.subarray(at + 1, at + 1 + message[at])]; at += 1 + message[at];
  const end = at + 2 + message.readUInt16BE(at); at += 2;
  const extensions = [];
  while (at < end) { const type = message.readUInt16BE(at); const size = message.readUInt16BE(at + 2); extensions.push({ type, data: message.subarray(at + 4, at + 4 + size) }); at += 4 + size; }
  const of = (type) => extensions.find((extension) => extension.type === type)?.data;
  const list16 = (bytes, from) => { const values = []; if (bytes) for (let index = from; index + 1 < bytes.length; index += 2) values.push(bytes.readUInt16BE(index)); return values; };
  const strings = (bytes) => { const values = []; if (bytes) for (let index = 2; index < bytes.length; index += 1 + bytes[index]) values.push(bytes.subarray(index + 1, index + 1 + bytes[index]).toString('latin1')); return values; };
  const groups = list16(of(10), 2), algorithms = list16(of(13), 2), versions = list16(of(43), 1), alpn = strings(of(16));
  const shares = []; const share = of(51); if (share) for (let index = 2; index < share.length;) { const size = share.readUInt16BE(index + 2); shares.push({ group: share.readUInt16BE(index), bytes: size }); index += 4 + size; }
  const settings = extensions.find((extension) => extension.type === 17513 || extension.type === 17613);
  const quiet = (values) => values.filter((value) => !isGrease(value));
  const types = extensions.map((extension) => extension.type);
  const sortedCiphers = quiet(ciphers).map(hex4).sort(), sortedTypes = quiet(types).filter((type) => type !== 0 && type !== 16).map(hex4).sort();
  const highest = Math.max(...quiet(versions), 0) === 0x0304 ? '13' : '12';
  const first = alpn[0] ?? '00';
  const two = (count) => String(Math.min(count, 99)).padStart(2, '0');
  return {
    serverName: of(0) ? of(0).subarray(5).toString('latin1') : null, records: found.records, bytes: message.length, legacyVersion: hex4(legacyVersion), sessionIdBytes: session, compressions,
    ciphers: quiet(ciphers).map(hex4), extensionsInOrder: types.map((type) => (isGrease(type) ? 'grease' : type)), extensionsSorted: quiet(types).sort((a, b) => a - b), extensionSizes: Object.fromEntries(extensions.filter(({ type }) => !isGrease(type) && ![0, 21, 41, 65037].includes(type)).map(({ type, data: body }) => [type, body.length])),
    groups: quiet(groups).map(hex4), signatureAlgorithms: quiet(algorithms).map(hex4), versions: quiet(versions).map(hex4), alpn, applicationSettings: settings ? `${settings.type}:${strings(settings.data).join(',')}` : null,
    keyShares: shares.filter((entry) => !isGrease(entry.group)).map((entry) => `${hex4(entry.group)}:${entry.bytes}`), certificateCompression: list16(of(27), 1).map(hex4), pointFormats: [...(of(11)?.subarray(1) ?? [])], encryptedHello: of(65037) ? of(65037)[0] : null, resumes: types.includes(41),
    greaseIn: [ciphers.some(isGrease) && 'ciphers', types.some(isGrease) && 'extensions', groups.some(isGrease) && 'groups', algorithms.some(isGrease) && 'signature algorithms', versions.some(isGrease) && 'versions', shares.some((entry) => isGrease(entry.group)) && 'key shares'].filter(Boolean),
    ja3: createHash('md5').update([legacyVersion, quiet(ciphers).join('-'), quiet(types).join('-'), quiet(groups).join('-'), [...(of(11)?.subarray(1) ?? [])].join('-')].join(',')).digest('hex'),
    ja4: `t${highest}${of(0) ? 'd' : 'i'}${two(sortedCiphers.length)}${two(quiet(types).length)}${first[0]}${first.at(-1)}_${hash12(sortedCiphers.join(','))}_${hash12(`${sortedTypes.join(',')}_${quiet(algorithms).map(hex4).join(',')}`)}`,
  };
}

// --- the opening of HTTP/2 ----------------------------------------------------------------------------
const SETTINGS = { 1: 'HEADER_TABLE_SIZE', 2: 'ENABLE_PUSH', 3: 'MAX_CONCURRENT_STREAMS', 4: 'INITIAL_WINDOW_SIZE', 5: 'MAX_FRAME_SIZE', 6: 'MAX_HEADER_LIST_SIZE', 8: 'ENABLE_CONNECT_PROTOCOL', 9: 'NO_RFC7540_PRIORITIES' };
function openingFrames(data) {
  const frames = [];
  let at = 24;
  while (at + 9 <= data.length && frames.length < 12) {
    const size = data.readUIntBE(at, 3), type = data[at + 3], flags = data[at + 4], stream = data.readUInt32BE(at + 5) & 0x7fffffff, body = data.subarray(at + 9, at + 9 + size);
    if (body.length < size) break;
    if (type === 4 && !(flags & 1)) { const values = []; for (let index = 0; index + 5 < body.length; index += 6) { const id = body.readUInt16BE(index); values.push(`${SETTINGS[id] ?? (isGrease(id) ? 'grease' : id)}=${isGrease(id) ? '*' : body.readUInt32BE(index + 2)}`); } frames.push(`SETTINGS ${values.join(' ')}`); }
    else if (type === 8) frames.push(`WINDOW_UPDATE stream ${stream} by ${body.readUInt32BE(0)}`);
    else if (type === 2) frames.push(`PRIORITY stream ${stream} on ${body.readUInt32BE(0) & 0x7fffffff} weight ${body[4] + 1}`);
    else if (type === 1) { frames.push(`HEADERS stream ${stream}${flags & 0x20 ? ` on ${body.readUInt32BE(0) & 0x7fffffff} weight ${body[4] + 1}${body[0] & 0x80 ? ' exclusive' : ''}` : ''}`); break; }
    at += 9 + size;
  }
  return frames;
}

const listenOn = (server, port, host) => new Promise((resolve, reject) => { server.once('error', reject); server.listen(port, host, () => resolve(server.address().port)); });

// Both loopback addresses on one port, because 'localhost' may be asked for on either.
async function listenBoth(make, port = 0) {
  const first = make();
  const bound = await listenOn(first, port, '127.0.0.1');
  const second = make();
  await listenOn(second, bound, '::1').catch(() => {});
  return { port: bound, close: () => { for (const server of [first, second]) { server.closeAllConnections?.(); server.close(() => {}); } } };
}

export async function startSite({ onReport, port = 0, own = false } = {}) {
  const certificate = makeCertificate();
  const runs = new Map();
  const of = (run) => { if (!runs.has(run)) runs.set(run, { run, groups: {}, times: {}, restored: [], requests: [], hellos: [], http2: null, waiting: [] }); return runs.get(run); };
  const sockets = new Set();
  const track = (socket) => { sockets.add(socket); socket.on('close', () => sockets.delete(socket)); socket.on('error', () => {}); };
  // The hello comes before any request can name its run, so the server is told whose turn it is by the last run that asked for a page.
  let current = 'none';

  const hello = await listenBoth(() => createTcp((socket) => {
    track(socket);
    let data = Buffer.alloc(0);
    socket.on('data', (chunk) => {
      data = Buffer.concat([data, chunk]);
      const read = readHello(data);
      if (read || data.length > 65536) { if (read) of(current).hellos.push(read); socket.end(Buffer.from([0x15, 3, 3, 0, 2, 2, 40])); data = Buffer.alloc(0); }
    });
    socket.setTimeout(10000, () => socket.destroy());
  }));

  const h2 = await listenBoth(() => createTls({ key: certificate.key, cert: certificate.cert, ALPNProtocols: ['h2'] }, (socket) => {
    track(socket);
    let opening = Buffer.alloc(0);
    const tap = new Duplex({ read() {}, write(chunk, _, done) { socket.write(chunk, done); }, final(done) { socket.end(done); } });
    socket.on('data', (chunk) => { if (opening.length < 65536) opening = Buffer.concat([opening, chunk]); tap.push(chunk); });
    socket.on('end', () => tap.push(null));
    const session = performServerHandshake(tap);
    session.on('error', () => {});
    session.on('stream', (stream, headers, _, raw) => {
      const names = raw.filter((__, index) => index % 2 === 0);
      if (headers[':method'] === 'GET') of(current).http2 ??= { frames: openingFrames(opening), pseudoOrder: names.filter((name) => name.startsWith(':')).join(','), headerOrder: names.filter((name) => !name.startsWith(':')).join(',') };
      stream.respond({ ':status': 200, 'content-type': 'application/json', 'access-control-allow-origin': '*' });
      stream.end('{"read":true}');
    });
  }).on('tlsClientError', () => {}));

  const ports = { hello: hello.port, h2: h2.port, http: 0 };
  let visitors = 0;
  const http = await listenBoth(() => createHttp(async (request, response) => {
    const url = new URL(request.url, 'http://loopback');
    // The short address a person types: each visit becomes a run of its own.
    if (own && url.pathname === '/' && !url.searchParams.has('run')) { response.writeHead(302, { location: `/first?own=1&run=own-${++visitors}`, 'cache-control': 'no-store' }); response.end(); return; }
    const run = url.searchParams.get('run') ?? current;
    const answer = (status, type, body, more = {}) => { response.writeHead(status, { 'content-type': type, ...more }); response.end(body); };
    if (request.method === 'POST' && url.pathname === '/report') {
      const parts = []; for await (const part of request) parts.push(part);
      const entry = of(run), group = url.searchParams.get('group'), load = url.searchParams.get('load'), age = url.searchParams.get('age');
      // A browser that brings a tab back runs its page again, from its cache and with no request, under the same
      // name. Such a page is kept apart: it is another reading, and it would replace what the first one said.
      if (group === 'atStart') { if (entry.load === undefined) entry.load = load; else entry.restored.push({ load, groups: {}, times: {} }); }
      const into = entry.restored.find((page) => page.load === load) ?? entry;
      try { into.groups[group] = JSON.parse(Buffer.concat(parts).toString('utf8')); } catch (error) { into.groups[group] = { unreadable: String(error) }; }
      if (!entry.report) entry.report = headersOf(request);
      // How old the page was when it sent a group: a slow reading and one that stopped look the same without it.
      if (age) into.times[group] = Number(age);
      answer(204, 'text/plain', '');
      onReport?.(run, group);
      for (const waiter of entry.waiting.splice(0)) waiter();
      return;
    }
    if (!['/favicon.ico', '/background'].includes(url.pathname)) of(run).requests.push({ path: url.pathname, host: request.headers.host?.split(':')[0], ...headersOf(request) });
    if (url.pathname === '/first') {
      current = run;
      const next = `http://127.0.0.1:${ports.http}/?${url.searchParams}`;
      return answer(200, 'text/html; charset=utf-8', `<!doctype html><title>starting</title><script>localStorage.setItem('parity-first', 'set at top level'); location.replace(${JSON.stringify(next)});</script>`, { 'set-cookie': 'parity-first=set-at-top-level; Path=/; SameSite=None; Secure' });
    }
    if (url.pathname === '/') return answer(200, 'text/html; charset=utf-8', `<!doctype html><html lang="en"><meta charset="utf-8"><title>reading</title><script>{ const format = Intl.DateTimeFormat().resolvedOptions(); globalThis.atStart = { language: navigator.language, languages: navigator.languages.join(','), locale: format.locale, timezone: format.timeZone }; }</script><body><h1>What a page can read about this browser</h1><p id="progress">Starting ...</p><p>This page is served from this PC and sends what it reads back to it, and nowhere else.</p><script id="ports" type="application/json">${JSON.stringify(ports)}</script><script type="module" src="/collect.js"></script></body></html>`, { 'accept-ch': 'Sec-CH-UA-Full-Version-List, Sec-CH-UA-Platform-Version, Sec-CH-UA-Arch, Sec-CH-UA-Bitness, Sec-CH-UA-Model, Sec-CH-UA-WoW64, Sec-CH-Prefers-Color-Scheme, Sec-CH-Prefers-Reduced-Motion, Device-Memory, DPR, Viewport-Width', 'cache-control': url.searchParams.has('fresh') ? 'no-store' : 'max-age=0' });
    if (url.pathname === '/collect.js') return answer(200, 'text/javascript; charset=utf-8', await readFile(new URL('collect.js', HERE)));
    if (url.pathname === '/worker.js') return answer(200, 'text/javascript', "self.addEventListener('fetch', () => {});");
    if (url.pathname === '/thread.js') return answer(200, 'text/javascript', 'postMessage(navigator.userAgent);');
    if (url.pathname === '/clean') return answer(200, 'text/html; charset=utf-8', "<!doctype html><title>done</title><h1>Done</h1><p>Everything is read, and what the page had stored in this browser is taken out again. What stays is a few lines in this browser's history, all of them addresses of this page on localhost and 127.0.0.1. You can close this tab.</p><script>localStorage.removeItem('parity-first');</script>", { 'set-cookie': 'parity-first=; Path=/; Max-Age=0; SameSite=None; Secure' });
    if (url.pathname === '/blank') return answer(200, 'text/html', '<!doctype html><title>blank</title>');
    // A page whose timers a hidden window holds back, or a back that does nothing, is not left waiting: it is opened
    // again after 15 s, which its reading says by its navigation type, `navigate` where a back says `back_forward`.
    if (url.pathname === '/away') return answer(200, 'text/html', `<!doctype html><title>away</title><script>addEventListener("load", () => { setTimeout(() => history.back(), 400); setTimeout(() => location.replace(${JSON.stringify(`/?${own ? 'own=1&' : ''}run=${encodeURIComponent(run)}`)}), 15000); });</script>`, { 'cache-control': 'max-age=60' });
    if (url.pathname === '/third') return answer(200, 'text/html', `<!doctype html><script>let storage; try { storage = localStorage.getItem('parity-first') ?? 'its own, empty'; } catch (error) { storage = 'refused ' + error.name; } parent.postMessage({ thirdParty: { storage, cookie: ${JSON.stringify(/parity-first=/.test(request.headers.cookie ?? '') ? 'sent' : 'not sent')} } }, '*');</script>`);
    if (url.pathname === '/background') return answer(200, 'text/html', `<!doctype html><title>background</title><script>addEventListener('load', () => setTimeout(() => { let ticks = 0, frames = 0; const timer = setInterval(() => ticks++, 100); const step = () => { frames++; requestAnimationFrame(step); }; requestAnimationFrame(step); const began = performance.now(); const worker = null; setTimeout(async () => { clearInterval(timer); await fetch('/report?run=${encodeURIComponent(run)}&group=background', { method: 'POST', body: JSON.stringify({ visibility: document.visibilityState, hasFocus: document.hasFocus(), ticksOf100msIn5s: ticks, framesIn5s: frames, tookMs: Math.round(performance.now() - began) }) }); }, 5000); }, 1500));</script>`);
    return answer(404, 'text/plain', 'not here');
  }), port);
  ports.http = http.port;

  return {
    ports, certificate, runs,
    address: (run, extra = '') => `http://localhost:${ports.http}/first?run=${encodeURIComponent(run)}${extra}`,
    direct: (run, extra = '') => `http://127.0.0.1:${ports.http}/?run=${encodeURIComponent(run)}${extra}`,
    background: (run) => `http://127.0.0.1:${ports.http}/background?run=${encodeURIComponent(run)}`,
    of,
    async wait(run, names, ms, restored = 0) {
      const until = Date.now() + ms, entry = of(run);
      while (restored > 0 ? entry.restored.filter((page) => page.groups.done).length < restored : !names.every((name) => entry.groups[name] !== undefined)) {
        const left = until - Date.now();
        if (left <= 0) return false;
        await new Promise((resolve) => { const timer = setTimeout(resolve, Math.min(left, 1000)); entry.waiting.push(() => { clearTimeout(timer); resolve(); }); });
      }
      return true;
    },
    close() { for (const server of [http, hello, h2]) server.close(); for (const socket of sockets) socket.destroy(); },
  };
}

function headersOf(request) {
  const names = [], values = {};
  for (let index = 0; index < request.rawHeaders.length; index += 2) { names.push(request.rawHeaders[index]); values[request.rawHeaders[index].toLowerCase()] = request.rawHeaders[index + 1]; }
  // Every port of an address shares its cookies, so another site of this machine may have some here: only this page's own are kept.
  if (values.cookie) values.cookie = values.cookie.split('; ').filter((cookie) => cookie.startsWith('parity-')).join('; ');
  return { order: names.join(','), values };
}
