<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# `Runtime\`: the payload, the browsers and the configuration of a session

For whoever changes what BrowserAI unpacks, downloads, deletes or hands to a session's browser server. `src/BrowserAI.Core/Runtime` holds the parts that every program of BrowserAI uses, such as `FileSystemThread`, `DedicatedThread` and `TreeDelete`.

## Files and folders

- **Listing, creating, deleting and renaming happen on one thread, through `FileSystemThread`.** Work over many files is one item for `RunAsync`, written against `Here`; a single step has a member of its own. `src/BrowserAI/BannedSymbols.txt` stops the direct calls, and `DedicatedThreadTests` holds the thread.
- **A folder with its content is deleted through `TreeDelete` alone.** It removes a junction or link without following it, and it names everything it could not remove. `TreeDeleteTests` holds both with a real junction. `build/BannedSymbols.txt` stops `Directory.Delete` with `true`, and nothing sees a loop written by hand.
- **No delete takes a session along.** `RemoveAsync`, `RemoveHere` and `RemoveMarkedHere` keep a folder with a file in it whose name begins with `browserai.`, and one whose files cannot be listed, and name it with what stayed. So no file in a browser's folder may get such a name. Only `browserai_destroy` and an uninstall with all data use the two calls that can delete a session: `HouseRuleTests.OnlyADestroyAndAnUninstallMayDeleteASession`.
- **A folder for logins is made with `CreatePrivateDirectory`**, which leaves other accounts out. It changes no folder that is there. `ProfileFolderTests`.
- **A file that replaces an older one is moved there with `FileSystemThread.ReplaceFileAsync`**, which waits while a reader has the old one open. `HouseRuleTests.EveryMoveIntoPlaceWaitsOutAHolderOfTheFileItReplaces`.
- **A folder is weighed through `FolderWeight`**, without the sessions in it when the question is whether an install gets on. And whether somebody holds a file is asked with `IOException.IsSharingViolation`.
- **Files are read and written asynchronously.** `HouseRuleTests.EveryFileStreamInTheTreeIsOpenedForAsynchronousIo`.

## The payload and the browsers

- **`PayloadLayout` names every file of the payload by its full path and checks that it is there.** Nothing is looked up through `PATH`. `AppContext.BaseDirectory` is right there, because an update replaces the payload, and wrong for anything that has to survive an update.
- **A browser's revision, folder name and download come from the payload's `browsers.json`**, through `BrowsersManifest` and `ProvisionedBrowsers`. A revision typed by hand is right until the next version of Playwright. `RevisionPruneTests.TheDirectoryNameIsSpelledTheWayUpstreamSpellsIt` and `StraySweepTests.TheProvisionedExecutablesAreComposedFromTheResolvedRevisionRatherThanSpelled` hold the composed names; nothing searches for a typed one.
- **`BrowserProvisioner` lets one process at a time install into a browsers folder** and says what it is waiting for. A browser without upstream's own marker file counts as not installed. A download deletes its folder through `BrowserProvisioner.EmptyAsync` alone, which first asks whether something runs from it. `ProvisioningTests`.
- **Playwright's installer runs with `installer-guard.cjs` loaded before it**, which refuses every request to a site that Playwright does not name and every answer that a proxy gives in a site's place, and keeps Playwright from deleting a folder with a session in it. `InstallerGuardTests`.
- **`RevisionPrune` keeps what the installed BrowserAI uses, what something runs from, and any newer revision.** `RevisionPruneTests`. It exists because `ChildEnvironment` switches Playwright's own cleaning off.
- **A size told to a person or an AI is measured**, from the disk or in [the numbers index](../../../internals/facts/numbers.md).

## The configuration of a session

`BrowserConfiguration` writes the file, and `ChildLaunch` is the one place that starts a browser server with it. Playwright checks nothing in the file: a wrong key is dropped in silence.

- **A new key goes into `RequiredSessionOpinions` as well.** `ConfigRoundTripTests.TheGeneratorStillWritesEveryKeyASessionDependsOn` compares the file with that list, and `.EveryGeneratedOpinionComesBackFromTheChild` asks a running browser server for each one.
- **Write a key also when it equals Playwright's default.** Only then does a changed default show.
- **`browserName` and `channel` are both written for Chromium.** Without the channel Playwright starts the user's own Chrome.
- **Never pass `--caps`, and never set `outputMaxSize`.** The first replaces the list of capabilities; the second deletes a session's oldest files.
- **`allowUnrestrictedFileAccess` stays false.** It is the only thing that keeps a file name from an AI inside the session's output folder. `ConfigRoundTripTests.EveryGeneratedConfigKeepsUpstreamsFileAccessRootsAndSaysSoExplicitly`.
- **Keep the two browsers apart.** `channel`, `permissions` and the ignored default arguments are for Chromium; a permission Firefox does not know stops every Firefox session from starting. Firefox preferences reach the browser after it has started, so one about how it starts works from the second launch on.
- **`serviceWorkers: block` stands beside `recordHar`**, because what a service worker answers never reaches the archive.
- **The configuration file never lies in a session's folder**, which belongs to the user. The module that Node loads first, `link-guard.cjs`, lies beside it.
- **A path of BrowserAI's own reaches a browser server through `LinkGuard.RealNameOf`**, because the server follows no link that a person made without administrator rights. A folder inside a session never goes through it: a link that an agent put there would then count as its target. `LinkGuardTests`.

What a browser server inherits from BrowserAI's own environment is a list of allowed names in `ChildEnvironment`, in `src/BrowserAI/Protocol`. Add a name there, never in the call. `ChildEnvironmentTests`.

## Numbers

A time stands in one of six classes, such as `SessionTimes` or `ProcessBounds`, and `NumbersIndexTests` refuses one that is written anywhere else. A size or a count stays where it is used. Both have a row in [the numbers index](../../../internals/facts/numbers.md); no test sees a size that is missing there.
