// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

'use strict';

// Node loads this file before Playwright's installer, and before the process of its own that the installer
// downloads in, which inherits the argument. InstallerGuard.cs writes it to the disk.
//
// It holds that a browser comes from the sites that Playwright names. Playwright compares the length of a download
// and nothing else, and it takes what a proxy says for what the site says: a redirect, also to an address without
// encryption, or a whole download. Windows can find a proxy on the network by itself. So without this, whoever runs
// the network could give BrowserAI a program to start.
//
// And it holds that no session is deleted. Playwright deletes the browser's folder just before it unpacks one there,
// and after each download that failed, which can be long after BrowserAI looked for a session in it.

const { promises } = require('node:fs');
const http = require('node:http');
const http2 = require('node:http2');
const https = require('node:https');
const { syncBuiltinESMExports } = require('node:module');
const { TLSSocket } = require('node:tls');

// The sites that Playwright downloads from. InstallerGuardTests compares them with the Playwright in the payload.
const sites = ['cdn.playwright.dev', 'playwright.download.prss.microsoft.com'];

// Where one of them sent the installer. Chromium's is on a site where anybody can have a folder, so an address counts
// here and not its site.
const sentTo = new Set();

const refusal = reason => new Error(`BrowserAI refused this download: ${reason}`);

const refuse = () => {
  throw refusal('it asked for something in a way that is not checked.');
};

// Why an answer does not count, or null when it does.
const whyNot = (answer, asked) => {
  // Only what came through the encrypted connection is the site's. Node has compared the certificate with the name.
  if (!(answer.socket instanceof TLSSocket && answer.socket.authorized)) {
    return `the proxy did not connect to ${asked.host} and answered by itself, with code ${answer.statusCode}.`;
  }

  if (answer.statusCode >= 300 && answer.statusCode < 400 && answer.headers.location) {
    const next = new URL(answer.headers.location, asked);

    if (next.protocol !== 'https:') {
      return `${asked.host} sent it to an address without encryption.`;
    }

    sentTo.add(next.href);
  }

  return null;
};

const request = https.request;

https.request = (address, options, answered) => {
  const asked = new URL(address);

  if (asked.protocol !== 'https:' || !(sites.includes(asked.host) || sentTo.has(asked.href))) {
    throw refusal(`${asked.origin} is not a site that Playwright downloads from.`);
  }

  const asking = request(asked, options, answer => {
    const reason = whyNot(answer, asked);

    if (reason === null) {
      answered(answer);
      return;
    }

    asking.destroy();
    asking.emit('error', refusal(reason));
  });

  return asking;
};

// Every other way to ask. Playwright's installer uses none of them.
http.request = http.get = https.get = http2.connect = globalThis.fetch = refuse;

const remove = promises.rm;

// The whole folder stays, and Playwright then unpacks around the session: it goes on after a delete that failed. A
// folder that cannot be looked through counts as one with a session.
promises.rm = async (folder, options) => {
  const found = await promises.readdir(folder, { recursive: true, withFileTypes: true }).catch(failure => {
    if (failure.code === 'ENOENT') return [];
    throw failure;
  });

  if (found.some(entry => entry.name.toLowerCase().startsWith('browserai.'))) {
    throw new Error(`BrowserAI kept '${folder}': there is a session in it.`);
  }

  return remove(folder, options);
};

syncBuiltinESMExports();
