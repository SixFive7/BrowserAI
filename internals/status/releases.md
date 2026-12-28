<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Internals](../README.md) / [Status records](README.md)

# What was released, as the README said it

This page is a record: what the README said of the state of BrowserAI, the newest first, in the words of its day.

**Released. The newest version is [the one GitHub marks Latest](https://github.com/SixFive7/BrowserAI/releases/latest).** No install is known beyond the maintainer's own.

⚠️ ***Corrected 2026-12-28 (previously "**Tagged `v2.0.0` and published.**")*** --
the sentence names no version any more, so a release cannot make it wrong. The
paragraph below is about `v2.0.0` and is left as written.

⚠️ ***Corrected 2026-10-13 (previously "**Tagged `v1.1.0` and published.**")*** --
`v2.0.0` has been the standing release since 2026-10-13T05:37:44Z, `gh release list`
reads it `Latest`, and the second sentence is unchanged. The paragraph below is about
`v1.1.0` and is left as written.

⚠️ ***Corrected 2026-09-23 (previously "**Tagged `v1.0.0` and published.**")*** --
`v1.1.0` has been the standing release since 2026-09-23T11:50:58Z, `gh release list`
reads it `Latest`, and until this correction the string `1.1.0` appeared **nowhere in
this file**. The second sentence is unchanged and is the half that still matters: a
download is not an install, and no session in the wild has ever been observed. The
paragraph below is about `v1.0.0` and is left as written, because it is the account of
a sentence that was wrong, not a description of what is standing now.

⚠️ ***Corrected 2026-09-15 (previously "**Tagged `v1.0.0`. Nothing has been
distributed.**", itself corrected 2026-08-24 from "**Shipped. `v1.0.0`.**")*** --
that sentence was **false**, and it was false in the direction that creates
obligations, not the direction that relaxes them. A non-draft release has
stood at [`releases/tag/v1.0.0`](https://github.com/SixFive7/BrowserAI/releases/tag/v1.0.0)
since 2026-08-17T01:54Z carrying an installer, a full package and the update
feed, all publicly downloadable; GitHub's counters read **1** download of the
installer, **0** of the package and **687** of `releases.win.json`, which is an
installed BrowserAI polling for updates, not a person. The 2026-08-24
correction was derived from `git tag --list` and a gitignored `Releases/`, which
are the two places that cannot see a GitHub release -- so a claim was re-checked,
re-stamped and left wrong. **The distinction that was load-bearing survives,
narrowed**: design arguments reasoned from *"`v1.0.0` shipped, so sessions exist
in the wild"* are still reasoning past the evidence, because **a download is not
an install** and no session in the wild has ever been observed. The 2026-09-15
cut replaces that release object instead of adding to it; which one is standing
is what `gh release view v1.0.0` says. Nothing enforces this sentence -- the tag is what
`git tag --list` says, the release is what `gh release view v1.0.0` says, and the
installed base is still what a person knows.

*Corrected 2026-08-17 (previously "Design phase. Nothing is built."). That sentence outlived the design phase by a full build and was the first thing a reader of the public repository met. It is recorded and not quietly replaced because the failure is worth keeping: a status line is written once, at the moment it is true, and nothing anywhere goes red when it stops being true.*

What is still owed is in [`TODO.md`](../../TODO.md); what is still undecided is under [Still open](../../DECISIONS.md#still-open).

---

Previous: [The status records](README.md) | Next: [How many tests there are](count.md) | [All status records](README.md)
