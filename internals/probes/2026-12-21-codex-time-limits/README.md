<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-21 -- Codex's limits on a server's start and on one tool call, to the end

**What it re-establishes.** How long Codex waits for a stdio server to start and for
one tool call, with its defaults and with `startup_timeout_sec` and `tool_timeout_sec`
set, what it sends the server when it gives a call up, whether progress notifications
move a call's limit, and how often it starts a server that does not finish its
handshake. Cited by
[the kb entry](../../kb/mcp/protocol.md#a-start-made-twice-and-a-call-given-up-at-300-s----measured-2026-12-21),
by rows 148 and 200 of [the re-verification index](../../kb/re-verification.md), and by
the rows of `ClientLimits.CodexToolCall` and `ClientLimits.CodexStartup` in
[the numbers index](../../kb/numbers.md#the-clients-limits----clientlimits). What the
runs of 2026-12-21 wrote is
[`internals/evidence/2026-12-21-codex-time-limits`](../../evidence/2026-12-21-codex-time-limits/README.md).

**What it touches.** Only the output folder it is given, as far as the probe goes, and
nothing of BrowserAI. Each probe creates `<out>\home\.codex` and `<out>\home\.claude`,
writes a `config.toml` there with one `[mcp_servers.<name>]` table per stand-in, and
starts `codex --version` and then `codex -c features.plugins=false app-server`, both
with no window and at below-normal priority, in `<out>\home`, with the caller's own
environment and `CODEX_HOME`, `CLAUDE_CONFIG_DIR`, `HOME` and `USERPROFILE` moved into
`<out>\home`. It opens one thread and calls the `wait` tool of every stand-in through
`mcpServer/tool/call`, all at once, each as soon as its startup status is final or
after 90 s. Codex
starts each stand-in with the same Python and `-I`, and each appends what it receives
to `<out>\<name>.log`; the probe writes `out.txt` and Codex's error output, `stderr.txt`.
Codex fills the scratch `CODEX_HOME` with its own databases, logs and bundled skills, 76
or 77 files and 1.1 to 3.8 MB a run on 2026-12-21; what it writes outside `<out>` was
not looked for. **No model turn is started and no model provider is set**, so no
request goes to a model, but Codex, with no login in the scratch home, tried to open
its Responses WebSocket and failed, one line in each run's `stderr.txt`, and the
caller's environment passes through to it whole. At the end the probe closes the
app-server's input and ends it by its handle if it has not exited 20 s later; on
2026-12-21 every app-server exited by itself, with code 0. No stand-in's log ends with
`stdin ended`, the line it writes when its input closes, so Codex ended them; whether
anything outlived a run was not checked.

## Files

| File | What it does |
|---|---|
| `probe.py` | Six stand-ins in one thread: `quick` answers a call after 2 s; `tool5` sets `tool_timeout_sec = 5` and answers after 12 s; `tool_default` sets nothing and `tool700` sets `tool_timeout_sec = 700`, both answering after the probe's third argument; `start_default` sets nothing and `start60` sets `startup_timeout_sec = 60`, both answering `initialize` after 45 s |
| `probe_progress.py` | Three stand-ins answering a call after 12 s: `progress5` with `tool_timeout_sec = 5` and progress, `silent5` with the same limit and no progress, `progress20` with `tool_timeout_sec = 20` and progress |
| `probe_overlap.py` | Two stand-ins that log a heartbeat: `slow` sets nothing and answers `initialize` after 45 s, `slow4` sets `startup_timeout_sec = 4` and answers it after 9 s |
| `stand_in.py` | A stdio server with one tool, `wait`: answers `initialize` after its first delay, `tools/list` at once, a `tools/call` after its second delay and any other request with `-32601`, and logs every frame it receives with the seconds since it started, with the parameters of a `notifications/cancelled` |
| `stand_in_progress.py` | The same, and while a call runs it sends `notifications/progress` with the call's `progressToken` every second; it logs the call's parameters, and one `progress sent` line when the last notification is out, not one per notification |
| `stand_in_alive.py` | The same as `stand_in.py`, with the Unix time and its process id on every line and an `alive` line every 0.25 s, which is what tells two starts of one server apart and shows whether they overlapped |

Every script is the Python that ran on 2026-12-21, standard library only, with the two
SPDX lines added above its docstring; the digest of each as it ran is in the evidence
batch's `originals.sha256`. `probe_progress.py` and `probe_overlap.py` keep the docstring
of `probe.py` they were copied from, and `stand_in_alive.py` that of `stand_in.py`, as
they ran.

## Run it

With a codex-cli binary, and a scratch folder that holds no `home` folder yet for each
run, since the probe stops if that folder exists:

```
python -I internals\probes\2026-12-21-codex-time-limits\probe.py <codex.exe> <scratch>\short 15
python -I internals\probes\2026-12-21-codex-time-limits\probe.py <codex.exe> <scratch>\long 330
python -I internals\probes\2026-12-21-codex-time-limits\probe_progress.py <codex.exe> <scratch>\progress <seconds>
python -I internals\probes\2026-12-21-codex-time-limits\probe_overlap.py <codex.exe> <scratch>\overlap <seconds>
```

The third argument is the delay of `tool_default` and `tool700` in `probe.py`, and in
all three how long the probe waits for each call's answer, that delay and 60 s more.
The 2026-12-21 runs gave `probe.py` 15 and 330, which their `config.toml` records; what
the other two were given is in no record. The runs took 61 s, 331 s, 14 s and 61 s.
`<scratch>` stands for the folder they were written to and `<codex.exe>` for the
binary, whose path and digest the runs did not record; each `out.txt` opens with what
its `codex --version` answered. In the evidence batch's `config.trimmed.toml` files the
interpreter's path, which is under the user profile, is replaced by `<python>`, this
folder's by `<rig>` and the run's by `<out>`.

## What it printed on 2026-12-21

codex-cli 0.178.0-alpha.5 for every run but the second progress run, which was
0.179.0-alpha.5.1. Seconds are from the probe's request to the answer, or Codex's own
`durationMs` for a start.

| Run | What came back |
|---|---|
| `probe.py`, 330 | `tool_default` failed at 300.014 s, *"timed out awaiting tools/call after 300s"*, and its stand-in received `notifications/cancelled` for the call; `tool700` answered at 330.003 s; `tool5` failed at 5.003 s; `start60` ready at 45.247 s; `start_default` started twice and failed at 60.060 s |
| `probe.py`, 15 | `tool_default` and `tool700` answered at 15.015 and 15.016 s; `tool5` failed at 5.018 s; `start60` ready at 45.122 s; `start_default` started twice and failed at 60.056 s |
| `probe_progress.py` | `progress5` failed at 5.004 s and `silent5` at 5.012 s; `progress20` answered at 12.003 s. At 0.179.0-alpha.5.1, 5.011 s, 5.003 s and 12.006 s |
| `probe_overlap.py` | `slow` started twice, the second start 30.026 s after the first, and failed at 60.031 s; `slow4` started twice 4.022 s apart and failed at 8.043 s |

The controls: in `probe.py`, `quick` answering at about 2 s shows that Codex calls the
stand-ins, and `tool5` failing at about 5 s that it honours a limit that is set; in
`probe_progress.py`, `silent5` is the same limit with no progress, against which
`progress5` is read.
