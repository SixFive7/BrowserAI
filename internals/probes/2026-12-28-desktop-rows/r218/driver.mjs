// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
// Row 218: a copy of the installed Firefox with a profile of its own, five in-page clicks on the probe's links.
// The clicks are made inside the page over WebDriver BiDi: nothing moves the mouse or presses a key.
// node driver.mjs <firefox.exe> <run folder> <page url> <pwsh.exe> <desk folder>
import { spawnSync } from 'node:child_process';
import { writeFileSync } from 'node:fs';
import path from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';
import puppeteer from 'puppeteer-core';
const [firefox, run, url, pwsh, desk] = process.argv.slice(2);
const steps = [];
const save = () => writeFileSync(path.join(run, 'steps.json'), JSON.stringify(steps, null, 2));
const ps = (what) => {
  const r = spawnSync(pwsh, ['-NoProfile', '-NonInteractive', '-File', path.join(desk, 'r218', 'window.ps1'), '-What', what, '-Firefox', firefox, '-Run', run], { encoding: 'utf8', timeout: 15000, windowsHide: true });
  try { return JSON.parse((r.stdout || '').trim()); } catch { return { raw: (r.stdout || '').trim(), err: (r.stderr || '').trim() }; }
};
const browser = await puppeteer.launch({
  browser: 'firefox', executablePath: firefox, headless: false, userDataDir: path.join(run, 'firefox-profile'), protocol: 'webDriverBiDi', args: ['--width=1100', '--height=800'], timeout: 45000,
  extraPrefsFirefox: {
    'network.protocol-handler.external.browserai-probe': true, 'network.protocol-handler.prompt-without-user-activation': false, 'network.protocol-handler.warn-external.browserai-probe': false,
    'browser.shell.checkDefaultBrowser': false, 'browser.aboutwelcome.enabled': false, 'browser.taskbar.lists.enabled': false, 'app.update.auto': false, 'app.update.service.enabled': false, 'datareporting.policy.dataSubmissionEnabled': false, 'toolkit.telemetry.enabled': false,
  },
});
try {
  steps.push({ version: await browser.version(), firefoxPid: browser.process()?.pid ?? 0 });
  const page = (await browser.pages())[0] ?? await browser.newPage();
  await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 25000 });
  for (const link of ['A', 'C', 'E', 'B', 'D']) {
    await page.waitForSelector('#' + link, { timeout: 10000 });
    const front = ps('front'); await sleep(300);
    const clickedAtUtc = new Date().toISOString();
    await page.evaluate((id) => document.getElementById(id).click(), link);
    await sleep(3800);
    const seen = ps('read-and-close'); await sleep(1000);
    steps.push({ link, clickedAtUtc, front, seen }); save();
  }
} catch (failure) { steps.push({ error: String(failure?.message ?? failure) }); }
save();
try { await browser.close(); } catch (e) { steps.push({ closing: String(e?.message ?? e) }); save(); }
