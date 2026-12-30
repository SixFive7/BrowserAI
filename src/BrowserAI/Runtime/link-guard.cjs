// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

'use strict';

// Node loads this file before Playwright's server. LinkGuard.cs writes it to the disk.
//
// It has Windows refuse, to this process and to all that it starts, every link that was made without administrator
// rights. Playwright looks where a file name leads and writes to that name afterwards. An agent whose app keeps its
// commands in the project folder could put a link in between, and the file would land where that agent may not write.
//
// On a Windows that does not know this, a session opens without it. The line on stderr begins with a word that makes it a
// warning in the session's log.

try {
  const { dlopen } = require('node:ffi');
  const { functions, lib } = dlopen('kernel32.dll', { SetProcessMitigationPolicy: { arguments: ['int32', 'buffer', 'uint64'], return: 'int32' } });

  // 16 is ProcessRedirectionTrustPolicy, and the first bit of its flags EnforceRedirectionTrust.
  const taken = functions.SetProcessMitigationPolicy(16, Buffer.from([1, 0, 0, 0]), 4n);

  lib.close();

  if (taken === 0) throw new Error('Windows did not take the policy.');
} catch (failure) {
  process.stderr.write(`error: Windows does not refuse links in this session's folders, so an agent that may run commands can have a file written elsewhere through one. ${failure.message}\n`);
}
