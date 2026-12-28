// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// Reads one browser per arm with site.mjs and collect.js, one browser at a time. Three ways to start one:
//
//   plain     the program itself with a new, empty profile and the page's address, and nothing driving
//             it: the way a person starts a browser. The switches it is given are in PLAIN below
//   product   a session of the published BrowserAI, with a window or without, over its own relay and
//             background on a pipe and a data root of this rig's
//   child     the payload's own @playwright/mcp with the configuration BrowserAI wrote for a product
//             arm, changed in one named place: how one switch is separated from the rest
//
// Every arm reads the page in full, reads what a second, unselected tab measures, and then closes the
// browser, starts it again on the same profile and reads what was kept. run.py starts this inside a job.

import { spawn } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { createWriteStream } from 'node:fs';
import { copyFile, mkdir, readdir, readFile, rm, writeFile } from 'node:fs/promises';
import { dirname, join } from 'node:path';
import { EventLog, McpClient, askBackgroundToStop, delay, parseArgs, required } from '../2026-10-13-restore-stall/lib.mjs';
import { startSite } from './site.mjs';

const args = required(parseArgs(process.argv.slice(2)), 'exe', 'data-root', 'scratch', 'out', 'arms', 'census');
const payload = join(dirname(args.exe), 'payload');
const log = new EventLog(join(args.out, 'events.jsonl'));
const pins = Object.fromEntries(JSON.parse(await readFile(join(payload, 'mcp', 'node_modules', 'playwright-core', 'browsers.json'), 'utf8')).browsers.map((pin) => [pin.name, pin]));
const browsers = join(args['data-root'], 'browsers');
const PROGRAMS = {
  chromium: join(browsers, `chromium-${pins.chromium.revision}`, 'chrome-win64', 'chrome.exe'),
  firefox: join(browsers, `firefox-${pins.firefox.revision}`, 'firefox', 'firefox.exe'),
  'firefox-installed': args['firefox-copy'] ? join(args['firefox-copy'], 'firefox.exe') : null,
};
const site = await startSite();
log.write('versions', { node: process.version, chromium: `${pins.chromium.revision} ${pins.chromium.browserVersion}`, firefox: `${pins.firefox.revision} ${pins.firefox.browserVersion}`, ports: site.ports });

// What the plain start is given and why. Anything added here is a difference between the control and a
// person's browser, so it is a short list: the profile has to be new and not the person's own, and
// Firefox has to be told not to hand the address to a Firefox that is running. A Chrome for Testing that
// was never started before opens a welcome window and loads no page until somebody closes it, so the plain
// arms get the empty file 'First Run' it leaves behind once it was closed, and no switch. With that file
// it still loads nothing the first time a profile is started, and loads the page the next time, so a plain
// start that asks for nothing within 15 s is closed and made again on the same profile, and the arm says
// how many starts it took.
const PLAIN = {
  chromium: (profile, addresses, more) => [`--user-data-dir=${profile}`, ...more, ...addresses],
  firefox: (profile, addresses, more) => ['-no-remote', '-profile', profile, ...more, ...addresses],
};
PLAIN['firefox-installed'] = PLAIN.firefox;

