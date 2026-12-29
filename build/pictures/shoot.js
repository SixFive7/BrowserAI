// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// Takes the ten pictures of BrowserAI's page that assets/page holds, light and dark, at twice
// their size. It is a function for browser_run_code_unsafe, given through its `filename`: a copy
// in the output folder of a hidden Chromium session, with the two constants below filled in.
async (page) => {
  const base = 'http://127.0.0.1:PORT/';   // where the files render.ps1 wrote are served
  const dir = 'OUT/';                      // an absolute folder for the pictures
  const cdp = await page.context().newCDPSession(page);
  const taken = [];

  // The protocol's own capture, because a screenshot tool gives one pixel for each CSS pixel.
  async function shot(name, clip) {
    const { data } = await cdp.send('Page.captureScreenshot', { format: 'png', clip: { ...clip, scale: 2 }, captureBeyondViewport: true });
    const download = page.waitForEvent('download');
    await page.evaluate((b64) => {
      const a = document.createElement('a');
      a.href = 'data:image/png;base64,' + b64;
      a.download = 'x.png';
      document.body.append(a);
      a.click();
      a.remove();
    }, data);
    await (await download).saveAs(dir + name + '.png');
    taken.push(name + ' ' + clip.width + 'x' + clip.height);
  }

  // No BrowserAI is behind these files. The page's WebSocket opens here and stays silent, because
  // the page says across its top that BrowserAI does not answer, three seconds after it failed.
  await page.routeWebSocket(/\/events\?/, () => {});

  for (const scheme of ['light', 'dark']) {
    await page.emulateMedia({ colorScheme: scheme, reducedMotion: 'reduce' });
    await page.setViewportSize({ width: 1240, height: 1300 });
    await page.goto(base + 'sessions.html', { waitUntil: 'domcontentloaded' });
    await page.waitForTimeout(700);

    const map = await page.evaluate(() => { const b = document.querySelector('.map').getBoundingClientRect(); return { x: b.x, y: b.y, w: b.width, h: b.height }; });
    await shot('map-' + scheme, { x: map.x - 8, y: Math.round(map.y) - 8, width: map.w + 16, height: Math.round(map.h) + 16 });

    // The session with a window on the screen, chosen, so that its panel is open.
    await page.click('[class~="node"][class~="w"]');
    await page.waitForTimeout(500);
    const bottom = await page.evaluate(() => Math.ceil(Math.max(document.querySelector('.map-layout').getBoundingClientRect().bottom, document.querySelector('.inspector').getBoundingClientRect().bottom)));
    await shot('conversations-' + scheme, { x: 0, y: 0, width: 1240, height: bottom + 24 });

    // Each picture ends under the card named here. `under` is less than the 16 pixels between two
    // cards where another card follows, so that no piece of that one is in the picture.
    for (const [file, name, width, last, under] of [['home', 'home', 1180, '#card-install', 24], ['setup', 'apps', 1040, '#client-claude-code', 12], ['storage', 'storage', 1040, '.card.spaced', 24]]) {
      await page.setViewportSize({ width, height: 1300 });
      await page.goto(base + file + '.html', { waitUntil: 'domcontentloaded' });
      await page.waitForTimeout(600);
      const end = await page.evaluate((card) => Math.ceil(document.querySelector(card).getBoundingClientRect().bottom), last);
      await shot(name + '-' + scheme, { x: 0, y: 0, width, height: end + under });
    }
  }

  return taken.join('\n');
}
