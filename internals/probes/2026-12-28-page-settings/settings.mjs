// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// The payload's own @playwright/mcp on a new profile, one arm at a time, with the configuration BrowserAI
// writes and the keys an arm adds to it: what a page reads as its screen, its theme and its pop-ups, and
// what comes back when the browser is started again on the same profile. run.py starts this inside a job.
//
//   --payload <the payload folder>  --browsers <a folder with the pinned browsers>  --scratch <folder>
//   --out <new folder>  --screen 3840x2160  --arms name,name,...  --config-chromium <file>  --config-firefox <file>
//   --user-agent <what a hidden Chromium is given, as BrowserAI gives it>
//   --debug <Playwright's own DEBUG, its lines in the child's stderr file; optional>

import { createServer } from 'node:http';
import { mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { EventLog, McpClient, delay, parseArgs, required } from '../2026-10-13-restore-stall/lib.mjs';

const args = required(parseArgs(process.argv.slice(2)), 'payload', 'browsers', 'scratch', 'out', 'arms', 'screen', 'user-agent');
const log = new EventLog(join(args.out, 'events.jsonl'));
const [width, height] = args.screen.split('x').map(Number);
const SCREEN = { width, height };

// ---- the page

const reports = [], requests = [];
const READ = `() => { const m = (q) => matchMedia(q).matches; return {
  screen: screen.width + 'x' + screen.height, avail: screen.availWidth + 'x' + screen.availHeight + '@' + screen.availLeft + ',' + screen.availTop,
  depth: screen.colorDepth, orientation: screen.orientation ? screen.orientation.type + '/' + screen.orientation.angle : null, extended: screen.isExtended,
  inner: innerWidth + 'x' + innerHeight, outer: outerWidth + 'x' + outerHeight, at: screenX + ',' + screenY, dpr: devicePixelRatio,
  deviceWidth: m('(device-width: ' + screen.width + 'px)'),
  scheme: m('(prefers-color-scheme: dark)') ? 'dark' : m('(prefers-color-scheme: light)') ? 'light' : 'none',
  touch: navigator.maxTouchPoints, coarse: m('(pointer: coarse)'), hover: m('(hover: hover)'), ontouchstart: 'ontouchstart' in window,
  mobile: navigator.userAgentData ? navigator.userAgentData.mobile + '/' + navigator.userAgentData.platform : null, platform: navigator.platform, ua: navigator.userAgent,
  layout: document.documentElement.clientWidth, visual: visualViewport ? Math.round(visualViewport.width) + '@' + Math.round(visualViewport.scale * 100) / 100 : null,
  languages: navigator.languages.join(','), zone: Intl.DateTimeFormat().resolvedOptions().timeZone, history: history.length, kept: sessionStorage.getItem('kept'), opener: !!window.opener,
  activated: navigator.userActivation ? navigator.userActivation.isActive + '/' + navigator.userActivation.hasBeenActive : null }; }`;
const page = (id, query) => `<!doctype html><html><head><meta charset="utf-8">${query.get('viewport') === 'no' ? '' : '<meta name="viewport" content="width=device-width, initial-scale=1">'}<title>${id}</title></head><body>
<h1>${id}</h1><button id="pop" onclick="window.popped = String(!!window.open('/page?id=${id}-popped'))">open now</button>
<button id="twice" onclick="window.twice = [window.open('/blank?1'), window.open('/blank?2')].map((w) => !!w).join()">open two</button>
<button id="soon" onclick="setTimeout(() => { window.soon = String(!!window.open('/blank?soon')) }, 1500)">open in 1.5 s</button>
<button id="late" onclick="setTimeout(() => { window.late = String(!!window.open('/blank?late')) }, 7000)">open in 7 s</button>
<a id="link" target="_blank" href="/blank?link">a link with target _blank</a>
<script>
const read = ${READ};
const send = (when, more) => fetch('/report', { method: 'POST', body: JSON.stringify({ id: ${JSON.stringify(id)}, when, ...more, ...read() }) });
send('start');
setTimeout(() => { ${query.get('keep') ? `sessionStorage.setItem('kept', 'yes');` : ''} send('later'); }, 1000);
${query.get('popup') === 'by-itself' ? `// A window without a click, at three moments: while the page is read, a moment after it loaded, and 7 s after that.
const byItself = (moment) => { const active = navigator.userActivation ? navigator.userActivation.isActive : null; const w = window.open('/blank?' + moment, '_blank', 'width=240,height=180'); send('popup-' + moment, { popup: w ? 'opened' : 'blocked', active }); if (w) setTimeout(() => w.close(), 300); };
byItself('reading'); addEventListener('load', () => { setTimeout(() => byItself('loaded'), 300); setTimeout(() => byItself('late'), 7000); });` : ''}
</script></body></html>`;
const site = createServer((request, response) => {
  const url = new URL(request.url, 'http://127.0.0.1');
  if (url.pathname === '/report') { let body = ''; request.on('data', (chunk) => { body += chunk; }).on('end', () => { reports.push({ t: Date.now(), ...JSON.parse(body) }); response.writeHead(204).end(); }); return; }
  if (url.pathname === '/page') {
    const h = request.headers;
    requests.push({ t: Date.now(), id: url.searchParams.get('id'), scheme: h['sec-ch-prefers-color-scheme'] ?? null, mobile: h['sec-ch-ua-mobile'] ?? null, platform: h['sec-ch-ua-platform'] ?? null, ua: h['user-agent'], language: h['accept-language'], viewport: h['sec-ch-viewport-width'] ?? null, dpr: h['sec-ch-dpr'] ?? null });
    const hints = 'Sec-CH-Prefers-Color-Scheme, Sec-CH-Viewport-Width, Sec-CH-DPR';
    response.writeHead(200, { 'Content-Type': 'text/html', 'Cache-Control': 'no-store', 'Accept-CH': hints, 'Critical-CH': 'Sec-CH-Prefers-Color-Scheme' }).end(page(url.searchParams.get('id'), url.searchParams));
    return;
  }
  response.writeHead(200, { 'Content-Type': 'text/html' }).end('<title>blank</title>');
});
await new Promise((resolve) => site.listen(0, '127.0.0.1', resolve));
const at = (id, more = '') => `http://127.0.0.1:${site.address().port}/page?id=${id}${more}`;

// ---- one child

const BASE = {
  chromium: JSON.parse(await readFile(args['config-chromium'], 'utf8')),
  firefox: JSON.parse(await readFile(args['config-firefox'], 'utf8')),
};
const PERMISSIONS = ['clipboard-read', 'clipboard-write', 'screen-wake-lock', 'accelerometer', 'gyroscope', 'magnetometer', 'background-sync', 'payment-handler'];

const CHANGES = {
  screen: (config) => { config.browser.contextOptions.screen = SCREEN; },
  dark: (config) => { config.browser.contextOptions.colorScheme = 'dark'; },
  light: (config) => { config.browser.contextOptions.colorScheme = 'light'; },
  system: (config) => { config.browser.contextOptions.colorScheme = null; },
  popups: (config) => {
    if (config.browser.browserName === 'chromium') config.browser.launchOptions.ignoreDefaultArgs.push('--disable-popup-blocking');
    else config.browser.launchOptions.firefoxUserPrefs['dom.disable_open_during_load'] = true;
  },
  blank: (config) => { config.browser.launchOptions.ignoreDefaultArgs = config.browser.launchOptions.ignoreDefaultArgs.filter((argument) => argument !== 'about:blank'); },
  noviewport: (config) => { delete config.browser.contextOptions.viewport; },
  // The first page is an app window's, which Chromium opens in place of the session's windows; the session
  // comes back when Playwright opens the first tab after it.
  app: (config) => { config.browser.launchOptions.args.push('--app=data:text/html,'); },
  appblank: (config) => { config.browser.launchOptions.args.push('--app=about:blank'); },
};

async function childOf(run, family, headed, changes, cli, name = 'config.json') {
  const root = join(args.scratch, run), config = structuredClone(BASE[family]);
  await mkdir(join(root, 'output'), { recursive: true });
  config.browser.userDataDir = join(root, 'profile');
  config.outputDir = join(root, 'output');
  config.browser.launchOptions.downloadsPath = join(root, 'downloads');
  config.browser.launchOptions.headless = !headed;
  if (family === 'chromium') config.browser.contextOptions.permissions = PERMISSIONS;
  // As BrowserAI starts a hidden Chromium: with the user agent of one with a window.
  if (family === 'chromium' && !headed) config.browser.launchOptions.args.push(`--user-agent=${args['user-agent']}`);
  for (const change of changes) { const apply = CHANGES[change]; apply(config); }
  await writeFile(join(root, name), JSON.stringify(config, null, 1));
  const { NODE_OPTIONS: _, ...environment } = process.env;
  let starts = 0;
  return {
    config,
    start: async () => {
      const client = new McpClient(join(args.payload, 'node', 'node.exe'), [join(args.payload, 'mcp', 'node_modules', '@playwright', 'mcp', 'cli.js'), '--config', join(root, name), '--sandbox', ...cli], { cwd: join(root, 'output'), stderrPath: join(args.out, `${run}-${name.slice(0, -5)}-${++starts}.stderr.txt`), log, label: run, env: { ...environment, PWTEST_SERVER_REGISTRY: join(args.scratch, 'registry'), PLAYWRIGHT_BROWSERS_PATH: args.browsers, PLAYWRIGHT_SKIP_BROWSER_GC: '1', PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD: '1', ...(args.debug ? { DEBUG: args.debug } : {}) } });
      await client.handshake('2025-11-25', 'page-settings-rig');
      return client;
    },
  };
}

const said = [];
async function ask(client, run, tool, input) {
  const answer = await client.call(tool, input, 200000);
  said.push({ run, tool, input, ms: answer.ms, isError: answer.isError, text: answer.text });
  return answer.text;
}
const evaluate = (client, run, code) => ask(client, run, 'browser_evaluate', { function: code });
async function report(id, when, after = 0, limit = 12000) {
  for (let waited = 0; waited < limit; waited += 100) {
    const found = reports.find((entry) => entry.id === id && entry.when === when && entry.t >= after);
    if (found) return found;
    await delay(100);
  }
  return null;
}
const asked = (id, after = 0) => requests.filter((entry) => entry.id === id && entry.t >= after);

// ---- what an arm does

async function look(run, arm) {
  const { start } = await childOf(run, arm.family, arm.headed, arm.changes, arm.cli ?? []);
  const out = {}, id = (name) => `${run}-${name}`;
  let client = await start();
  out.navigate = await ask(client, run, 'browser_navigate', { url: at(id('first'), '&popup=by-itself&keep=1') });
  out.first = await report(id('first'), 'later');
  out.firstAtStart = await report(id('first'), 'start');
  await report(id('first'), 'popup-late', 0, 15000);
  out.byItself = Object.fromEntries(['reading', 'loaded', 'late'].map((moment) => { const said = reports.find((entry) => entry.id === id('first') && entry.when === `popup-${moment}`); return [moment, said && `${said.popup}, activation ${said.active}`]; }));
  out.requests = asked(id('first'));
  out.console = await ask(client, run, 'browser_console_messages', { level: 'debug', all: true });
  out.tabs1 = await ask(client, run, 'browser_tabs', { action: 'list' });
  await ask(client, run, 'browser_tabs', { action: 'select', index: 0 });

  // Each way an agent opens a window. After each, whatever opened is closed again.
  const opened = async (what) => {
    await delay(700);
    const list = await ask(client, run, 'browser_tabs', { action: 'list' });
    const count = (list.match(/^- \d+:/gm) ?? []).length;
    for (let index = count - 1; index > 0; index--) await ask(client, run, 'browser_tabs', { action: 'close', index });
    await ask(client, run, 'browser_tabs', { action: 'select', index: 0 });
    out[what] = { newTabs: count - 1, said: await evaluate(client, run, '() => [window.popped, window.twice, window.soon, window.late, window.evaluated, window.ran].map(String).join()') };
  };
  out.clickAnswer = await ask(client, run, 'browser_click', { element: 'open now', target: '#pop' });
  await opened('click');
  await ask(client, run, 'browser_click', { element: 'the link', target: '#link' });
  await opened('link');
  await ask(client, run, 'browser_click', { element: 'open two', target: '#twice' });
  await opened('twoInOneClick');
  await ask(client, run, 'browser_click', { element: 'soon', target: '#soon' });
  await delay(2200);
  await opened('soon');
  await ask(client, run, 'browser_click', { element: 'late', target: '#late' });
  await delay(8000);
  await opened('late');
  out.evaluateAnswer = await evaluate(client, run, "() => { const w = window.open('/blank?e'); window.evaluated = !!w; return w ? 'opened' : 'blocked'; }");
  await opened('evaluate');
  out.evaluateLateAnswer = await evaluate(client, run, "async () => { await new Promise((r) => setTimeout(r, 7000)); const w = window.open('/blank?e'); return w ? 'opened' : 'blocked'; }");
  await opened('evaluateLate');
  out.runAnswer = await ask(client, run, 'browser_run_code_unsafe', { code: "async (page) => page.evaluate(() => { const w = window.open('/blank?r'); window.ran = !!w; return w ? 'opened' : 'blocked'; })" });
  await opened('runCode');
  out.runClickAnswer = await ask(client, run, 'browser_run_code_unsafe', { code: "async (page) => { const [popup] = await Promise.all([page.waitForEvent('popup', { timeout: 5000 }).catch((e) => null), page.click('#pop')]); return popup ? popup.url() : 'no popup'; }" });
  await opened('runCodeClick');

  // A window that was opened, what a resize leaves, and what an agent's own theme does.
  out.popupReads = await report(id('first-popped'), 'later', 0, 1500);
  await ask(client, run, 'browser_resize', { width: 1200, height: 800 });
  out.afterResize = await evaluate(client, run, READ);
  for (const colorScheme of ['light', 'dark', null]) { await ask(client, run, 'browser_emulate_media', { colorScheme }); out[`emulated_${colorScheme}`] = await evaluate(client, run, "() => matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'"); }
  await ask(client, run, 'browser_navigate', { url: at(id('cleared')) });
  out.clearedHeader = asked(id('cleared')).map((entry) => entry.scheme);
  await ask(client, run, 'browser_tabs', { action: 'new', url: at(id('second')) });
  out.second = await report(id('second'), 'later');
  out.secondHeader = asked(id('second')).map((entry) => entry.scheme);
  await ask(client, run, 'browser_tabs', { action: 'new', url: at(id('isolated')), isolatedContext: 'other' });
  out.isolated = await report(id('isolated'), 'later');
  out.isolatedHeader = asked(id('isolated')).map((entry) => entry.scheme);
  out.config = await ask(client, run, 'browser_get_config', {});
  await delay(3000);
  await ask(client, run, 'browser_close', {});
  await client.end(20000);

  const again = Date.now();
  client = await start();
  out.tabsAgain = await ask(client, run, 'browser_tabs', { action: 'list' });
  await delay(3000);
  out.tabsAgainLater = await ask(client, run, 'browser_tabs', { action: 'list' });
  out.restored = { start: await report(id('second'), 'start', again), later: await report(id('second'), 'later', again), headers: asked(id('second'), again) };
  await ask(client, run, 'browser_close', {});
  await client.end(20000);
  return out;
}

// The profile's own setting "Continue where you left off", set through Chromium's settings page in a run whose
// one page is an app window's, which opens no normal window and leaves the session's last tabs where they are.
const SETTING = `new Promise((done) => chrome.settingsPrivate.setPref('session.restore_on_startup', 1, '', (taken) => done(location.href + ' ' + taken)))`;
async function prepare(run, arm) {
  const { start } = await childOf(run, arm.family, false, ['app'], [], 'prepare.json'), began = Date.now(), client = await start();
  const said = await ask(client, run, 'browser_run_code_unsafe', { code: `async (page) => { await page.goto('chrome://settings/'); const session = await page.context().newCDPSession(page); const answer = await session.send('Runtime.evaluate', { awaitPromise: true, returnByValue: true, expression: ${JSON.stringify(SETTING)} }); return JSON.stringify(answer.result) + ' ' + page.context().pages().map((each) => each.url()).join(); }` });
  await ask(client, run, 'browser_close', {});
  await client.end(20000);
  return { ms: Date.now() - began, said };
}

// Three tabs with a history and a sessionStorage value each, closed and started again, `times` times.
async function tabs(run, arm) {
  const { start } = await childOf(run, arm.family, arm.headed, arm.changes, arm.cli ?? []);
  const out = { rounds: [] }, id = (name) => `${run}-${name}`;
  // `late`: the first run is an ordinary session's, and the device comes with the first restart.
  let client = await (arm.late ? await childOf(run, arm.family, arm.headed, [], [], 'before.json') : { start }).start();
  for (const name of ['a', 'b', 'c']) {
    if (name === 'a') await ask(client, run, 'browser_navigate', { url: at(id('a0')) });
    else await ask(client, run, 'browser_tabs', { action: 'new', url: at(id(`${name}0`)) });
    await ask(client, run, 'browser_navigate', { url: at(id(name), '&keep=1') });
    await report(id(name), 'later');
  }
  out.first = { report: await report(id('a'), 'later'), start: await report(id('a'), 'start'), requests: asked(id('a')) };
  await ask(client, run, 'browser_navigate', { url: at(id('c'), '&keep=1&viewport=no') });
  await delay(1500);
  out.noMeta = reports.filter((entry) => entry.id === id('c')).at(-1);
  out.config = await ask(client, run, 'browser_get_config', {});
  out.before = await ask(client, run, 'browser_tabs', { action: 'list' });
  await delay(3000);
  await (arm.crash ? crash(client, run) : ask(client, run, 'browser_close', {}));
  await client.end(20000);
  if (arm.prepared) out.prepared = await prepare(run, arm);
  for (let round = 1; round <= (arm.times ?? 2); round++) {
    const began = Date.now();
    client = await start();
    const first = await ask(client, run, 'browser_tabs', { action: 'list' });
    await delay(4000);
    const later = await ask(client, run, 'browser_tabs', { action: 'list' });
    // `last`: every tab closed and one opened after it, in a browser that has just reopened its tabs.
    if (arm.last && round === 1) {
      const closing = [];
      for (let index = (later.match(/^- \d+:/gm) ?? []).length - 1; index >= 0; index--) closing.push(await ask(client, run, 'browser_tabs', { action: 'close', index }));
      const next = await ask(client, run, 'browser_navigate', { url: at(id('next')) });
      await delay(4000);
      out.last = { closing: closing.at(-1), next, list: await ask(client, run, 'browser_tabs', { action: 'list' }) };
    }
    out.rounds.push({ first, later, reports: reports.filter((entry) => entry.t >= began && entry.id.startsWith(run)), requests: requests.filter((entry) => entry.t >= began && entry.id.startsWith(run)) });
    await (arm.crash && round === 1 ? crash(client, run) : ask(client, run, 'browser_close', {}));
    await client.end(20000);
  }
  return out;
}
const crash = (client, run) => ask(client, run, 'browser_run_code_unsafe', { code: "async (page) => { const session = await page.context().newCDPSession(page); await session.send('Browser.crash'); }" });

const ARMS = {};
for (const family of ['chromium', 'firefox']) for (const headed of [false, true]) {
  const name = `${family}-${headed ? 'window' : 'hidden'}`, arm = (how, changes, more = {}) => ({ how, family, headed, changes, ...more });
  ARMS[`${name}-now`] = arm(look, []);
  ARMS[`${name}-dark`] = arm(look, ['screen', 'dark', 'popups']);
  ARMS[`${name}-light`] = arm(look, ['screen', 'light', 'popups']);
  ARMS[`${name}-system`] = arm(look, ['screen', 'system', 'popups']);
  ARMS[`${name}-tabs`] = arm(tabs, []);
  ARMS[`${name}-pixel`] = arm(tabs, [], { cli: ['--device', 'Pixel 7'] });
  ARMS[`${name}-pixel-blank`] = arm(tabs, ['blank'], { cli: ['--device', 'Pixel 7'], times: 4 });
  ARMS[`${name}-pixel-app`] = arm(tabs, ['app'], { cli: ['--device', 'Pixel 7'], times: 4 });
  ARMS[`${name}-pixel-kept`] = arm(tabs, ['app'], { cli: ['--device', 'Pixel 7'], times: 3, prepared: true });
  ARMS[`${name}-pixel-crash`] = arm(tabs, ['app'], { cli: ['--device', 'Pixel 7'], times: 2, prepared: true, crash: true });
  ARMS[`${name}-pixel-late`] = arm(tabs, ['app'], { cli: ['--device', 'Pixel 7'], times: 2, prepared: true, late: true });
  ARMS[`${name}-pixel-last`] = arm(tabs, ['app'], { cli: ['--device', 'Pixel 7'], times: 2, prepared: true, last: true });
  ARMS[`${name}-last`] = arm(tabs, [], { times: 2, last: true });
  ARMS[`${name}-pixel-appblank`] = arm(tabs, ['appblank'], { cli: ['--device', 'Pixel 7'], times: 2 });
  ARMS[`${name}-iphone`] = arm(tabs, [], { cli: ['--device', 'iPhone 15'] });
}

const results = {};
for (const item of args.arms.split(',')) {
  const [name, times] = item.split(':'), arm = ARMS[name];
  if (!arm) throw new Error(`unknown arm ${name}`);
  for (let round = 1; round <= Number(times ?? 1); round++) {
    const run = `${name}-${round}`, began = Date.now();
    try { results[run] = await arm.how(run, arm); } catch (error) { results[run] = { error: String(error?.stack ?? error).slice(0, 2000) }; }
    results[run].seconds = Math.round((Date.now() - began) / 1000);
    await writeFile(join(args.out, `${run}.json`), JSON.stringify(results[run], null, 1));
    await rm(join(args.scratch, run), { recursive: true, force: true, maxRetries: 20, retryDelay: 250 }).catch((error) => log.write('profile-left', { run, error: String(error) }));
    log.write('arm', { run, seconds: results[run].seconds, error: results[run].error });
  }
}
await writeFile(join(args.out, 'said.json'), JSON.stringify(said, null, 1));
await writeFile(join(args.out, 'served.json'), JSON.stringify({ reports, requests }, null, 1));
site.close();
await log.close();
process.exit(Object.values(results).some((result) => result.error) ? 1 : 0);