const ARMS = {
  'chromium-plain': { how: 'plain', family: 'chromium' },
  'chromium-plain-h2': { how: 'plain', family: 'chromium', acceptCertificate: true },
  'chromium-plain-no-trials': { how: 'plain', family: 'chromium', more: ['--disable-field-trial-config'] },
  'chromium-plain-automation': { how: 'plain', family: 'chromium', more: ['--enable-automation'] },
  'chromium-window': { how: 'product', family: 'chromium', headed: true },
  'chromium-hidden': { how: 'product', family: 'chromium', headed: false },
  'firefox-plain': { how: 'plain', family: 'firefox', acceptCertificate: true },
  'firefox-installed': { how: 'plain', family: 'firefox-installed', acceptCertificate: true },
  'firefox-window': { how: 'product', family: 'firefox', headed: true },
  'firefox-hidden': { how: 'product', family: 'firefox', headed: false },
  'chromium-window-child': { how: 'child', of: 'chromium-window', change: 'nothing' },
  'chromium-window-h2': { how: 'child', of: 'chromium-window', change: 'with the certificate accepted' },
  'chromium-window-no-automation': { how: 'child', of: 'chromium-window', change: 'without --enable-automation' },
  'chromium-window-no-context': { how: 'child', of: 'chromium-window', change: "without BrowserAI's context options" },
  // Twenty tabs of one session, each read for its language the moment it loads and again a little later.
  'chromium-window-tabs': { how: 'tabs', family: 'chromium', headed: true },
  'firefox-window-tabs': { how: 'tabs', family: 'firefox', headed: true },
  // One session closed and resumed again and again, with a language and a zone of its own: what the page of the
  // tab the browser brings back reads in its first script, and a second later. The second arm of Chromium adds
  // the browser's own switches for its language.
  'chromium-window-resumes': { how: 'resumes', family: 'chromium', headed: true, times: 15 },
  'chromium-window-resumes-lang': { how: 'restarts', of: 'chromium-window-resumes', change: 'with --accept-lang and --lang', times: 15 },
  // The same with a page the browser may not keep, so that a tab brought back asks the server for it, and once more
  // with --accept-lang alone.
  'chromium-window-resumes-asked': { how: 'resumes', family: 'chromium', headed: true, times: 15, more: '&fresh=1' },
  'chromium-window-resumes-accept': { how: 'restarts', of: 'chromium-window-resumes-asked', change: 'with --accept-lang', times: 15, more: '&fresh=1' },
  'firefox-window-resumes': { how: 'resumes', family: 'firefox', headed: true, times: 8 },
  'firefox-window-h2': { how: 'child', of: 'firefox-window', change: 'with the certificate accepted' },
};

const environment = { ...process.env, PWTEST_SERVER_REGISTRY: join(args.scratch, 'pw-registry'), CLAUDE_CONFIG_DIR: join(args.scratch, 'client', 'claude'), CODEX_HOME: join(args.scratch, 'client', 'codex') };
await mkdir(environment.CLAUDE_CONFIG_DIR, { recursive: true });
await mkdir(environment.CODEX_HOME, { recursive: true });

const FULL_MS = 90000;
// A plain Chromium may count its page as hidden for as long as it is open, on the desktop nobody sees at
// least. It then gives the page's timers a hundredth of the processor once the page is ten seconds old
// (page_scheduler_impl.cc), and what takes ten seconds in a page that is shown takes minutes. A session is
// spared that by the switches Playwright starts it with.
const PLAIN_MS = 240000;
const FULL = ['done', 'background'];

const alive = (pid) => { try { process.kill(pid, 0); return true; } catch { return false; } };
async function started(profile, program) {
  const wanted = profile.toLowerCase(), image = program.toLowerCase();
  return (await readFile(args.census, 'utf8').catch(() => '')).split('\n').filter(Boolean).map((line) => JSON.parse(line))
    .filter((entry) => (entry.exe ?? '').toLowerCase() === image && (entry.cmd ?? '').toLowerCase().includes(wanted) && !/--type=|-contentproc/.test(entry.cmd));
}

// Asks a plainly started browser's own windows to close, the way its X button does: taskkill without /F
// posts WM_CLOSE to the windows of the pid it is given, on the desktop this process is on.
async function closePlain(profile, program) {
  for (let attempt = 0; attempt < 20; attempt++) {
    const running = (await started(profile, program)).filter((entry) => alive(entry.pid));
    if (running.length === 0) return attempt;
    if (attempt % 5 === 0) for (const entry of running) await new Promise((resolve) => spawn('taskkill.exe', ['/PID', String(entry.pid)], { windowsHide: true, stdio: 'ignore' }).once('close', resolve));
    await delay(500);
  }
  return 'still running, left to the job';
}

// How a browser is told to accept the certificate site.mjs made for this run: a switch in Chromium, and
// in Firefox the file it keeps such a decision in. Returns the switches to add.
async function acceptCertificate(family, profile) {
  if (family === 'chromium') return [`--ignore-certificate-errors-spki-list=${site.certificate.spkiHash}`];
  await writeFile(join(profile, 'cert_override.txt'), `# PSM Certificate Override Settings file\n# This is a generated file!  Do not edit.\nlocalhost:${site.ports.h2}:\tOID.2.16.840.1.101.3.4.2.1\t${site.certificate.fingerprint}\t\n`);
  return [];
}

