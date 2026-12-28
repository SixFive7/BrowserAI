<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 -- how soon a client's server answers from a disk, at Normal and at Low disk priority

**What this is.** Six runs of [the rig](../../probes/2026-12-28-low-disk-start/README.md), two before
a client's server kept its disk priority until its first tool list and four after, on Windows 11 Pro 10.0.26300, an NVMe disk (Samsung 980 PRO), 32 processors and Python 3.15.3,
with the machine in ordinary use and Windows' own virus scanner on. `--before` was BrowserAI
2.0.1-alpha.0.342 published from `a9c7d6d9`, which lowers its processor priority and not its disk
priority, and `--after` the same with a change of 2026-12-28: in the first two runs the one that lowers both with
the program's first instructions, and in the other four the one that leaves a client's server its disk
priority until it has answered its first tool list. The sixth run has a third program, `--variant`: the
last of these with a client's server that lowers neither priority before that answer and both behind it,
built for the measurement and in no commit; BrowserAI works that way since the maintainer chose it later
that day, in a build of its own that this rig has not measured. All are 29.6 MB.
**No load was made for it and no cache was emptied.**

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: processes](../../../kb/windows/processes.md#what-low-disk-priority-does-to-the-start-of-a-clients-server----measured-2026-12-28) | Every figure of the entry |
| [kb: re-verification](../../../kb/re-verification.md) | Row 251 |
| [`HAZARDS.md`](../../../HAZARDS.md#hazard-index) | The row on a client's server that a full machine or a busy disk holds up |

## Files

| File | What it holds |
|---|---|
| `alone.jsonl` | 00:13:15Z to 00:14:27Z, with nothing of BrowserAI's own work running beside it: one line per start, 36 in all, half of them on a copy that was not in memory |
| `beside.jsonl` | 00:10:30Z to 00:11:43Z, beside the build of BrowserAI's test suite, which had to be made anyway: the same |
| `full-beside.jsonl` | 01:14:23Z to 01:16:47Z, with the later build, beside a build of the test suite and with every processor taken by other work on the machine: 36 starts |
| `full-alone.jsonl` | 01:20:31Z to 01:22:11Z, the same without a build of BrowserAI's own beside it, and every processor taken still |
| `full-twelve.jsonl` | 01:32:58Z to 01:36:26Z, twelve rounds under the same load: 72 starts, each with its priorities behind the handshake, `levelAtHandshake`, as well |
| `variant.jsonl` | 02:19:50Z to 02:22:41Z, twelve rounds with `both-later`, the third program, in the turn of `normal`, every processor taken or nearly: 72 starts |

Milliseconds from the first instruction to the answer to `tools/list`, for the starts that were not in
memory:

| Run | `normal` | `low-first` | `low-self` |
|---|---|---|---|
| `alone`, round 1 to 6 | 223, 218, 226, 228, 207, 223 | 1003, 2987, 254, 302, 271, 598 | 1106, 225, 346, 233, 275, 219 |
| `beside`, round 1 to 6 | 209, 253, 251, 226, 264, 226 | 251, 243, 614, 613, 393, 292 | 340, 252, 585, 1597, 337, 259 |
| `full-beside`, round 1 to 6 | 2431, 1303, 520, 1684, 3086, 679 | 2146, 2261, 643, 649, 2396, 10900 | 672, 345, 344, 1365, 1026, 732 |
| `full-alone`, round 1 to 6 | 400, 1403, 425, 424, 1241, 360 | 625, 1332, 1090, 1331, 426, 452 | 517, 1079, 1548, 372, 1306, 1733 |
| `full-twelve`, round 1 to 12 | 468, 366, 490, 1050, 557, 361, 2155, 333, 3907, 358, 346, 379 | 397, 527, 1090, 637, 909, 1433, 1494, 492, 764, 773, 1735, 634 | 428, 950, 5609, 311, 957, 377, 350, 820, 2104, 770, 397, 1204 |

And `variant`, whose kinds are not the same three:

| Program | `low-self` | `both-later` | `low-first` |
|---|---|---|---|
| Not in memory, round 1 to 12 | 488, 1264, 2832, 2384, 1574, 453, 507, 453, 300, 502, 290, 385 | 266, 253, 426, 338, 259, 253, 272, 240, 295, 283, 313, 272 | 492, 781, 589, 584, 734, 744, 889, 736, 528, 1788, 2804, 4217 |
| In memory, round 1 to 12 | 422, 284, 508, 382, 654, 152, 125, 197, 166, 150, 130, 242 | 116, 113, 117, 200, 133, 114, 113, 99, 122, 126, 131, 107 | 233, 223, 379, 316, 208, 228, 325, 354, 154, 164, 286, 126 |

In that run `both-later` was at Normal in both when it answered the handshake and at Below Normal and Low
behind its list, 24 of 24.

⚠️ **The runs are not one comparison.** `processorBusy` was 53 to 100 in the first two, 100 in every start
of the next three and 91 to 100 in the last, so what differs between them is the machine as much as the
build. Within a run the three kinds took turns and compare.

**What was cut.** Nothing of the six runs. Left out is a first try of one round, in which both programs
were the one before the change, made to see that a fresh copy is read from the disk.
