// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// Writes the four upstream snapshots from the assembled payload into a folder
// the caller names. It compares nothing: Update-UpstreamSnapshots.ps1 does that.
//
// Run it with the payload's own node.exe, so that `resolvedFrom.node` is the
// version that ships and not whatever node is on PATH; the script checks it.

import { spawn } from 'node:child_process';
import { mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join, resolve } from 'node:path';

const require = createRequire(import.meta.url);

// ---------------------------------------------------------------------------
// Arguments
// ---------------------------------------------------------------------------

function argument(name) {
  const index = process.argv.indexOf(`--${name}`);
  if (index < 0 || index + 1 >= process.argv.length) {
    throw new Error(`Missing required argument --${name}.`);
  }
  return resolve(process.argv[index + 1]);
}

const payloadRoot = argument('payload');
const outputRoot = argument('out');
const scratchRoot = argument('scratch');

const nodeExe = join(payloadRoot, 'node', 'node.exe');
const mcpRoot = join(payloadRoot, 'mcp');
const modules = join(mcpRoot, 'node_modules');
const cli = join(modules, '@playwright', 'mcp', 'cli.js');
const configTypes = join(modules, '@playwright', 'mcp', 'config.d.ts');
const browsersJson = join(modules, 'playwright-core', 'browsers.json');
const coreBundle = join(modules, 'playwright-core', 'lib', 'coreBundle.js');

// Another node would record the payload's version while measuring a different
// one.
if (process.execPath.toLowerCase() !== nodeExe.toLowerCase()) {
  throw new Error(
    `This script must run under the payload's own node.exe.\n` +
    `  running under: ${process.execPath}\n` +
    `  payload node : ${nodeExe}`);
}

// ---------------------------------------------------------------------------
// The child's environment
// ---------------------------------------------------------------------------

// Every PLAYWRIGHT_MCP_* variable is a setting of the child, and
// PLAYWRIGHT_MCP_CAPS alone changes its tool list. The snapshot may not depend
// on the shell of whoever builds, so they are removed, and the names are logged.
const childEnvironment = {};
const stripped = [];
for (const [name, value] of Object.entries(process.env)) {
  if (/^(PLAYWRIGHT|DEBUG|NODE_OPTIONS|NODE_PATH)/i.test(name)) {
    stripped.push(name);
    continue;
  }
  childEnvironment[name] = value;
}
if (stripped.length > 0) {
  console.error(`Stripped from the child environment: ${stripped.sort().join(', ')}`);
}

// ---------------------------------------------------------------------------
// One MCP session over stdio, hand-rolled
// ---------------------------------------------------------------------------

/**
 * Spawns cli.js, performs the handshake, asks for tools/list, and closes stdin.
 * The session is written by hand: one that went through BrowserAI's own code
 * would record only what that code accepts.
 */