async function plain(name, arm, run) {
  const root = join(args.scratch, 'profiles', run), profile = join(root, 'profile'), program = PROGRAMS[arm.family];
  await mkdir(profile, { recursive: true });
  const more = [...(arm.more ?? [])];
  if (arm.family === 'chromium') await writeFile(join(profile, 'First Run'), '');
  if (arm.acceptCertificate) more.push(...await acceptCertificate(arm.family, profile));
  const start = (addresses) => { const list = PLAIN[arm.family](profile, addresses, more); log.write('start', { name, run, program, args: list }); return spawn(program, list, { env: process.env, stdio: 'ignore', windowsHide: false }); };
  let starts = 0;
  for (; starts < 5 && site.of(run).requests.length === 0;) {
    if (starts > 0) { await closePlain(profile, program); await delay(1000); }
    starts++;
    start([site.address(run), site.background(run)]);
    for (let waited = 0; waited < 15000 && site.of(run).requests.length === 0; waited += 250) await delay(250);
  }
  const full = site.of(run).requests.length > 0 && await site.wait(run, FULL, PLAIN_MS);
  const closed = await closePlain(profile, program);
  await delay(1000);
  start([site.address(`${run}-again`, '&only=identity,storage')]);
  const again = await site.wait(`${run}-again`, ['done'], 40000);
  const closedAgain = await closePlain(profile, program);
  return { full, again, starts, page: site.of(run).groups.metrics?.visibility ?? 'not read', closed, closedAgain };
}

// BrowserAI's own two processes, started once for all product arms and only when one is asked for.
let bai = null;
async function browserAi() {
  if (bai) return bai;
  const pipe = `\\\\.\\pipe\\BrowserAI-Background-parity-${process.pid}-${randomBytes(6).toString('hex')}`;
  const errors = createWriteStream(join(args.out, 'background.stderr.txt'));
  const background = spawn(args.exe, ['--background', '--pipe', pipe, '--data-root', args['data-root']], { cwd: args['data-root'], env: environment, stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true });
  background.stderr.pipe(errors);
  const ended = new Promise((resolve) => background.once('close', resolve));
  const relay = new McpClient(args.exe, ['--mcp', '--pipe', pipe, '--data-root', args['data-root']], { cwd: args.scratch, env: environment, stderrPath: join(args.out, 'relay.stderr.txt'), log, label: 'relay' });
  const opened = await relay.handshake('2025-11-25', 'parity-rig');
  log.write('browserai', { background: background.pid, relay: relay.pid, server: opened.server });
  const call = async (tool, input) => { const answer = await relay.call(tool, input, 240000); if (answer.isError) throw new Error(`${tool}: ${answer.text.slice(0, 600)}`); return answer; };
  for (let attempt = 0; attempt < 12; attempt++) { try { await call('browserai_list', { directory: args.scratch }); break; } catch { await delay(2000); } }
  bai = { call, background, end: async () => { await relay.end(20000); const asked = await askBackgroundToStop(pipe); return { asked: asked.answered, exit: await Promise.race([ended, delay(60000).then(() => 'still running')]) }; } };
  return bai;
}

const configs = new Map();
async function keepConfig(name, profile) {
  const instances = join(args['data-root'], 'instances');
  for (const folder of await readdir(instances).catch(() => [])) for (const file of await readdir(join(instances, folder)).catch(() => [])) {
    if (!/^playwright-mcp-.*\.json$/.test(file)) continue;
    const config = JSON.parse(await readFile(join(instances, folder, file), 'utf8'));
    if (config.browser.userDataDir.replace(/^\\\\\?\\/, '').toLowerCase() !== profile.toLowerCase()) continue;
    configs.set(name, config);
    await copyFile(join(instances, folder, file), join(args.out, `config-${name}.json`));
  }
}

async function product(name, arm, run) {
  const { call } = await browserAi();
  const directory = join(args.scratch, 'sessions', run);
  await mkdir(dirname(directory), { recursive: true });
  const settings = { headed: arm.headed, transcript: false, captureNetwork: false, idleMinutes: 10, debug: false };
  await call('browserai_init', { directory, purpose: 'browser parity rig, a local page only', browser: arm.family, ...settings });
  try {
    await call('browser_navigate', { session: directory, url: site.background(run), why: 'the tab that is left unselected' });
    await keepConfig(name, join(directory, 'profile'));
    await call('browser_tabs', { session: directory, action: 'new', url: site.address(run), why: 'the page that reads the browser' });
    const full = await site.wait(run, FULL, FULL_MS);
    await call('browserai_close', { session: directory, why: 'closing before the second visit' });
    await call('browserai_resume', { directory, why: 'the second visit on the same profile', ...settings });
    await call('browser_navigate', { session: directory, url: site.address(`${run}-again`, '&only=identity,storage'), why: 'reading what the profile kept' });
    const again = await site.wait(`${run}-again`, ['done'], 40000);
    return { full, again };
  } finally { await call('browserai_destroy', { directory, why: 'the arm is read' }).catch((error) => log.write('destroy-failed', { run, error: String(error) })); }
}

