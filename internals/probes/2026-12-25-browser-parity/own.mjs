// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// Serves the page of site.mjs for a browser somebody opens themselves, and starts no browser. It shows
// no window and reads nothing but what the page posts to it.
//
//   node own.mjs --out <new folder> [--port 47825] [--browsers 2] [--hours 12]
//
// Whoever is at the machine opens http://localhost:<port>/ in one browser after the other, one at a
// time, and leaves the tab in front until it says Done, which takes under a minute. What the page
// stored is taken out again; its own few addresses stay in that browser's history. Each browser's
// reading is written to <out>\own-<family>-<n>.json; the server ends when that many browsers are done,
// or after the hours are over. What it writes describes a person's own browser: it stays in the folder,
// and compare.py --counts-only turns it into same or different per channel.

import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { parseArgs, required } from '../2026-10-13-restore-stall/lib.mjs';
import { startSite } from './site.mjs';

const args = required(parseArgs(process.argv.slice(2)), 'out');
await mkdir(args.out, { recursive: true });
const wanted = Number(args.browsers ?? 2);
const until = Date.now() + (Number(args.hours ?? 12) * 3600000);
const counts = new Map();
const site = await startSite({ port: Number(args.port ?? 47825), own: true });
console.log(`open http://localhost:${site.ports.http}/ in each browser, one after the other`);
const written = new Set(), heard = new Map();
while (written.size < wanted && Date.now() < until) {
  await new Promise((resolve) => setTimeout(resolve, 500));
  for (const [run, entry] of site.runs) {
    // A page that stopped half way is written too, once it has sent nothing for 45 s: the browser is somebody's
    // own and is not opened again for it. What it did not read is missing from the file, and compare.py says so.
    const groups = Object.keys(entry.groups).length;
    if (heard.get(run)?.groups !== groups) heard.set(run, { groups, at: Date.now() });
    const whole = entry.groups.done !== undefined;
    if (written.has(run) || (!whole && (groups < 5 || Date.now() - heard.get(run).at < 45000))) continue;
    const agent = entry.groups.identity?.userAgent ?? '';
    const family = /Firefox\//.test(agent) ? 'firefox' : /Edg\//.test(agent) ? 'edge' : /Chrome\//.test(agent) ? 'chrome' : 'other';
    const round = (counts.get(family) ?? 0) + 1;
    counts.set(family, round);
    written.add(run);
    const { waiting: _, ...record } = entry;
    await writeFile(join(args.out, `own-${family}-${round}.json`), JSON.stringify({ arm: `own-${family}`, round, how: 'opened by a person', whole, ...record }, null, 1));
    console.log(`read: ${family}, ${Object.keys(entry.groups).length} groups${whole ? '' : ', NOT WHOLE'}`);
  }
}
await new Promise((resolve) => setTimeout(resolve, 1500));
site.close();
process.exit(written.size >= wanted ? 0 : 1);
