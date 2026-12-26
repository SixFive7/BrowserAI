// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
//
// Whether a browser that is already running closes a tab that a second start of the same program
// handed to it, once the page in the tab calls window.close(). Windows ends a person's click on
// a link or a Start Menu entry in such a second start: the default browser's registered command
// with the address in it.
//
//   node handover.mjs <chromium|firefox> <program> <profile folder, new> <rounds of each kind>
//
// It is started by handover.py, which puts it and every browser it starts on a desktop nobody
// sees. One browser runs with its own new tab, started with no address. Every tab after that
// comes from a second start on the same profile, which hands the address over and ends. The
// server tells each tab that it was replaced once the next one has connected, as BrowserAI's
// page is told. Tabs alternate between one left alone and one whose own link was followed first.
//
// Nothing drives the browser and no debugging port is open: a tab counts as closed when its page
// said it was leaving and was not heard after the second that followed, and as kept when it is
// still heard.

import http from 'node:http';
import { spawn } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [family, program, profile] = process.argv.slice(2);
const each = Number(process.argv[5] ?? 6);
const sleep = (ms) => new Promise((done) => setTimeout(done, ms));
const print = (entry) => console.log(JSON.stringify(entry));

const page = (tab, doc) => `<!doctype html><title>tab ${tab} ${doc}</title><a href="/other?tab=${tab}">other</a><p></p><script>
const say = (what, more = '') => navigator.sendBeacon('/say?what=' + what + '&tab=${tab}&doc=${doc}' + more);
say('open', '&history=' + history.length + '&shown=' + document.visibilityState + '&opener=' + Boolean(window.opener));
const events = new EventSource('/events?tab=${tab}&doc=${doc}');
events.addEventListener('follow', () => document.querySelector('a').click());
events.addEventListener('superseded', () => { events.close(); window.close(); document.querySelector('p').textContent = 'replaced'; });
setInterval(() => say('alive'), 1000);
addEventListener('pagehide', () => say('leaving'));
</script>`;

const said = [];
const streams = new Map();
const server = http.createServer((request, response) => {
  const url = new URL(request.url, 'http://127.0.0.1');
  const tab = Number(url.searchParams.get('tab')), doc = url.searchParams.get('doc');
  if (url.pathname === '/token/') {
    said.push({ at: Date.now(), what: 'asked for', tab, site: request.headers['sec-fetch-site'] });
    response.writeHead(303, { Location: `/?tab=${tab}`, 'Set-Cookie': 'seen=1; Path=/; HttpOnly; SameSite=Strict' }).end();
  } else if (url.pathname === '/say') {
    said.push({ at: Date.now(), ...Object.fromEntries(url.searchParams), tab });
    request.resume();
    response.writeHead(204).end();
  } else if (url.pathname === '/events') {
    response.writeHead(200, { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-store' }).write(':\n\n');
    streams.set(`${tab} ${doc}`, response);
  } else if (url.pathname === '/' || url.pathname === '/other') {
    response.writeHead(200, { 'Content-Type': 'text/html', 'Cache-Control': 'no-store' }).end(page(tab, url.pathname === '/' ? 'first' : 'other'));
  } else {
    response.writeHead(404).end();
  }
});
await new Promise((done) => server.listen(0, '127.0.0.1', done));
const address = (tab) => `http://127.0.0.1:${server.address().port}/token/?tab=${tab}`;

async function until(ms, read) {
  for (let waited = 0; waited < ms; waited += 100) {
    const got = read();
    if (got) { return got; }
    await sleep(100);
  }
  return undefined;
}

// The registered command is chrome.exe --single-argument <address>, and in Firefox
// firefox.exe -osint -url "<address>". The profile is the one thing added, because it has to be
// a scratch one. Firefox ends at once when -osint comes with anything but -url or -private-window and
// one argument (EnsureCommandlineSafe in its toolkit/xre/CmdLineAndEnvUtils.h), so -osint is left out.
const FIRST = { chromium: [`--user-data-dir=${profile}`], firefox: ['-profile', profile] }[family];
const HANDED = { chromium: (to) => ['--single-argument', to], firefox: (to) => ['-url', to] }[family];
const start = (more) => spawn(program, [...FIRST, ...more], { stdio: 'ignore', windowsHide: true });

mkdirSync(profile, { recursive: true });
// A Chrome for Testing that was never started before opens a welcome window and loads no page until it
// is closed. This empty file is what it leaves behind then.
if (family === 'chromium') { writeFileSync(join(profile, 'First Run'), ''); }

async function handOver(tab) {
  const from = Date.now(), second = start(HANDED(address(tab)));
  let ended;
  second.once('exit', (code) => { ended = { exit: code, ms: Date.now() - from }; });
  const connected = await until(20000, () => streams.get(`${tab} first`));
  await until(5000, () => ended);
  return { connected: Boolean(connected), second: ended ?? 'still running' };
}

const running = start([]);
await sleep(6000);
const first = await handOver(1);
print({ family, first });

if (first.connected) {
  let before = { tab: 1, followed: false };
  for (let tab = 2; tab <= 2 * each + 1; tab++) {
    // The older tab as a person leaves it: untouched, or with one of its links followed.
    if (before.followed) {
      await sleep(1000);
      streams.get(`${before.tab} first`).write('event: follow\ndata: {}\n\n');
      await until(20000, () => streams.get(`${before.tab} other`));
    }
    await sleep(1000);

    const handed = await handOver(tab);
    if (!handed.connected) { print({ tab, failure: 'the address was never opened', ...handed }); break; }

    const at = Date.now(), doc = before.followed ? 'other' : 'first';
    streams.get(`${before.tab} ${doc}`).write('event: superseded\ndata: {}\n\n');
    await sleep(4500);
    const of = said.filter((entry) => entry.tab === before.tab && entry.doc === doc);
    const heard = of.filter((entry) => entry.what === 'alive' && entry.at > at + 1000).length;
    const left = of.some((entry) => entry.what === 'leaving' && entry.at >= at);
    const opened = of.find((entry) => entry.what === 'open');
    print({
      tab: before.tab, followed: before.followed, history: Number(opened?.history), opener: opened?.opener, shown: opened?.shown,
      site: said.find((entry) => entry.tab === before.tab && entry.what === 'asked for')?.site,
      outcome: left && heard === 0 ? 'closed' : !left && heard > 0 ? 'kept' : 'unclear', left, heardAfter: heard, replacedBy: tab, second: handed.second,
    });
    before = { tab, followed: tab % 2 === 0 };
  }
  const since = Date.now();
  await sleep(3000);
  const heard = said.filter((entry) => entry.what === 'alive' && entry.at > since).map((entry) => entry.tab);
  // Firefox's first process is its launcher, which ends once the browser is up.
  print({ openAtTheEnd: [...new Set(heard)].sort((a, b) => a - b), firstProcess: running.exitCode === null ? 'runs' : 'ended' });
}

// The job handover.py made ends the browser with this process.
process.exit(first.connected ? 0 : 1);