// The page's language and time zone in twenty new tabs, every other one reached by way of another host.
async function tabs(name, arm, run) {
  const { call } = await browserAi();
  const directory = join(args.scratch, 'sessions', run), read = [];
  await mkdir(dirname(directory), { recursive: true });
  await call('browserai_init', { directory, purpose: 'browser parity rig, a local page only', browser: arm.family, headed: arm.headed, transcript: false, captureNetwork: false, idleMinutes: 10, debug: false });
  try {
    await call('browser_navigate', { session: directory, url: site.direct(`${run}-0`, '&only=identity,later'), why: 'the first tab' });
    for (let index = 0; index <= 20; index++) {
      const tab = `${run}-${index}`, direct = index % 2 === 0;
      if (index > 0) await call('browser_tabs', { session: directory, action: 'new', url: (direct ? site.direct : site.address)(tab, '&only=identity,later'), why: 'one more tab' });
      const done = await site.wait(tab, ['done'], 15000), { identity = {}, later } = site.of(tab).groups;
      const pick = ({ language, languages, locale, timezone }) => ({ language, languages, locale, timezone });
      read.push({ index, direct, done, header: site.of(tab).requests.find((request) => request.path === '/')?.values['accept-language'], atOnce: pick(identity), later });
      if (index > 0) await call('browser_tabs', { session: directory, action: 'close', why: 'the tab is read' });
    }
    return { full: read.every((entry) => entry.done), tabs: read };
  } finally { await call('browserai_destroy', { directory, why: 'the arm is read' }).catch((error) => log.write('destroy-failed', { run, error: String(error) })); }
}

const FAR = { locale: 'ja-JP', timezone: 'Asia/Tokyo' };
const resumed = (run) => { const { groups, restored, requests } = site.of(run); return { asked: requests.filter((request) => request.path === '/').map((request) => request.values['accept-language']), first: { atStart: groups.atStart, later: groups.later }, restored: restored.map((page) => ({ atStart: page.groups.atStart, later: page.groups.later, times: page.times })) }; };
async function resumes(name, arm, run) {
  const { call } = await browserAi();
  const directory = join(args.scratch, 'sessions', run);
  await mkdir(dirname(directory), { recursive: true });
  const settings = { headed: arm.headed, transcript: false, captureNetwork: false, idleMinutes: 10, debug: false, ...FAR };
  await call('browserai_init', { directory, purpose: 'browser parity rig, a local page only', browser: arm.family, ...settings });
  try {
    await call('browser_navigate', { session: directory, url: site.direct(run, `&only=identity,later${arm.more ?? ''}`), why: 'the page the resumes bring back' });
    await keepConfig(name, join(directory, 'profile'));
    let full = await site.wait(run, ['done'], 15000);
    for (let time = 1; time <= arm.times; time++) {
      await call('browserai_close', { session: directory, why: 'closing before the next resume' });
      await call('browserai_resume', { directory, why: 'the tab comes back', ...settings });
      await call('browser_tabs', { session: directory, action: 'list', why: 'the browser is up' });
      full = await site.wait(run, [], 15000, time) && full;
    }
    return { full, ...resumed(run) };
  } finally { await call('browserai_destroy', { directory, why: 'the arm is read' }).catch((error) => log.write('destroy-failed', { run, error: String(error) })); }
}

