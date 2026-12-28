// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
//
// Whether Chromium closes a tab that an address on its own command line opened, once the
// page in it calls window.close(). A command line is how Windows' shell hands a person's
// start to the browser, so this is the nearest a browser without a window comes to the tab
// a Start Menu click opens.
//
//   node replaced.mjs <chrome.exe> <profile folder, new> <rounds>
//
// Each round starts a headless browser with one address, which is all a headless start
// takes, opens a second tab over its debugging port, and has the server tell the first page
// that it was replaced, as BrowserAI's page is told: by an event, on which its script calls
// window.close(). The page is served the way BrowserAI's is, the token's address answered
// with a redirect to one without it. Rounds alternate between a first page left alone and
// one whose own link was followed first. What is open is read from the browser's own list of
// targets.

import http from 'node:http';
import { spawn } from 'node:child_process';
import { mkdirSync, readFileSync, existsSync } from 'node:fs';
import { join } from 'node:path';

const [chrome, root, rounds] = [process.argv[2], process.argv[3], Number(process.argv[4] ?? 6)];
const sleep = (ms) => new Promise((done) => setTimeout(done, ms));
const streams = new Map();
const asked = [];

const page = (tab) => `<!doctype html><title>tab ${tab}</title><a href="/other?tab=${tab}">other</a><p></p><script>
const events = new EventSource('/events?tab=${tab}');
events.addEventListener('superseded', () => { events.close(); window.close(); document.querySelector('p').textContent = 'replaced'; });
</script>`;

const server = http.createServer((request, response) => {
  asked.push(`${request.url} ${request.headers['sec-fetch-site']}`);
  const url = new URL(request.url, 'http://127.0.0.1');
  const tab = url.searchParams.get('tab');
  if (url.pathname === '/token/') {
    response.writeHead(303, { Location: `/?tab=${tab}`, 'Set-Cookie': 'seen=1; Path=/; HttpOnly; SameSite=Strict' }).end();
  } else if (url.pathname === '/events') {
    response.writeHead(200, { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-store' }).write(':\n\n');
    streams.set(tab, response);
  } else if (url.pathname === '/' || url.pathname === '/other') {
    response.writeHead(200, { 'Content-Type': 'text/html', 'Cache-Control': 'no-store' }).end(page(tab));
  } else {
    response.writeHead(404).end();
  }
});

await new Promise((done) => server.listen(0, '127.0.0.1', done));
const origin = `http://127.0.0.1:${server.address().port}`;

async function until(what, read) {
  for (let i = 0; i < 300; i++) {
    const got = await read().catch(() => undefined);
    if (got) { return got; }
    await sleep(100);
  }
  throw new Error(`never: ${what}`);
}

async function evaluate(target, expression) {
  const socket = new WebSocket(target.webSocketDebuggerUrl);
  await new Promise((done, fail) => { socket.onopen = done; socket.onerror = fail; });
  const answer = await new Promise((done) => {
    socket.onmessage = (event) => done(JSON.parse(event.data));
    socket.send(JSON.stringify({ id: 1, method: 'Runtime.evaluate', params: { expression, returnByValue: true } }));
  });
  socket.close();
  return answer.result?.result?.value;
}

for (let round = 1; round <= rounds; round++) {
  const followed = round % 2 === 0;
  const profile = join(root, `profile-${round}`);
  mkdirSync(profile, { recursive: true });
  const [first, second] = [`${round}1`, `${round}2`];
  asked.length = 0;

  // Without --no-sandbox no page loaded in a browser started here, on 2026-12-25 in both
  // provisioned revisions, 1259 and 1247: the server was asked for nothing.
  const browser = spawn(chrome, [
    '--headless=new', '--no-sandbox', '--no-first-run', '--no-default-browser-check', `--user-data-dir=${profile}`,
    '--remote-debugging-port=0', `${origin}/token/?tab=${first}`,
  ], { windowsHide: true, stdio: 'ignore' });

  try {
    const active = join(profile, 'DevToolsActivePort');
    const port = await until('the debugging port', async () => existsSync(active) && readFileSync(active, 'utf8').split('\n')[0]);
    const targets = async () => (await (await fetch(`http://127.0.0.1:${port}/json/list`)).json()).filter((target) => target.type === 'page');
    const at = async (tab) => (await targets()).find((target) => target.url.endsWith(`tab=${tab}`));

    await until('the first stream', async () => streams.get(first));
    await fetch(`http://127.0.0.1:${port}/json/new?${encodeURIComponent(`${origin}/token/?tab=${second}`)}`, { method: 'PUT' });
    await until('the second stream', async () => streams.get(second));
    if (followed) {
      streams.delete(first);
      await evaluate(await at(first), `document.querySelector('a').click()`);
      await until('its stream after the link', async () => streams.get(first));
    }
    const history = await evaluate(await at(first), 'history.length');
    const before = (await targets()).length;

    streams.get(first).write('event: superseded\ndata: {}\n\n');
    await sleep(1500);
    const left = await at(first);
    const says = left ? await evaluate(left, `document.querySelector('p').textContent`) : null;
    console.log(JSON.stringify({ round, followed, history, before, firstClosed: !left, says, after: (await targets()).length }));
  } catch (failure) {
    console.log(JSON.stringify({ round, followed, failure: failure.message, exit: browser.exitCode, asked }));
    // A browser that never came up says nothing about its tabs, and the next would not either.
    if (asked.length === 0) { process.exitCode = 1; round = rounds; }
  } finally {
    // This rig's own child, by its own handle; the processes it started end with it.
    browser.kill();
    await sleep(700);
  }
}
server.close();
process.exit();
