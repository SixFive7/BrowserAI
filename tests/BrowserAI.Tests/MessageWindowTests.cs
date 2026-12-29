// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// How a browser is tied to a profile: the walk over message-only windows, and the undocumented read it
/// rests on.
/// </summary>
/// <remarks>
/// These are properties of Windows and need no browser. A probe process publishes the window in a
/// browser's place, because window classes are per process and any program may register
/// <c>Chrome_MessageWindow</c>. That is also why a window alone never decides anything.
/// </remarks>
internal sealed class MessageWindowTests
{
    /// <summary>
    /// The class a real Chromium publishes, taken from the product so that a rename there is followed here.
    /// </summary>
    private static string SingletonClass => MessageWindows.ChromiumSingletonClass;

    [Test]
    public async Task ACrossProcessReadGetsTheRealNameFromAWindowThatSuppressesWmGetText()
    {
        using var scratch = await ScratchDirectory.CreateAsync("window-bypass");
        using var scope = new JobObjectScope();

        // A GUID, so that the string read back cannot have come from anywhere else on the machine.
        var name = $"BrowserAI-bypass-{Guid.NewGuid():D}";

        var report = await PlantedProbe.PublishWindowAsync(
            scope,
            ProbeExecutable,
            scratch.Path,
            className: $"BrowserAI_Probe_{Guid.NewGuid():N}",
            title: name,
            suppress: true);

        var window = (nint)(long)report["window"]!;

        // The probe's own reads go through its window procedure, which answers empty. Without this a window
        // that answered normally would pass the test.
        await Assert.That((string?)report["sameProcessGetWindowText"]).IsEmpty();
        await Assert.That((string?)report["sameProcessSendMessage"]).IsEmpty();
        await Assert.That((bool?)report["suppressing"]).IsTrue();

        var crossProcess = MessageWindows.WindowText(window);

        // The window suppresses WM_GETTEXT, so a read through the message queue would come back empty. Getting
        // the name shows that the queue was bypassed.
        await Assert.That(crossProcess).IsEqualTo(name);

        // The fallback agrees.
        await Assert.That(MessageWindows.InternalWindowText(window)).IsEqualTo(name);
        await Assert.That(MessageWindows.TitleOf(window)).IsEqualTo(name);
    }

    /// <summary>The two title APIs agree about every message window on this machine.</summary>
    /// <remarks>
    /// A window that goes or changes its title between two reads is not a disagreement between the APIs. So
    /// a window on which they differ is read again in the reverse order. A real disagreement is stable and
    /// fails; a window that moved changes at least one answer, and is counted beside the failure.
    /// </remarks>
    [Test]
    public async Task TheTwoTitleApisAgreeOnEveryMessageWindowOnThisMachine()
    {
        using var scratch = await ScratchDirectory.CreateAsync("window-agreement");
        using var scope = new JobObjectScope();

        // One window of our own, so that the comparison is never over nothing.
        var name = $@"C:\BrowserAI-agreement-{Guid.NewGuid():N}";
        _ = await PlantedProbe.PublishWindowAsync(scope, ProbeExecutable, scratch.Path, SingletonClass, name);

        var walk = MessageWindows.Walk(SingletonClass);
        var divergences = new List<string>();
        var moved = new List<string>();
        var named = 0;

        foreach (var window in walk.Windows)
        {
            var documented = MessageWindows.WindowText(window.Handle);
            var fallback = MessageWindows.InternalWindowText(window.Handle);

            if (documented.Length is not 0)
            {
                named++;
            }

            if (string.Equals(documented, fallback, StringComparison.Ordinal))
            {
                continue;
            }

            // In the reverse order: with the same API first both times, a title that is being cleared could look
            // stable to the call that runs after the change.
            var fallbackAgain = MessageWindows.InternalWindowText(window.Handle);
            var documentedAgain = MessageWindows.WindowText(window.Handle);

            var stable = string.Equals(documented, documentedAgain, StringComparison.Ordinal)
                && string.Equals(fallback, fallbackAgain, StringComparison.Ordinal);

            var evidence = $"{window.Handle:X}: GetWindowTextW='{documented}'/'{documentedAgain}' InternalGetWindowText='{fallback}'/'{fallbackAgain}'";

            if (stable)
            {
                divergences.Add(evidence);
            }
            else
            {
                moved.Add(evidence);
            }
        }

        await Assert.That(string.Join(Environment.NewLine, divergences)).IsEmpty()
            .Because($"{moved.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} window(s) changed under the read and were not counted as API disagreements");

        await Assert.That(walk.Truncated).IsFalse();

        // Not vacuous: the walk found windows, and at least ours had a name.
        await Assert.That(walk.Windows.Count).IsGreaterThan(0);
        await Assert.That(named).IsGreaterThan(0);

        // The positive control: nothing is tearing our own window down, so all reads of it agree.
        var ours = walk.Windows
            .Where(window => string.Equals(MessageWindows.WindowText(window.Handle), name, StringComparison.Ordinal))
            .ToList();

        await Assert.That(ours.Count).IsEqualTo(1);
        await Assert.That(MessageWindows.InternalWindowText(ours[0].Handle)).IsEqualTo(name);
        await Assert.That(MessageWindows.WindowText(ours[0].Handle)).IsEqualTo(name);
        await Assert.That(MessageWindows.InternalWindowText(ours[0].Handle)).IsEqualTo(name);
    }

