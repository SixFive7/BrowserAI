// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// Stands between an AI app and the published BrowserAI, and ends that server after a chosen number
// of answered calls. The app then finds its connection closed, starts the registered command again
// and gets a new server, which is what an update leaves behind. BrowserAI has no switch for that and
// must not get one.
//
// It passes every byte on and changes none, and logs each start and each frame. `up` is how many seconds the shim, and so
// the app's wait for its server, had been running when a frame passed.

const { spawn } = require('child_process');
const fs = require('fs');
const path = require('path');

const SERVER = process.env.SHIM_SERVER;
// The arguments of the server, as a JSON array: a path in one of them can have a space.
const SERVER_ARGS = JSON.parse(process.env.SHIM_SERVER_ARGS || '[]');
const LOGDIR = process.env.SHIM_LOGDIR || '.';
const TAG = process.env.SHIM_TAG || 'shim';
// After how many answered calls the server ends. 0 is never.
const DIE_AFTER = Number(process.env.SHIM_DIE_AFTER_CALLS || 0);
// A file that says that a server has been ended once. Every shim starts from the same command, so
// without it the second server would end too, on the retry that the test is about.
const ONCE = process.env.SHIM_DIED_MARKER || '';

fs.mkdirSync(LOGDIR, { recursive: true });

const LAUNCHES = path.join(LOGDIR, `${TAG}.launches.log`);
const WIRE = path.join(LOGDIR, `${TAG}.wire.jsonl`);

function note(line) {
    fs.appendFileSync(LAUNCHES, `${new Date().toISOString()} ${line}\n`);
}

function wire(direction, frame) {
    fs.appendFileSync(WIRE, `${JSON.stringify({ at: new Date().toISOString(), up: process.uptime(), shim: process.pid, direction, frame })}\n`);
}

if (!SERVER) {
    note('REFUSED: SHIM_SERVER is not set, so there is nothing to put behind this shim');
    process.exit(2);
}

const child = spawn(SERVER, SERVER_ARGS, { stdio: ['pipe', 'pipe', 'pipe'], windowsHide: true });

note(`LAUNCH shim=${process.pid} server=${child.pid} exe=${SERVER} args=${JSON.stringify(SERVER_ARGS)} dieAfterCalls=${DIE_AFTER}`);

// The calls that wait for their answer. The answers are counted and not the calls, or the server would
// end before it had answered.
const callIds = new Set();
let answered = 0;
let ending = false;

function endTheServer(why) {
    if (ending) {
        return;
    }

    ending = true;
    note(`ENDING server=${child.pid} after ${answered} tools/call answer(s): ${why}`);

    try {
        child.kill();
    } catch (failure) {
        note(`ENDING failed: ${failure.message}`);
    }

    // The answer already written needs a moment to reach the app. The app sees the end in its pipe.
    setTimeout(() => {
        note(`EXIT shim=${process.pid}`);
        process.exit(0);
    }, 250);
}

function forward(from, to, direction, onFrame) {
    let buffer = '';

    from.on('data', (chunk) => {
        to.write(chunk);
        buffer += chunk.toString('utf8');

        let cut = buffer.indexOf('\n');

        while (cut >= 0) {
            const line = buffer.slice(0, cut).trim();

            buffer = buffer.slice(cut + 1);
            cut = buffer.indexOf('\n');

            if (line.length === 0) {
                continue;
            }

            try {
                onFrame(JSON.parse(line));
            } catch (failure) {
                wire(`${direction}-unparsed`, line.slice(0, 400));
            }
        }
    });
}

// A request says its own MCP revision from 2026-07-28 on.
const REVISION = 'io.modelcontextprotocol/protocolVersion';
const SERVER_INFO = 'io.modelcontextprotocol/serverInfo';

forward(process.stdin, child.stdin, 'client->server', (frame) => {
    const meta = frame.params && frame.params._meta;

    wire('client->server', { id: frame.id, method: frame.method, name: frame.params && frame.params.name, revision: meta && meta[REVISION] });

    if (frame.method === 'tools/call' && frame.id !== undefined) {
        callIds.add(String(frame.id));
    }
});

forward(child.stdout, process.stdout, 'server->client', (frame) => {
    // The version stands in the answer to initialize, and from 2026-07-28 on in every answer.
    const result = frame.result || {};
    const info = result.serverInfo || (result._meta && result._meta[SERVER_INFO]);

    wire('server->client', {
        id: frame.id,
        method: frame.method,
        serverVersion: info && info.version,
        tools: Array.isArray(result.tools) ? result.tools.map(tool => tool.name) : undefined,
    });

    if (frame.id !== undefined && callIds.has(String(frame.id))) {
        callIds.delete(String(frame.id));
        answered += 1;

        const alreadyDiedOnce = ONCE.length > 0 && fs.existsSync(ONCE);

        if (DIE_AFTER > 0 && answered >= DIE_AFTER && !alreadyDiedOnce) {
            if (ONCE.length > 0) {
                fs.writeFileSync(ONCE, `${new Date().toISOString()} shim=${process.pid} server=${child.pid}\n`);
            }

            endTheServer(`SHIM_DIE_AFTER_CALLS=${DIE_AFTER}`);
        }
    }
});

child.stderr.on('data', (chunk) => {
    fs.appendFileSync(path.join(LOGDIR, `${TAG}.server.stderr.log`), chunk);
});

child.on('exit', (code, signal) => {
    note(`server=${child.pid} exited code=${code} signal=${signal}`);

    if (!ending) {
        note(`EXIT shim=${process.pid} because the server went on its own`);
        process.exit(0);
    }
});

process.stdin.on('end', () => {
    note(`client closed its end; ending server=${child.pid}`);
    endTheServer('the client closed the pipe');
});