function session(label, config, protocolVersion) {
  return new Promise((succeed, fail) => {
    const directory = join(scratchRoot, label);
    mkdirSync(directory, { recursive: true });
    const configPath = join(directory, 'config.json');
    writeFileSync(configPath, JSON.stringify(config, null, 2), 'utf8');

    const child = spawn(nodeExe, [cli, '--config', configPath], {
      cwd: directory,
      env: childEnvironment,
      stdio: ['pipe', 'pipe', 'pipe'],
      windowsHide: true,
    });

    const responses = new Map();
    let pending = '';
    let stderr = '';
    let settled = false;

    // A child that holds the pipe open makes the build hang past its own
        // timeout, so nothing here may outlive the script.
    const guard = setTimeout(() => {
      child.kill();
      finish(new Error(`${label}: no tools/list within 60s. stderr: ${stderr}`));
    }, 60_000);

    function finish(error, value) {
      if (settled) {
        return;
      }
      settled = true;
      clearTimeout(guard);
      if (error) {
        fail(error);
      } else {
        succeed(value);
      }
    }

    const send = (message) => child.stdin.write(`${JSON.stringify(message)}\n`);

    child.stdout.setEncoding('utf8');
    child.stderr.setEncoding('utf8');
    child.stderr.on('data', (chunk) => (stderr += chunk));
    child.on('error', (error) => finish(error));

    child.stdout.on('data', (chunk) => {
      pending += chunk;
      for (let end = pending.indexOf('\n'); end >= 0; end = pending.indexOf('\n')) {
        const line = pending.slice(0, end).trim();
        pending = pending.slice(end + 1);
        if (line.length === 0) {
          continue;
        }

        const message = JSON.parse(line);
        if (message.error) {
          child.kill();
          finish(new Error(`${label}: ${JSON.stringify(message.error)}`));
          return;
        }
        if (message.id === undefined) {
          continue;
        }

        responses.set(message.id, message.result);
        if (message.id === 1) {
          send({ jsonrpc: '2.0', method: 'notifications/initialized' });
          send({ jsonrpc: '2.0', id: 2, method: 'tools/list', params: {} });
        } else if (message.id === 2) {
          // The child ends by itself when its stdin closes.
          child.stdin.end();
        }
      }
    });

    child.on('exit', (code) => {
      if (!responses.has(2)) {
        finish(new Error(`${label}: exited ${code} before tools/list. stderr: ${stderr}`));
        return;
      }
      finish(undefined, {
        initialize: responses.get(1),
        tools: responses.get(2).tools,
        stderr,
        exitCode: code,
      });
    });

    send({
      jsonrpc: '2.0',
      id: 1,
      method: 'initialize',
      params: {
        protocolVersion,
        capabilities: {},
        clientInfo: { name: 'browserai-upstream-snapshot', version: '1' },
      },
    });
  });
}

/** Captures a CLI invocation's stdout verbatim. */
function capture(args) {
  return new Promise((succeed, fail) => {
    // stdout is a pipe and never a terminal, so the help text wraps at 80
        // columns whatever window the build runs in.
    const child = spawn(nodeExe, [cli, ...args], {
      cwd: scratchRoot,
      env: childEnvironment,
      stdio: ['ignore', 'pipe', 'pipe'],
      windowsHide: true,
    });

    const chunks = [];
    let stderr = '';
    child.stdout.on('data', (chunk) => chunks.push(chunk));
    child.stderr.setEncoding('utf8');
    child.stderr.on('data', (chunk) => (stderr += chunk));
    child.on('error', fail);
    child.on('exit', (code) => code === 0
      ? succeed(Buffer.concat(chunks))
      : fail(new Error(`cli.js ${args.join(' ')} exited ${code}. stderr: ${stderr}`)));
  });
}

// ---------------------------------------------------------------------------
// Generate
// ---------------------------------------------------------------------------

rmSync(scratchRoot, { recursive: true, force: true });
mkdirSync(scratchRoot, { recursive: true });
mkdirSync(outputRoot, { recursive: true });

// Copied byte for byte. .gitattributes keeps git from changing the line ends in
// upstream/snapshots/, so a file that arrives with other line ends shows as a
// diff.
writeFileSync(join(outputRoot, 'config-schema.d.ts'), readFileSync(configTypes));
writeFileSync(join(outputRoot, 'browsers.json'), readFileSync(browsersJson));
writeFileSync(join(outputRoot, 'cli-help.txt'), await capture(['--help']));

const lock = JSON.parse(readFileSync(join(mcpRoot, 'package-lock.json'), 'utf8'));
const resolvedFrom = {
  '@playwright/mcp': lock.packages['node_modules/@playwright/mcp'].version,
  'playwright-core': lock.packages['node_modules/playwright-core'].version,
  node: process.version,
};

