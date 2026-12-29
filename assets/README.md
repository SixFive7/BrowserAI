<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# The pictures

The icon and the pictures of the page, and how to make them again.

Everything here is our own work. The icon is drawn from plain shapes in SVG, with no lettering, no
picture of somebody else and no web font in it, and it resembles no mark of a browser maker,
Playwright, Anthropic, Windows or MCP.

| File | What it is |
|---|---|
| [`icon.svg`](icon.svg) | The icon, a globe with a reading eye. The others are made from it. |
| [`BrowserAI.ico`](BrowserAI.ico) | The icon of the program, the installer, the entry in Windows' list of apps and the Start Menu. It holds 16, 32 and 48 pixels as 32-bit bitmaps and 256 as a PNG. |
| [`icon-256.png`](icon-256.png), [`icon-128.png`](icon-128.png) | The icon as a picture. [The front page](../README.md) shows the small one. |
| [`social-preview.png`](social-preview.png) | 1280 by 640, what GitHub shows with a link to the repository. It is set by hand on GitHub, under Settings, Social preview. |
| [`page/`](page) | Ten pictures of BrowserAI's page, five views in light and dark. The front page and [the guide](../docs/guide/page.md) show them. |
| [`build/pictures`](../build/pictures) | What takes the pictures of the page. |

## When the icon changes

Render each size from `icon.svg` in a hidden Chromium at exactly that size, with a transparent
background. A picture that is made smaller from a larger one is blurred at 16 pixels. Then pack the
four sizes into `BrowserAI.ico`. `ReleaseScriptTests` holds the four sizes and their form. No test
compares the drawing in the `.ico` with the one in `icon.svg`, so look at both.

## When the page changes

Nothing notices that a picture is out of date. Take all ten again, light and dark together. The
tools write the page with a made-up state, so no name or path of a real PC gets into a picture.

1. Build `tests/BrowserAI.Tests`. Its output folder has the three libraries the next step needs.
2. Give `Render.cs` the version that the pictures ship with, and a value for whatever is new in
   `PageView`: a card whose value is not given is left out of the picture, and nothing says so.
3. `pwsh -File build/pictures/render.ps1 -Libraries <that folder> -Out <a folder in .work>`. When a
   method of the page has changed its arguments, this step fails, and `Render.cs` has to follow. The
   page counts down from the moment this step ran, so do it once more right before step 5: after ten
   minutes every hidden browser *closes in 0:00*.
4. Serve that folder on `127.0.0.1`: `uv run --no-project python -m http.server <port> --bind 127.0.0.1`.
5. Open a hidden BrowserAI session. Copy `shoot.js` into its `output` folder, fill in the port and a
   folder for the pictures, and run it with `browser_run_code_unsafe` and its `filename`. That tool is
   refused until *Let agents run their own code on this PC* is on, on BrowserAI's page under *Your AI
   apps*.
6. `uv run --no-project --with pillow --with imagequant python build/pictures/palette.py <pictures> assets/page`
   brings them down to 256 colours, about a third of the size.
7. Look at all ten. `shoot.js` names the card that each picture ends under. A card that has to be in
   the picture and stands below that one is not in it.