async function restarts(name, arm, run) {
  const { config, start } = await childOf(name, arm, run);
  if (arm.change === 'with --accept-lang and --lang') config.browser.launchOptions.args.push(`--accept-lang=${FAR.locale}`, `--lang=${FAR.locale}`);
  if (arm.change === 'with --accept-lang') config.browser.launchOptions.args.push(`--accept-lang=${FAR.locale}`);
  let full = true;
  for (let time = 0; time <= arm.times; time++) {
    const client = await start();
    await client.call(...(time === 0 ? ['browser_navigate', { url: site.direct(run, `&only=identity,later${arm.more ?? ''}`) }] : ['browser_tabs', { action: 'list' }]), 120000);
    full = await site.wait(run, ['done'], 15000, time) && full;
    await client.call('browser_close', {}, 60000);
    await client.end(15000);
  }
  return { full, ...resumed(run) };
}

// The payload's own child on a new profile, with the configuration BrowserAI wrote for another arm.
async function childOf(name, arm, run) {
  const source = configs.get(arm.of) ?? JSON.parse(await readFile(join(args.configs ?? args.out, `config-${arm.of}.json`), 'utf8'));
  const config = structuredClone(source), root = join(args.scratch, 'profiles', run);
  await mkdir(join(root, 'output'), { recursive: true });
  Object.assign(config.browser, { userDataDir: join(root, 'profile') });
  config.browser.launchOptions.downloadsPath = config.outputDir = join(root, 'output');
  if (arm.change === 'without --enable-automation') {
    const before = config.browser.launchOptions.args.length;
    config.browser.launchOptions.args = config.browser.launchOptions.args.filter((argument) => argument !== '--enable-automation');
    if (config.browser.launchOptions.args.length !== before - 1) throw new Error('the switch to take out was not there once');
  }
  if (arm.change === 'with the certificate accepted') {
    await mkdir(join(root, 'profile'), { recursive: true });
    (config.browser.launchOptions.args ??= []).push(...await acceptCertificate(config.browser.browserName, join(root, 'profile')));
  }
  if (arm.change === "without BrowserAI's context options") delete config.browser.contextOptions;
  const start = async () => {
    await writeFile(join(root, 'config.json'), JSON.stringify(config));
    const client = new McpClient(join(payload, 'node', 'node.exe'), [join(payload, 'mcp', 'node_modules', '@playwright', 'mcp', 'cli.js'), '--config', join(root, 'config.json'), '--sandbox'], { cwd: root, stderrPath: join(args.out, `${run}.stderr.txt`), log, label: name, env: { ...environment, PLAYWRIGHT_BROWSERS_PATH: browsers, PLAYWRIGHT_SKIP_BROWSER_GC: '1', PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD: '1' } });
    await client.handshake('2025-11-25', 'parity-rig');
    return client;
  };
  return { config, start };
}

async function child(name, arm, run) {
  const client = await (await childOf(name, arm, run)).start();
  await client.call('browser_navigate', { url: site.background(run) }, 120000);
  await client.call('browser_tabs', { action: 'new', url: site.address(run) }, 120000);
  const full = await site.wait(run, FULL, FULL_MS);
  await client.call('browser_close', {}, 60000);
  await client.end(15000);
  return { full, again: null };
}

const summary = [];
for (const item of args.arms.split(',')) {
  const [name, times] = item.split(':');
  const arm = ARMS[name];
  if (!arm) throw new Error(`unknown arm ${name}`);
  for (let round = 1; round <= Number(times ?? 1); round++) {
    const run = `${name}-${round}`, began = Date.now();
    let outcome;
    try { outcome = await { plain, product, tabs, child, resumes, restarts }[arm.how](name, arm, run); } catch (error) { outcome = { error: String(error?.stack ?? error).slice(0, 1200) }; }
    // A profile is made again by the next run; what it was read for is in the run's own file.
    await rm(join(args.scratch, 'profiles', run), { recursive: true, force: true, maxRetries: 20, retryDelay: 250 }).catch((error) => log.write('profile-left', { run, error: String(error) }));
    outcome.seconds = Math.round((Date.now() - began) / 1000);
    const { waiting: _, ...record } = site.of(run);
    const { waiting: __, ...again } = site.of(`${run}-again`);
    await writeFile(join(args.out, `${run}.json`), JSON.stringify({ arm: name, round, ...arm, outcome, ...record, again }, null, 1));
    summary.push({ run, ...outcome });
    log.write('arm', { run, ...outcome });
  }
}
const ended = bai ? await bai.end() : null;
await writeFile(join(args.out, 'summary.json'), JSON.stringify({ summary, browserAi: ended }, null, 1));
site.close();
await log.close();
process.exit(summary.every((entry) => entry.full && !entry.error) ? 0 : 1);