// The capabilities are read from the payload's config.d.ts and never typed here,
// so one that upstream adds is covered.
const union = /export type ToolCapability =([\s\S]*?);/.exec(readFileSync(configTypes, 'utf8'));
if (union === null) {
  throw new Error('config.d.ts no longer declares an "export type ToolCapability" union.');
}
const declaredCapabilities = [...union[1].matchAll(/'([^']+)'/g)].map((match) => match[1]);
if (declaredCapabilities.length === 0) {
  throw new Error('The ToolCapability union in config.d.ts parsed to zero capabilities.');
}

// The registry inside the bundle is the only place that has the tools which never
// reach `tools/list`, and the capability each tool carries.
const { tools: bundle } = require(coreBundle);

// Playwright's own devices, by the name `--device` takes, with the two things
// BrowserAI reads of one: whether it is a phone or a tablet, and the user agent
// of its own browser.
const { devices: described } = require(join(modules, 'playwright-core'));
const devices = Object.fromEntries(Object.entries(described)
  .map(([name, device]) => [name, { isMobile: device.isMobile, userAgent: device.userAgent }]));
if (Object.keys(devices).length === 0) {
  throw new Error('playwright-core names no devices at all, which means its list moved and not that upstream dropped every one.');
}
const registry = bundle.browserTools.map((tool) => ({
  name: tool.schema.name,
  capability: tool.capability,
  skillOnly: tool.skillOnly === true,
}));

const toolsByCapability = {};
for (const capability of [...new Set(registry.map((tool) => tool.capability))].sort()) {
  toolsByCapability[capability] = registry
    .filter((tool) => tool.capability === capability)
    .map((tool) => tool.name);
}
const skillOnly = registry.filter((tool) => tool.skillOnly).map((tool) => tool.name);

// ---------------------------------------------------------------------------
// The artifact generator prefixes
// ---------------------------------------------------------------------------

// Read from the bundle's source text: every prefix lives inside a handler, and
// `require(coreBundle)` gives tool objects that never ran one. Nothing but the
// diff reads the set, so a prefix that upstream adds or drops is seen.

/** The end of the expression that starts at `start`: the comma or bracket that closes it. */
function endOfExpression(text, start) {
  let depth = 0;
  for (let i = start; i < text.length; i++) {
    const c = text[i];
    if (c === '"' || c === "'" || c === '`') {
      i = endOfString(text, i);
      continue;
    }
    if (c === '(' || c === '[' || c === '{') { depth++; continue; }
    if (c === ')' || c === ']' || c === '}') { if (depth === 0) return i; depth--; continue; }
    if (c === ',' && depth === 0) return i;
  }
  throw new Error(`Unterminated expression at ${start}.`);
}

function endOfString(text, start) {
  const quote = text[start];
  for (let i = start + 1; i < text.length; i++) {
    if (text[i] === '\\') { i++; continue; }
    if (text[i] === quote) return i;
  }
  throw new Error(`Unterminated string literal at ${start}.`);
}

/**
 * Every string a prefix expression can evaluate to. A template literal gives the
 * part before its first hole, which is what a generated name starts with.
 */
function literalsIn(expression) {
  return [...expression.matchAll(/"([^"]*)"|'([^']*)'|`([^`]*)`/g)]
    .map((match) => match[1] ?? match[2] ?? match[3])
    .map((value) => value.split('${')[0]);
}

/**
 * Resolves `prefix: this._member` by following the member to the constructor
 * parameter it is assigned from, and that parameter to the literals every
 * `new Class(...)` passes at its position. It throws where it cannot resolve
 * one, so that no prefix goes missing in silence.
 */
