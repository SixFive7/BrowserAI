<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# Phones and tablets

This page shows how to let an AI agent see a website as a phone or a tablet does.

## Ask for a device

> Open our test site as an iPhone 15 and take a screenshot of the menu.

The agent opens the session with the setting `device`. Websites then get that device's screen size, its sharpness, touch in place of a mouse, and its browser name. A screenshot is as large as the page is on that device, without the bars of the phone's own browser.

The names are Playwright's own, such as `iPhone 15`, `iPhone SE`, `Pixel 7`, `Galaxy S24` and `iPad Mini`. [Every name](../reference/devices.md) stands on a page of its own.

Put `landscape` behind a name to turn the device on its side: `Pixel 7 landscape`. A name that Playwright does not have is refused, and the answer gives the five nearest.

## It is not a real phone

The browser is still the session's own Chromium or Firefox. **An iPhone here is not Safari**, so a page that works in it can still fail on a real iPhone. It is good for looking at the layout, the menu and what a site sends to a phone. For a fault that only Safari has, you need a Mac or an iPhone. Chromium comes closer than Firefox, which reports a touch screen with zero touch points.

## Change it later

A session can become a phone and an ordinary browser again. The agent resumes it with another `device`, or with none, and its tabs come back each time. In Chromium the first time it is resumed as a phone takes some seconds longer.

A device brings its own page size, so the agent cannot set `viewport` beside it.

## Without a device

An ordinary session has a page of 1920 by 1080. The agent can choose another size, from 200 to 4096 on each side, with `viewport`. That is enough to see how a page folds at a width. It does not turn on touch and does not change the browser's name.

---

Previous: [How it works](how-it-works.md) | Next: [Calls that take long](slow-calls.md) | [All pages](../README.md)