    [Test]
    public async Task EnumWindowsFindsNoMessageWindowsAtAllWhileTheWalkFindsThem()
    {
        using var scratch = await ScratchDirectory.CreateAsync("window-enumwindows");
        using var scope = new JobObjectScope();

        var name = $@"C:\BrowserAI-enumwindows-{Guid.NewGuid():N}";
        var report = await PlantedProbe.PublishWindowAsync(scope, ProbeExecutable, scratch.Path, SingletonClass, name);

        // Two windows in one probe process: the message-only one has HWND_MESSAGE as its parent, and the
        // control has none.
        var messageOnly = (nint)(long)report["window"]!;
        var control = (nint)(long)report["topLevelWindow"]!;
        var controlClass = (string?)report["topLevelClassName"];

        var topLevel = TopLevelWindows.All();
        var throughEnumWindows = topLevel.Count(window =>
            string.Equals(TopLevelWindows.ClassNameOf(window), SingletonClass, StringComparison.Ordinal));

        var walk = MessageWindows.Walk(SingletonClass);

        // Enumerating every window and filtering by class finds nothing, without an error, so every sweep
        // built on it would report a clean machine.
        await Assert.That(throughEnumWindows).IsEqualTo(0);
        await Assert.That(walk.Windows.Count).IsGreaterThan(0);
        await Assert.That(walk.Windows.Any(found => found.Handle == messageOnly)).IsTrue();

        // The positive control: EnumWindows returns the probe's top-level window, which is never shown, and
        // not the message-only one. A count of windows would depend on the desktop the suite runs on.
        await Assert.That(topLevel.Contains(control)).IsTrue();
        await Assert.That(topLevel.Contains(messageOnly)).IsFalse();

        // The class filter works: our control window carries the class the probe registered. That class name
        // holds a GUID, because several tests publish a probe window at once.
        await Assert.That(topLevel.Count(window =>
            string.Equals(TopLevelWindows.ClassNameOf(window), controlClass, StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task TheExactTitleProbeMatchesOnlyTheSpellingWindowsItselfMatches()
    {
        using var scratch = await ScratchDirectory.CreateAsync("window-exact-title");
        using var scope = new JobObjectScope();

        // A path, because that is what a browser publishes.
        var directory = Path.Combine(scratch.Path, $"profile-{Guid.NewGuid():N}");
        var report = await PlantedProbe.PublishWindowAsync(scope, ProbeExecutable, scratch.Path, SingletonClass, directory);
        var expected = (nint)(long)report["window"]!;

        // Casing does not matter. A trailing separator, forward slashes and a longer title do not match.
        await Assert.That(MessageWindows.FindExactly(SingletonClass, directory)).IsEqualTo(expected);
        await Assert.That(MessageWindows.FindExactly(SingletonClass, directory.ToUpperInvariant())).IsEqualTo(expected);
        await Assert.That(MessageWindows.FindExactly(SingletonClass, char.ToLowerInvariant(directory[0]) + directory[1..])).IsEqualTo(expected);
        await Assert.That(MessageWindows.FindExactly(SingletonClass, directory + '\\')).IsEqualTo(nint.Zero);
        await Assert.That(MessageWindows.FindExactly(SingletonClass, directory.Replace('\\', '/'))).IsEqualTo(nint.Zero);
        await Assert.That(MessageWindows.FindExactly(SingletonClass, directory + "x")).IsEqualTo(nint.Zero);

        // The class is mandatory: a wrong one finds nothing, without an error.
        await Assert.That(MessageWindows.FindExactly("BrowserAI_NoSuchClass", directory)).IsEqualTo(nint.Zero);

        // The pid the window resolves to is the probe's own, which is what ties a browser to a profile.
        await Assert.That(MessageWindows.ProcessIdOf(expected)).IsEqualTo((int)report["pid"]!);
    }

    /// <summary>
    /// A window that goes away between two steps of the walk makes it start again. It keeps nothing of the
    /// round that broke, and says that it gave up when every round breaks.
    /// </summary>
    /// <remarks>
    /// The answers are scripted, because a real window would have to die in the microseconds between two
    /// steps. <see cref="ARealWalkFindsBothWindowsAndIsToldWhenItsPlaceHasGone"/> holds that Windows gives them.
    /// </remarks>
    /// <param name="lost">How many rounds lose their place, from the first one on.</param>
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(MessageWindows.RestartBudget)]
    [Arguments(MessageWindows.RestartBudget + 1)]
    public async Task AWalkThatLosesItsPlaceStartsAgainUntilItsBudgetIsUsedUp(int lost)
    {
        const nint GoesAway = 0x10;
        const nint Stays = 0x20;
        const nint StaysToo = 0x30;

        var asked = new List<nint>();
        var round = 0;

        var walk = MessageWindows.Walk(previous =>
        {
            asked.Add(previous);

            // A walk that never ends would hold the whole run here.
            if (asked.Count > 100)
            {
                throw new InvalidOperationException("The walk goes on after every round it may make.");
            }

            round += previous is 0 ? 1 : 0;

            return (round <= lost, previous) switch
            {
                (true, 0) => (GoesAway, 0),
                (true, _) => (0, MessageWindows.ErrorInvalidWindowHandle),
                (false, 0) => (Stays, 0),
                (false, Stays) => (StaysToo, 0),
                _ => (0, 0),
            };
        });

        var gaveUp = lost > MessageWindows.RestartBudget;
        var broken = Enumerable.Repeat($"0, {GoesAway}", lost);

        await Assert.That(string.Join(", ", walk.Windows.Select(static window => window.Handle)))
            .IsEqualTo(gaveUp ? string.Empty : $"{Stays}, {StaysToo}")
            .Because("a round that lost its place gives no window, and a whole one gives each window once");
        await Assert.That(walk.Restarts).IsEqualTo(gaveUp ? MessageWindows.RestartBudget : lost);
        await Assert.That(walk.Truncated).IsEqualTo(gaveUp);
        await Assert.That(string.Join(", ", asked))
            .IsEqualTo(string.Join(", ", gaveUp ? broken : broken.Append($"0, {Stays}, {StaysToo}")))
            .Because("every round begins at the first window again");
    }

    /// <summary>
    /// The same walk over real windows: it finds two of one class, and still the one that stays when the other
    /// has gone. Windows answers a question from a window that has gone with the error the walk looks for.
    /// </summary>
    [Test]
    public async Task ARealWalkFindsBothWindowsAndIsToldWhenItsPlaceHasGone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("window-churn");
        using var stays = new JobObjectScope();
        using var goes = new JobObjectScope();

        var stable = await PublishAsync(stays, scratch.Path);
        var leaving = await PublishAsync(goes, scratch.Path);
        var both = MessageWindows.Walk(SingletonClass);

        await Assert.That(both.Truncated).IsFalse();
        await Assert.That(both.Windows.Count(window => window.Handle == stable)).IsEqualTo(1);
        await Assert.That(both.Windows.Count(window => window.Handle == leaving)).IsEqualTo(1);

        // The control: a question from a window that is there gives no such error.
        await Assert.That(MessageWindows.Next(SingletonClass, leaving).Error).IsNotEqualTo(MessageWindows.ErrorInvalidWindowHandle);

        goes.Dispose();
        await BackgroundServerRig.WaitUntilAsync(
            () => MessageWindows.ProcessIdOf(leaving) is 0,
            "the window whose process was ended is still there");

        var (next, error) = MessageWindows.Next(SingletonClass, leaving);

        await Assert.That(next).IsEqualTo(nint.Zero);
        await Assert.That(error).IsEqualTo(MessageWindows.ErrorInvalidWindowHandle);

        var after = MessageWindows.Walk(SingletonClass);

        await Assert.That(after.Truncated).IsFalse();
        await Assert.That(after.Windows.Count(window => window.Handle == stable)).IsEqualTo(1);
        await Assert.That(after.Windows.Count(window => window.Handle == leaving)).IsEqualTo(0);
    }

    /// <summary>Publishes a window of the singleton's class in a process of its own, and gives its handle.</summary>
    private static async Task<nint> PublishAsync(JobObjectScope scope, string workingDirectory)
    {
        var report = await PlantedProbe.PublishWindowAsync(
            scope,
            ProbeExecutable,
            workingDirectory,
            SingletonClass,
            $@"C:\BrowserAI-walk-{Guid.NewGuid():N}");

        return (nint)(long)report["window"]!;
    }

    private static string ProbeExecutable { get; } = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");
}