function resolveMember(source, member) {
  const assignment = source.indexOf(`this.${member} = `);
  if (assignment < 0) {
    throw new Error(`No assignment to this.${member} anywhere in the bundle.`);
  }
  const parameter = /^this\.[A-Za-z0-9_$]+ = ([A-Za-z0-9_$]+);/.exec(source.slice(assignment))?.[1];
  if (!parameter) {
    throw new Error(`this.${member} is not assigned from a plain identifier.`);
  }

  const head = source.lastIndexOf('constructor(', assignment);
  if (head < 0) {
    throw new Error(`No constructor above the assignment to this.${member}.`);
  }
  const parameters = source
    .slice(head + 'constructor('.length, source.indexOf(')', head))
    .split(',')
    .map((name) => name.trim());
  const position = parameters.indexOf(parameter);
  if (position < 0) {
    throw new Error(`'${parameter}' is not a parameter of the constructor that assigns this.${member}.`);
  }

  const declaration = /([A-Za-z0-9_$]+) = class[\s\S]{0,40}?\{/
    .exec(source.slice(Math.max(0, source.lastIndexOf(' = class', head) - 40), head + 1));
  const className = declaration?.[1];
  if (!className) {
    throw new Error(`No class declaration above the constructor that assigns this.${member}.`);
  }

  const literals = new Set();
  for (let site = source.indexOf(`new ${className}(`); site >= 0; site = source.indexOf(`new ${className}(`, site + 1)) {
    let at = site + `new ${className}(`.length;
    for (let argument = 0; argument <= position; argument++) {
      const end = endOfExpression(source, at);
      if (argument === position) {
        const found = literalsIn(source.slice(at, end));
        if (found.length === 0) {
          throw new Error(`new ${className}() argument ${position} is not a literal: ${source.slice(at, end)}`);
        }
        for (const value of found) {
          literals.add(value);
        }
      }
      at = end + 1;
    }
  }
  if (literals.size === 0) {
    throw new Error(`No 'new ${className}(' call site to read a prefix from.`);
  }

  return { literals: [...literals], via: `${className}(argument ${position})` };
}

function artifactPrefixes(source) {
  const templates = [];
  const prefixes = new Set();

  for (let at = source.indexOf('prefix:'); at >= 0; at = source.indexOf('prefix:', at + 1)) {
    const end = endOfExpression(source, at + 'prefix:'.length);
    const expression = source.slice(at + 'prefix:'.length, end).trim();

    // An artifact template is an object literal with `ext` beside `prefix`;
        // anything else named `prefix:` is a different key. `ext` is matched
        // written out and in shorthand: @playwright/mcp 0.0.88 writes
        // `{ prefix: "result", ext, suggestedFilename }`.
    if (!/[{,]\s*ext\s*[:,}]/.test(source.slice(end, end + 200))) {
      continue;
    }

    let literals = literalsIn(expression);
    let via;
    if (literals.length === 0) {
      const member = /^this\.([A-Za-z0-9_$]+)$/.exec(expression)?.[1];
      if (!member) {
        throw new Error(
          `An artifact prefix expression is neither a literal nor this.<member>: ${expression}\n` +
          'The prefix set can no longer be derived from the bundle, which is a red build and not a smaller set.');
      }
      ({ literals, via } = resolveMember(source, member));
    }

    templates.push({ expression, prefixes: literals, ...(via ? { resolvedVia: via } : {}) });
    for (const value of literals) {
      prefixes.add(value);
    }
  }

  if (prefixes.size === 0) {
    throw new Error('No artifact prefixes were found at all, which means the scan stopped matching and not upstream removing them.');
  }

  return {
    _what_this_is:
      'The artifact generator prefixes, read out of the resolved bundle source. A generated ' +
      'artifact is named `<prefix>-<timestamp>.<ext>`. Nothing in BrowserAI routes by prefix ' +
      'since 2026-08-26: the list is recorded so that a prefix upstream adds or drops is a ' +
      'diff to adjudicate. Traces have no template since @playwright/mcp 0.0.88, which writes ' +
      'them into the traces folder of its output folder without one.',
    prefixes: [...prefixes].sort(),
    templates: templates
      .map((template) => JSON.stringify(template))
      .filter((template, index, all) => all.indexOf(template) === index)
      .sort()
      .map((template) => JSON.parse(template)),
  };
}

const probedWith = '2999-01-01';
const ceilingProbe = await session('default', {}, probedWith);
const everything = await session('all-capabilities', { capabilities: declaredCapabilities }, probedWith);
const echoProbe = await session('echo', {}, '2025-06-18');

const exposed = everything.tools.map((tool) => tool.name);
const byDefault = ceilingProbe.tools.map((tool) => tool.name);

// The wire and the bundle have to agree. When they do not, one of the two counts
// something else and no count in this file can be trusted.
const expectedExposed = registry.filter((tool) => !tool.skillOnly).map((tool) => tool.name);
const expectedDefault = expectedExposed
  .filter((name) => registry.find((tool) => tool.name === name).capability.startsWith('core'));

function assertSameSet(what, wire, expected) {
  const missing = expected.filter((name) => !wire.includes(name));
  const extra = wire.filter((name) => !expected.includes(name));
  if (missing.length > 0 || extra.length > 0) {
    throw new Error(
      `${what}: the wire and the internal registry disagree.\n` +
      `  only in the registry: ${missing.join(', ') || '(none)'}\n` +
      `  only on the wire    : ${extra.join(', ') || '(none)'}`);
  }
}

assertSameSet('the maximum exposed surface', exposed, expectedExposed);
assertSameSet('the default surface', byDefault, expectedDefault);

if (new Set(exposed).size !== exposed.length) {
  throw new Error('tools/list returned a duplicate tool name.');
}

const snapshot = {
  _what_this_is:
    'The golden tools/list snapshot, and the counts around it. Regenerated from the ' +
    'assembled payload and diffed on every build of BrowserAI.slnx; a difference fails the build with the ' +
    'diff in the message. Generated by build/payload/upstream-snapshots.mjs -- never edited by hand.',
  _regenerate: 'pwsh -File build/payload/Update-UpstreamSnapshots.ps1 -Accept',
  _before_you_accept_a_change: 'internals/upstream-review.md. Accepting a diff here is adopting an upstream version.',
  resolvedFrom,
  serverInfo: everything.initialize.serverInfo,
  serverCapabilities: everything.initialize.capabilities,
  protocol: {
    _how: 'Sent a deliberately-future revision and recorded what came back, then sent an ' +
      'older one. The child never rejects a version: it caps or echoes.',
    probedWith,
    ceiling: ceilingProbe.initialize.protocolVersion,
    echoed: { sent: '2025-06-18', negotiated: echoProbe.initialize.protocolVersion },
  },
  counts: {
    internalRegistry: registry.length,
    exposedMaximum: exposed.length,
    defaultSurface: byDefault.length,
    skillOnly: skillOnly.length,
  },
  declaredCapabilities,
  // A capability that no tool carries does nothing when it is set. It is
    // recorded and not refused: the day it gets a tool is a diff to look at.
  capabilitiesCarryingNoTool: declaredCapabilities.filter((capability) => !(capability in toolsByCapability)),
  // Every capability whose name starts with `core` is always on, whatever
    // `capabilities` names.
  unconditionalCapabilities: Object.keys(toolsByCapability).filter((capability) => capability.startsWith('core')),
  toolsByCapability,
  skillOnly,
  artifactPrefixes: artifactPrefixes(readFileSync(coreBundle, 'utf8')),
  defaultSurface: byDefault,
  tools: everything.tools,

  // Last, because a start of BrowserAI stops reading this file once it has the
    // tools.
  devices,
};

// JSON.stringify writes `\n` and escapes control characters inside strings, so
// this file has LF line ends on every platform.
writeFileSync(join(outputRoot, 'tools-list.json'), `${JSON.stringify(snapshot, null, 2)}\n`, 'utf8');

rmSync(scratchRoot, { recursive: true, force: true });

console.error(
  `tools/list: ${snapshot.counts.defaultSurface} default, ${snapshot.counts.exposedMaximum} exposed, ` +
  `${snapshot.counts.internalRegistry} internal, ${snapshot.counts.skillOnly} skill-only; ` +
  `protocol ceiling ${snapshot.protocol.ceiling}`);
