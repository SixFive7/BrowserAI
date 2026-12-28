<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 -- the pictures of BrowserAI's own page that the documentation shows

Takes the ten pictures under [`assets/page/`](../../../assets/README.md#the-pictures-of-browserais-page), which
the front page and the guide show. It measures nothing. It is here because a picture goes out of date with
the page, and taking it again by hand on a real install would put real names and paths in public.

## What is here

| File | What it does |
|---|---|
| `Render.cs` | The made-up state, and the call of `PageContent.Document` for each page. Every name, path and number a picture shows is in this file |
| `render.ps1` | Compiles it against the built BrowserAI and writes the pages, with the product's stylesheet and script |
| `shoot.js` | Takes the pictures in a hidden Chromium, light and dark, at twice their size |
| `palette.py` | Reduces them to 256 colours, for a page that loads fast |

## Take them again

1. Build `src/BrowserAI.App`. Its output folder has the three libraries.
2. `pwsh -File render.ps1 -Libraries <that folder> -Out <scratch>`
3. Serve the scratch folder on `127.0.0.1`, for example with `uv run --no-project python -m http.server <port> --bind 127.0.0.1`.
4. Make a hidden BrowserAI session. Put a copy of `shoot.js` in its `output` folder with the port and a
   folder for the pictures filled in, and run it with `browser_run_code_unsafe` and `filename`.
5. `uv run --no-project --with pillow --with imagequant python palette.py <pictures> <repository>/assets/page`
6. Look at all ten. A composer that changed its arguments fails in step 2, and a page that grew is cut
   off by the heights in `shoot.js`.

**What it does not show**: the page with an update waiting, with an app that is not set up, or with an
error. [The design set of 2026-10-11](../../design/dashboard-2026-10-11/README.md) has those as they were
that day.
