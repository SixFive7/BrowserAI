<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Decisions on updates and releases

[The page on the decisions](README.md) says how to read this, and what stands on the other pages.

## Updates and releases

### Updating the user

- **Only the background looks for an update, and at most every 10 minutes**, also over a restart. It asks the address that is built in. Only the test pack takes another one at install (`BROWSERAI_UPDATE_FEED`). A development copy looks for none.
- **An update waits** for each session until its idle time is over, for each conversation until it has been quiet for ten minutes, and for every call that is under way. Then every relay is asked, and can say no. A browser that is still open after its idle time holds the update too: only its session can tell whether the person has just used it. **Install now** on the page goes before all of that. The button with the same name in the notification only opens that page.
- **Before anything is ended, BrowserAI looks which programs have its folder open.** One such program makes the installer fail after it has stopped BrowserAI, so the update waits and names the program. **Install now** then closes nothing and names it too: the person closes the program and presses again. A look that did not get to its end counts as such a program, and the third in a row lets the update go on.
- **Nothing is installed while a session still closes**, because the end of BrowserAI ends the browser that is saving. When **Install now** has waited for 15 minutes, which is longer than everything inside a close can take, it installs nothing and names the sessions. A call that is opening a session goes on without its app. It opens none once the sessions are being closed, and the install waits for its end too.
- **A session inside BrowserAI's own program folder keeps an update waiting**, because the update would delete it. The page names the folder. BrowserAI looks for one first, by the names of files alone, and no update goes on before that look got to its end, however often it is made. So on a disk that never answers in time BrowserAI does not update by itself, and the installer does. Nothing else stops an install that deletes a closed session. BrowserAI 2.1.0 and older do not look, so the first step of an update's hook puts back the sessions that the update took.
- **An update that failed is tried again later, each time later**, up to 8 hours, and counted for that version alone. A package that could not be handed over is deleted, as a damaged one would fail for ever.
- **There are four notifications**, ready, installing, installed and failed, and each replaces the one before of its kind. Nothing else interrupts a person, except the broken install above.
- **While an update installs, only a new relay is refused**, with the sentence that it is a matter of seconds.
- **The first start after an update sets right what the update cannot**: a sign-in task that the update could not register, and the AI apps.

### Making a release

- **Everything we depend on floats to its newest release, and the build freezes what it took.** The tests decide whether a release goes out, and not whether an update comes in. What a new version breaks is repaired here. *Not taken:* fixed versions that somebody raises now and then, which is how a project comes to be years behind. Only the owner can decide to ship an older Playwright.
- **SQLite is the only fixed version**, since nobody publishes it as a library for Windows that can be linked in. Its source is in `third-party/sqlite` and compiled with the program (`build/Sqlite.targets`). When somebody does publish one, this ends.
- **A release holds only the newest of everything, checked on the day it is cut.** `build/release/New-Release.ps1` refuses otherwise.
- **A newer Chromium is proposed as a release within a week**, because an AI visits sites with it that nobody chose, and a user gets it only with a new BrowserAI.
- **There is one channel and no test version for users.** A second one needs people who run it, and doubles what is tested.
- **Every package is a full one.** A package of differences saves a download and adds a way to fail that is seldom tested.
- **A release is three files on GitHub**: the installer, the package and the list that the installed programs read. The packages are downloaded where GitHub serves them, and nobody has to keep a server.
- **A version comes from the git tag**, by the rules of semantic versioning. In a clone without tags it would be `0.0.0`, and the build refuses that.
- **The version is final before it is tested.** The changelog is stamped and the commit tagged first, and then the tests run six times, three from each shell, against the very program that ships. One failure stops the release, and after the repair all six run again.
- **The owner gives each release its go, on the day it is cut**, after somebody else has read the text of the release. Nothing publishes by itself, and there is no build server.
- **Only forward.** An older browser throws away a profile that a newer one wrote, and with it the logins. A bad release is followed by a better one.
- **The installer is not signed**, and the README says that Windows may warn. A certificate costs money every year and takes the warning away only after many downloads.
