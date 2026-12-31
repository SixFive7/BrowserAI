// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The suite's own pack through its real <c>Setup.exe</c> and <c>Update.exe</c>: what an install and
/// an uninstall do to the data root, to the PC and to a person's own BrowserAI.
/// </summary>
/// <remarks>
/// <para>
/// The pack has an id and a title of its own, and the installer that ships is never run here. Velopack
/// keeps one Add/Remove key per pack id and one Start Menu shortcut per title, whatever the install
/// root: an install rewrites both, and its uninstall deletes them. Under the shipping names this suite
/// would take a person's entries away.
/// </para>
/// <para>
/// The hooks inherit the installer's environment, so every <c>Setup.exe</c> and every <c>Update.exe</c> is
/// handed scratch folders for the data root and for the AI apps' settings (<see cref="InstalledPlace"/>).
/// Without them a real installer would write the person's own settings. They are handed to those two
/// programs alone and never set for this process, so no other test's BrowserAI can inherit them, and other
/// tests run beside these.
/// </para>
/// <para>
/// The key holds these tests apart from each other. They share what Velopack and the hooks keep once per
/// pack or once per person: the uninstall entry, the Start Menu shortcut, the toasts' activator and the link
/// scheme of the suite's pack, and the person's <c>PATH</c>.
/// </para>
/// </remarks>
[NotInParallel("installer")]
internal sealed partial class RealInstallerTests
{
    /// <summary>
    /// A second install over the same root replaces the install root and leaves the data root as it was,
    /// byte for byte, and an uninstall takes back all that the hooks put on the PC.
    /// </summary>
    [Test]
    [Property("Ring", "Installed")]
    public async Task InstallingTwiceOverOneRootLeavesTheDataRootByteIdentical()
    {
        var setup = await SuiteEnvironment.RequireReleaseInstallerAsync();

        using var installRoot = await ScratchDirectory.CreateUnderProfileAsync("real-install");
        using var dataRoot = await ScratchDirectory.CreateUnderProfileAsync("real-install-data");
        using var clientConfig = await ScratchDirectory.CreateAsync("real-install-client");
        using var logs = await ScratchDirectory.CreateAsync("real-install-logs");
        using var feed = await ScratchDirectory.CreateAsync("real-install-feed");

        var paths = new LocalAppDataPaths(dataRoot.Path);
        var planted = await PlantAsync(paths);

        // The scratch folders of every app's settings, the data root and an empty update feed. The install
        // hook reads the three once and writes them into the task's action.
        var place = new InstalledPlace(installRoot.Path, dataRoot.Path, feed.Path, await ScratchHomes.CreateAsync(clientConfig.Path));

        using var underWay = ReleaseLayout.InstallingInto(installRoot.Path);

        // What a person's own install has, read before anything runs and compared at the end. Absent is a
        // good state too, and must still be absent then.
        var realKeyBefore = ReadUninstallKey($@"{ReleaseLayout.UninstallKeyPath}\{ReleaseLayout.PackId}");

        var startMenuBefore = await ReadStartMenuShortcutsAsync();

        // The install hook writes the person's real PATH, because a hook cannot be handed another one.
        var pathBefore = RegistryUserPathStore.User.Read();

        try
        {
            await InstallTwiceAndUninstall(setup, place, logs, planted);
        }
        finally
        {
            // In a finally, so that a red test leaves nothing behind for the next run.
            await ReclaimAsync(place);
        }

        // The person's own entry is what it was, or still absent.
        var realKeyAfter = ReadUninstallKey($@"{ReleaseLayout.UninstallKeyPath}\{ReleaseLayout.PackId}");

        await Assert.That(realKeyAfter).IsEqualTo(realKeyBefore);

        var startMenuAfter = await ReadStartMenuShortcutsAsync();

        // No BrowserAI shortcut points into this test's scratch root, which a shared title would cause.
        var repointed = startMenuAfter
            .Where(shortcut => PackComparison.Mentions(shortcut.Value, installRoot.Path))
            .Select(shortcut => shortcut.Key)
            .Order(StringComparer.Ordinal);

        await Assert.That(string.Join(", ", repointed)).IsEmpty();

        // The suite's own shortcut went with its uninstall.
        await Assert.That(startMenuAfter.ContainsKey($"{ReleaseLayout.TestPackTitle}.lnk")).IsFalse();

        // The shortcuts are what they were, byte for byte.
        await Assert.That(Describe(startMenuAfter)).IsEqualTo(Describe(startMenuBefore));

        // So is the person's PATH, its text and its kind.
        await Assert.That(RegistryUserPathStore.User.Read()).IsEqualTo(pathBefore);
    }

    /// <summary>Every <c>BrowserAI*.lnk</c> directly under the person's Start Menu programs, by file name, with its bytes.</summary>
    /// <remarks>
    /// The bytes and no resolved target, which would need COM: a shortcut holds its target's path as text,
    /// so <see cref="PackComparison.Mentions"/> finds one that points into a scratch root.
    /// </remarks>
    private static async Task<Dictionary<string, byte[]>> ReadStartMenuShortcutsAsync()
    {
        var found = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var programs = ReleaseLayout.StartMenuPrograms;

        if (!Directory.Exists(programs))
        {
            return found;
        }

        foreach (var file in Directory.EnumerateFiles(programs, "BrowserAI*.lnk", SearchOption.TopDirectoryOnly))
        {
            try
            {
                found[Path.GetFileName(file)] = await File.ReadAllBytesAsync(file);
            }
#pragma warning disable CA1031 // A shortcut that cannot be read is recorded as unreadable, not dropped from the comparison.
            catch (IOException)
#pragma warning restore CA1031
            {
                found[Path.GetFileName(file)] = Encoding.UTF8.GetBytes("<unreadable>");
            }
        }

        return found;
    }

    /// <summary>A shortcut set as one comparable string, with the name and the SHA-256 of each, so that a failure names what moved.</summary>
    private static string Describe(Dictionary<string, byte[]> shortcuts) =>
        shortcuts.Count == 0
            ? "<none>"
            : string.Join(
                "\n",
                shortcuts
                    .OrderBy(shortcut => shortcut.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(shortcut => $"{shortcut.Key}\t{Convert.ToHexString(SHA256.HashData(shortcut.Value))}"));

    /// <summary>Reads both of a launched child's output pipes to their end.</summary>
    private static Task DrainAsync(LaunchedProcess process) =>
        Task.WhenAll(process.StandardOutput.CopyToAsync(Stream.Null), process.StandardError.CopyToAsync(Stream.Null));

    /// <summary>
    /// The two windows Windows' input framework makes in a process on a desktop with no taskbar. They are
    /// not BrowserAI's.
    /// </summary>
    private static readonly string[] InputIndicatorClasses = ["UAC_InputIndicatorOverlayWnd", "UAC Input Indicator"];

    /// <summary>Writes a line to the test's own output, for what a green run has to tell too.</summary>
    private static Task SayAsync(string line) => TestContext.Current?.OutputWriter.WriteLineAsync(line) ?? Task.CompletedTask;

    /// <summary>
    /// Two installs of one pack id into two roots share one Add/Remove key, and uninstalling either root
    /// deletes it, also the root the key does not name.
    /// </summary>
    /// <remarks>
    /// Velopack 1.2.158 makes the key from the pack id alone (<c>registry.rs</c>) and deletes it without
    /// comparing <c>InstallLocation</c>. That is why the suite's pack needs an id of its own.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task TwoRootsOfOnePackIdShareOneUninstallKeyAndEitherUninstallDeletesIt()
    {
        var setup = await SuiteEnvironment.RequireReleaseInstallerAsync();

        using var namedRootFirst = await ScratchDirectory.CreateUnderProfileAsync("two-roots-1a");
        using var namedRootSecond = await ScratchDirectory.CreateUnderProfileAsync("two-roots-1b");
        using var otherRootFirst = await ScratchDirectory.CreateUnderProfileAsync("two-roots-2a");
        using var otherRootSecond = await ScratchDirectory.CreateUnderProfileAsync("two-roots-2b");
        using var dataRoot = await ScratchDirectory.CreateUnderProfileAsync("two-roots-data");
        using var clientConfig = await ScratchDirectory.CreateAsync("two-roots-client");
        using var logs = await ScratchDirectory.CreateAsync("two-roots-logs");

        // The hooks set BrowserAI up in every app and write a record, so both go to scratch.
        var homes = await ScratchHomes.CreateAsync(clientConfig.Path);

        // Four roots with the data root and the apps' settings in common, and no update feed.
        var roots = new[] { namedRootFirst, namedRootSecond, otherRootFirst, otherRootSecond }
            .Select(root => new InstalledPlace(root.Path, dataRoot.Path, UpdateFeed: null, homes))
            .ToList();

        using var firstUnderWay = ReleaseLayout.InstallingInto(namedRootFirst.Path);
        using var secondUnderWay = ReleaseLayout.InstallingInto(namedRootSecond.Path);
        using var thirdUnderWay = ReleaseLayout.InstallingInto(otherRootFirst.Path);
        using var fourthUnderWay = ReleaseLayout.InstallingInto(otherRootSecond.Path);

        var realKeyBefore = ReadUninstallKey($@"{ReleaseLayout.UninstallKeyPath}\{ReleaseLayout.PackId}");
        var startMenuBefore = await ReadStartMenuShortcutsAsync();
        var pathBefore = RegistryUserPathStore.User.Read();
        var realTaskBefore = await StoredTasks.DefinitionOfAsync(RealSignInTask);

        try
        {
            // The root the key names goes first, and then the root it does not name.
            await InstallTwoRootsAndUninstall(setup, roots[0], roots[1], uninstallTheNamedRootFirst: true, logs.Path);
            await InstallTwoRootsAndUninstall(setup, roots[2], roots[3], uninstallTheNamedRootFirst: false, logs.Path);
        }
        finally
        {
            foreach (var root in roots)
            {
                await ReclaimAsync(root);
            }
        }

        // The person's own entry and Start Menu are what they were, byte for byte.
        await Assert.That(ReadUninstallKey($@"{ReleaseLayout.UninstallKeyPath}\{ReleaseLayout.PackId}")).IsEqualTo(realKeyBefore);
        await Assert.That(Describe(await ReadStartMenuShortcutsAsync())).IsEqualTo(Describe(startMenuBefore));
        await Assert.That(ReadUninstallKey(ReleaseLayout.TestUninstallKey)).IsEqualTo("<absent>");

        // So is the PATH, after four installs and four uninstalls.
        await Assert.That(RegistryUserPathStore.User.Read()).IsEqualTo(pathBefore);

        // And the sign-in task of the person's own install, whether or not there is one.
        await Assert.That(await StoredTasks.DefinitionOfAsync(RealSignInTask)).IsEqualTo(realTaskBefore);
    }

    /// <summary>The sign-in task of a person's own install: the shipping pack id in the default install root.</summary>
    private static string RealSignInTask { get; } = SignInTask.NameFor(
        ReleaseLayout.PackId,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ReleaseLayout.PackId));

    /// <summary>One order of the two roots.</summary>
    /// <param name="setup">The suite's installer.</param>
    /// <param name="first">The root installed first.</param>
    /// <param name="second">The root installed second, which the key ends up naming.</param>
    /// <param name="uninstallTheNamedRootFirst">Whether the first uninstall is of the root the key names.</param>
    /// <param name="logs">Where Velopack's own logs go.</param>
    private static async Task InstallTwoRootsAndUninstall(
        string setup,
        InstalledPlace first,
        InstalledPlace second,
        bool uninstallTheNamedRootFirst,
        string logs)
    {
        var order = uninstallTheNamedRootFirst ? "named-first" : "other-first";

        await Assert.That(await InstallAsync(setup, first, Path.Combine(logs, $"{order}-install-1.log"))).IsEqualTo(0);
        await Assert.That(InstallLocationOfTheTestKey()).IsEqualTo(Normalised(first.InstallRoot));

        // The second install rewrites the one key. The first root is still a complete install that no entry
        // points at.
        await Assert.That(await InstallAsync(setup, second, Path.Combine(logs, $"{order}-install-2.log"))).IsEqualTo(0);
        await Assert.That(InstallLocationOfTheTestKey()).IsEqualTo(Normalised(second.InstallRoot));
        await Assert.That(IsACompleteInstall(first)).IsTrue();

        // Each root put its own folder on the PATH, and an uninstall takes off its own alone, which keeps
        // the suite's pack away from a person's entry.
        await Assert.That(PathEntriesNaming(first.Current)).IsEqualTo(1).Because(first.HowTheHookEnded);
        await Assert.That(PathEntriesNaming(second.Current)).IsEqualTo(1).Because(second.HowTheHookEnded);

        // Each root registered a sign-in task of its own, for the data root and the folders the installer
        // named.
        await Assert.That(await SignInCommandOfAsync(first)).IsEqualTo(first.App).Because(first.HowTheHookEnded);
        await Assert.That(await SignInCommandOfAsync(second)).IsEqualTo(second.App).Because(second.HowTheHookEnded);

        var (goesFirst, staysBehind) = uninstallTheNamedRootFirst ? (second, first) : (first, second);

        await Assert.That(await UninstallAsync(goesFirst)).IsEqualTo(0);
        await TheInstallRootWentAsync(goesFirst.InstallRoot);

        // Either uninstall deletes the one key, while the other root still holds a complete install.
        await Assert.That(ReadUninstallKey(ReleaseLayout.TestUninstallKey)).IsEqualTo("<absent>");
        await Assert.That(IsACompleteInstall(staysBehind)).IsTrue();

        // The PATH lost the uninstalled root's entry and kept the other's.
        await Assert.That(PathEntriesNaming(goesFirst.Current)).IsEqualTo(0).Because(goesFirst.HowTheHookEnded);
        await Assert.That(PathEntriesNaming(staysBehind.Current)).IsEqualTo(1);

        // So did the scheduler.
        await Assert.That(await SignInCommandOfAsync(goesFirst)).IsNull().Because(goesFirst.HowTheHookEnded);
        await Assert.That(await SignInCommandOfAsync(staysBehind)).IsNotNull();

        // The root left behind still uninstalls cleanly, with no key to find.
        await Assert.That(await UninstallAsync(staysBehind)).IsEqualTo(0);
        await TheInstallRootWentAsync(staysBehind.InstallRoot);
        await Assert.That(ReadUninstallKey(ReleaseLayout.TestUninstallKey)).IsEqualTo("<absent>");
        await Assert.That(PathEntriesNaming(staysBehind.Current)).IsEqualTo(0).Because(staysBehind.HowTheHookEnded);
        await Assert.That(await SignInCommandOfAsync(staysBehind)).IsNull().Because(staysBehind.HowTheHookEnded);
    }

    /// <summary>
    /// The command the suite's sign-in task for one root starts, as the scheduler stored it, or
    /// <see langword="null"/> when there is no such task.
    /// </summary>
    /// <remarks>The arguments are compared here too: a command alone would pass a task that starts something else.</remarks>
    private static async Task<string?> SignInCommandOfAsync(InstalledPlace place)
    {
        if (await StoredTaskOfAsync(place.TaskName) is not { } task)
        {
            return null;
        }

        return task.Arguments == place.TaskAction
            ? task.Command
            : $"<a task whose arguments are '{task.Arguments}'>";
    }

    /// <summary>One install of the suite's pack: where it is, and the three settings its installer is handed.</summary>
    /// <param name="InstallRoot">The scratch install root, under the profile.</param>
    /// <param name="DataRoot">The scratch data root.</param>
    /// <param name="UpdateFeed">The folder the install looks for updates in, or <see langword="null"/> to name none.</param>
    /// <param name="Homes">The scratch folders of every AI app's settings.</param>
    private sealed record InstalledPlace(string InstallRoot, string DataRoot, string? UpdateFeed, ScratchHomes Homes)
    {
        /// <summary>
        /// The environment of <c>Setup.exe</c> and <c>Update.exe</c>, on top of this process's own. The hooks
        /// inherit it from them.
        /// </summary>
        /// <remarks>
        /// The uninstall needs it as well. Its hook falls back on what the install saved beside itself, and an
        /// install that stopped half way may have saved nothing: the hook would then open its log in the
        /// person's own data root.
        /// </remarks>
        public Dictionary<string, string?> Variables => new()
        {
            [AppHomes.InstallerVariable] = Homes.Homes.InstallerValue,
            [BrowserAiPaths.AppRootOverride] = DataRoot,

            // Taken out when the test names no feed, so that one this run was started with does not count.
            [UpdateConfiguration.FeedVariable] = UpdateFeed,
        };

        /// <summary>The folder of the application, which the hooks put on the PATH.</summary>
        public string Current => Path.Combine(InstallRoot, RegistrationTarget.CurrentDirectoryName);

        /// <summary>The one executable, in <c>current\</c>.</summary>
        public string App => Path.Combine(Current, RegistrationTarget.AppFileName);

        /// <summary>The install's own updater, which is its uninstaller too.</summary>
        public string UpdateExe => Path.Combine(InstallRoot, Program.UpdaterFileName);

        /// <summary>The task the install hook registers.</summary>
        public string TaskName => SignInTask.NameFor(ReleaseLayout.TestPackId, InstallRoot);

        /// <summary>The task's action, as the install hook writes it from the installer's settings.</summary>
        public string TaskAction => SignInTask.ArgumentsFor(DataRoot, UpdateFeed, Homes.Homes);

        /// <summary>The command and the arguments an AI app starts BrowserAI with, as <see cref="Spelled"/> writes them.</summary>
        public string RelayCommand => Spelled([App, RegistrationTarget.McpArgument, SignInTask.DataRootArgument, DataRoot]);

        /// <summary>The background's pipe, for this install and this data root.</summary>
        public string Pipe => BackgroundPipe.NameFor(InstallRoot, DataRoot);

        /// <summary>The background's record.</summary>
        public string Record => BackgroundRecord.PathFor(DataRoot, Pipe);

        /// <summary>Where the hooks, the background and the relays of this data root write their logs.</summary>
        public string LogDirectory => new LocalAppDataPaths(DataRoot).LogDirectory;

        /// <summary>
        /// Velopack's own line when it ended the last hook of this place at its limit, or <see langword="null"/> for a
        /// hook that ran to its end.
        /// </summary>
        public string? EndedHook { get; set; }

        /// <summary>How the last hook of this place ended, for a failure message about something that a hook does.</summary>
        public string HowTheHookEnded => EndedHook is { } line
            ? $"Velopack ended the last hook of this install at its limit, so what the hook had not done yet is not done: {line}"
            : "Velopack let the last hook of this install run to its end";

        /// <summary>Whether a background of this install runs: its record names a live process, or its pipe is there.</summary>
        public async Task<bool> BackgroundRunsAsync() =>
            (await BackgroundRecord.ReadAsync(Record) is { Ended: null } record && ProcessIdentity.IsAlive(record.ProcessId, record.CreatedFileTime))
            || PipeState.HasFreeInstanceNow(Pipe);
    }

    /// <summary>
    /// Installs the suite's pack silently into a place, and gives the exit code of <c>Setup.exe</c>. After a 0 the
    /// install has its task, or this fails with why not (<see cref="InstalledTask"/>).
    /// </summary>
    /// <param name="setup">The suite's installer.</param>
    /// <param name="place">Where it goes, and what the installer is handed.</param>
    /// <param name="log">The file Velopack writes its own log to.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> InstallAsync(string setup, InstalledPlace place, string log)
    {
        var before = (await WhatTheHooksSaidOfTheTaskAsync(place)).Length;
        var exitCode = await RunAsync(setup, ["--silent", "--log", log, "--installto", place.InstallRoot], place);

        if (exitCode is 0)
        {
            var setupSaid = await TestFiles.ReadSharedAsync(log);
            var hookSaid = (await WhatTheHooksSaidOfTheTaskAsync(place)).Skip(before).LastOrDefault();

            await NoteHowTheHookEndedAsync(place, "install", setupSaid);

            await InstalledTask.EnsureAsync(
                place.TaskName,
                await PatientScheduler.StateOfAsync(place.TaskName),
                hookSaid,
                await SignInTask.SavedDefinitionAsync(place.InstallRoot),
                $"{setupSaid}{Environment.NewLine}{place.HowTheHookEnded}",
                PatientScheduler.Real);

            if (hookSaid is not null && InstalledTask.SaysTooLate(hookSaid))
            {
                await SayAsync($"The scheduler was too late for the install hook, so the test looked after the task itself. The hook said: {hookSaid}");
            }
        }

        return exitCode;
    }

    /// <summary>
    /// What Velopack 1.2.161 logs when a hook is still running at its limit: 30 seconds for an install, 60 for an uninstall.
    /// It ends the hook then, and the install or the uninstall goes on and ends with 0.
    /// </summary>
    private const string EndedAtItsLimit = "Process timed out after ";

    /// <summary>
    /// Notes with a place whether Velopack ended its last hook, and writes it to the output. A busy PC can bring that about,
    /// and the exit code does not tell.
    /// </summary>
    /// <param name="place">The install.</param>
    /// <param name="hook">What the hook is called, for the output.</param>
    /// <param name="velopackSaid">What Velopack logged of that hook, and of no earlier one.</param>
    private static async Task NoteHowTheHookEndedAsync(InstalledPlace place, string hook, string velopackSaid)
    {
        place.EndedHook = velopackSaid.Split('\n').FirstOrDefault(line => line.Contains(EndedAtItsLimit, StringComparison.Ordinal))?.TrimEnd('\r');

        if (place.EndedHook is { } line)
        {
            await SayAsync($"Velopack ended the {hook} hook of {place.InstallRoot} at its limit: {line}");
        }
    }

    /// <summary>
    /// The lines that the hooks of this place wrote about its task into the installer's log, one for each install or
    /// uninstall. The task's name holds this install root's key, so they are of this test and of no other run.
    /// </summary>
    private static async Task<string[]> WhatTheHooksSaidOfTheTaskAsync(InstalledPlace place, RegistrationIntent intent = RegistrationIntent.Install) =>
        [
            .. (await VelopackLogOfAsync(ReleaseLayout.TestPackId))
                .Split('\n')
                .Where(line =>
                    line.Contains($"-- sign-in task ({intent}): ", StringComparison.Ordinal)
                    && line.Contains($"'{place.TaskName}'", StringComparison.Ordinal))
                .Select(line => line.TrimEnd('\r')),
        ];

    /// <summary>
    /// Uninstalls a place silently, and gives the exit code of its <c>Update.exe</c>. A task that the hook could not
    /// remove because the scheduler answered too late is removed here.
    /// </summary>
    /// <remarks>
    /// <c>Update.exe</c> ends with 0 whatever its hook could do. A task that stays for any other reason is left, for the
    /// test to find.
    /// </remarks>
    private static async Task<int> UninstallAsync(InstalledPlace place)
    {
        var exitCode = await RunAsync(place.UpdateExe, ["--uninstall", "--silent"], place);

        // The log is of every install of this pack, and only one of them runs at a time. So this hook is the last one in it.
        var log = await VelopackLogOfAsync(ReleaseLayout.TestPackId);
        var hook = log.LastIndexOf("Running --veloapp-uninstall hook...", StringComparison.Ordinal);

        await NoteHowTheHookEndedAsync(place, "uninstall", hook < 0 ? string.Empty : log[hook..]);

        if ((await WhatTheHooksSaidOfTheTaskAsync(place, RegistrationIntent.Uninstall)).LastOrDefault() is { } said && InstalledTask.SaysTooLate(said))
        {
            var removed = await PatientScheduler.Real.RemoveAsync(place.TaskName);

            await SayAsync($"The scheduler was too late for the uninstall hook, so the test removed the task itself: {removed.Detail} The hook said: {said}");
        }

        return exitCode;
    }

    /// <summary>
    /// The three things the hooks set in a Task Scheduler definition: the command, its arguments and what
    /// the scheduler does with a second start.
    /// </summary>
    private sealed record StoredTask(string Command, string Arguments, string InstancesPolicy)
    {
        /// <summary>A start while one runs starts nothing. The scheduler's own default, so a definition may leave it out.</summary>
        public const string IgnoreNew = "IgnoreNew";

        /// <summary>Reads the three out of a definition, as stored or as the hook saved it.</summary>
        public static StoredTask Parse(string xml)
        {
            var task = System.Xml.Linq.XDocument.Parse(xml);

            string? valueOf(string name) =>
                task.Descendants().FirstOrDefault(element => element.Name.LocalName == name)?.Value;

            return new(valueOf("Command") ?? "<no command>", valueOf("Arguments") ?? "<no arguments>", valueOf("MultipleInstancesPolicy") ?? IgnoreNew);
        }
    }

    /// <summary>What the scheduler stored for a task, or <see langword="null"/> when there is no such task.</summary>
    private static async Task<StoredTask?> StoredTaskOfAsync(string name) =>
        await StoredTasks.DefinitionOfAsync(name) is { } xml ? StoredTask.Parse(xml) : null;

    /// <summary>A command and its arguments as one comparable string, the command normalised.</summary>
    private static string Spelled(IReadOnlyList<string> parts) =>
        string.Join("\n", parts.Select((part, at) => at is 0 && Path.IsPathRooted(part) ? Normalised(part) : part));

    /// <summary>
    /// The command and arguments a scratch Claude Code configuration registers BrowserAI with, or
    /// <see langword="null"/> when it registers none.
    /// </summary>
    /// <remarks>Read as a file, because asking the client would start it.</remarks>
    private static async Task<string?> ClaudeEntryInAsync(string configDirectory)
    {
        var file = Path.Combine(configDirectory, OnboardedClientConfig.FileName);

        if (!File.Exists(file))
        {
            return null;
        }

        using var document = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(file));

        if (!document.RootElement.TryGetProperty("mcpServers", out var servers)
            || !servers.TryGetProperty(McpRegistrar.ServerName, out var entry))
        {
            return null;
        }

        var command = entry.TryGetProperty("command", out var named) ? named.GetString() : null;
        List<string> arguments = entry.TryGetProperty("args", out var listed) && listed.ValueKind is System.Text.Json.JsonValueKind.Array
            ? [.. listed.EnumerateArray().Select(argument => argument.GetString() ?? "<null>")]
            : [];

        return Spelled([command ?? "<no command>", .. arguments]);
    }

    /// <summary>
    /// The command and arguments a scratch Codex configuration registers BrowserAI with, or
    /// <see langword="null"/> when it registers none.
    /// </summary>
    /// <remarks>Codex writes a path as a TOML literal string, in single quotes, and may write another value as a basic one.</remarks>
    private static async Task<string?> CodexEntryInAsync(string codexHome)
    {
        var file = Path.Combine(codexHome, "config.toml");

        if (!File.Exists(file))
        {
            return null;
        }

        var text = await File.ReadAllTextAsync(file);
        var header = Regex.Match(text, $@"(?m)^[ \t]*\[mcp_servers\.{McpRegistrar.ServerName}\][ \t]*\r?$");

        if (!header.Success)
        {
            return null;
        }

        var rest = text[(header.Index + header.Length)..];
        var next = Regex.Match(rest, @"(?m)^[ \t]*\[");
        var table = next.Success ? rest[..next.Index] : rest;

        var command = TomlCommand().Match(table) is { Success: true } named ? TomlStrings(named.Groups["value"].Value).FirstOrDefault() : null;
        var arguments = TomlArguments().Match(table) is { Success: true } listed ? TomlStrings(listed.Groups["items"].Value) : [];

        return Spelled([command ?? "<no command>", .. arguments]);
    }

    /// <summary>Every TOML string in a value, basic or literal, in order.</summary>
    private static List<string> TomlStrings(string value) =>
        [.. TomlString().Matches(value).Select(match => match.Groups["basic"].Success
            ? Regex.Unescape(match.Groups["basic"].Value)
            : match.Groups["literal"].Value)];

    [GeneratedRegex(@"(?m)^[ \t]*command[ \t]*=[ \t]*(?<value>.+)$")]
    private static partial Regex TomlCommand();

    [GeneratedRegex(@"(?ms)^[ \t]*args[ \t]*=[ \t]*\[(?<items>.*?)\]")]
    private static partial Regex TomlArguments();

    [GeneratedRegex(@"""(?<basic>(?:[^""\\]|\\.)*)""|'(?<literal>[^']*)'")]
    private static partial Regex TomlString();

    /// <summary>The application id an install's processes run under, read from its own manifest.</summary>
    /// <remarks>
    /// <c>vpk</c> writes it there as <c>shortcutAumid</c>, and the class of the toasts' activator is
    /// derived from it. Read and not composed, so that it follows how <c>vpk</c> names it.
    /// </remarks>
    private static async Task<string> AppUserModelIdOfAsync(string installRoot)
    {
        var manifest = await TestFiles.LoadXmlAsync(Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName, "sq.version"));

        return manifest.Descendants().FirstOrDefault(element => element.Name.LocalName == "shortcutAumid")?.Value
            ?? throw new InvalidOperationException($"The manifest under '{installRoot}' names no shortcutAumid, so the toasts' activator cannot be found.");
    }

    /// <summary>
    /// What the person's own classes register as the toasts' activator for an application id: the class the
    /// id names, the class derived from it and what COM starts for it. <see langword="null"/> when neither
    /// half is there.
    /// </summary>
    private static string? ToastActivatorOf(string aumid)
    {
        var activator = ToastActivatorRegistration.ClassFor(aumid).ToString("B").ToUpperInvariant();

        using var server = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{activator}\LocalServer32");
        using var id = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"Software\Classes\AppUserModelId\{aumid}");

        var command = server?.GetValue(string.Empty) as string;
        var named = id?.GetValue(ToastActivatorRegistration.CustomActivatorValue) as string;

        return command is null && named is null
            ? null
            : $"{named ?? "<no CustomActivator>"} -> {activator}: {command ?? "<no LocalServer32>"}".ToUpperInvariant();
    }

    /// <summary>What <see cref="ToastActivatorOf"/> reads for an install's own activator.</summary>
    private static string ExpectedToastActivator(string aumid, string app)
    {
        var activator = ToastActivatorRegistration.ClassFor(aumid).ToString("B").ToUpperInvariant();

        return $"{activator} -> {activator}: {ToastActivatorRegistration.CommandFor(app)}".ToUpperInvariant();
    }

    /// <summary>The <c>InstallLocation</c> the suite pack's key names, normalised, or <c>&lt;absent&gt;</c>.</summary>
    private static string InstallLocationOfTheTestKey()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ReleaseLayout.TestUninstallKey);

        return key?.GetValue("InstallLocation") is string location ? Normalised(location) : "<absent>";
    }

    /// <summary>A path as the comparisons here need it: no trailing separator, in upper case.</summary>
    private static string Normalised(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant();

    /// <summary>Whether a root still holds the executable and its <c>Update.exe</c>.</summary>
    private static bool IsACompleteInstall(InstalledPlace place) => File.Exists(place.UpdateExe) && File.Exists(place.App);

    /// <summary>Velopack's own log for one pack id as text, the file it rotated out first.</summary>
    /// <remarks>
    /// Velopack 1.2.161 writes <c>%LOCALAPPDATA%\velopack\velopack_&lt;pack id&gt;.log</c> and rotates it to
    /// <c>.old</c>. Read with every share, because another <c>Update.exe</c> may be writing it.
    /// </remarks>
    private static async Task<string> VelopackLogOfAsync(string packId)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "velopack");
        var text = new StringBuilder();

        foreach (var name in new[] { $"velopack_{packId}.log.old", $"velopack_{packId}.log" })
        {
            var path = Path.Combine(folder, name);

            if (!File.Exists(path))
            {
                continue;
            }

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream);

            _ = text.Append(await reader.ReadToEndAsync());
        }

        return text.ToString();
    }

    /// <summary>The body of the test, so that its caller can take everything back in a finally.</summary>
    /// <param name="setup">The suite's installer.</param>
    /// <param name="place">Where the install goes, and what its installer is handed.</param>
    /// <param name="logs">Where Velopack's own logs go.</param>
    /// <param name="planted">Each planted path and the SHA-256 it held.</param>
    private static async Task InstallTwiceAndUninstall(
        string setup,
        InstalledPlace place,
        ScratchDirectory logs,
        IReadOnlyList<(string Path, string Sha256)> planted)
    {
        // A person's own install owns the shipping scheme. It is read here and never written.
        var shippingScheme = LinkSchemeOf(LinkScheme.ShippingScheme);

        // Twice: the first install only makes a root for the second one to rename aside and delete.
        var first = await InstallAsync(setup, place, Path.Combine(logs.Path, "setup-1.log"));

        await Assert.That(first).IsEqualTo(0);

        // Each install has to write a record of its own. The first one's goes, because the second leaves it as it is when
        // it cannot write.
        _ = await WhatTheHookRecordedAsync(place, RegistrationIntent.Install);

        // A virus scanner can have the record open, which was just written.
        _ = await RenameWindow.WaitOutWhereNoOwnerIsPossibleAsync(() =>
        {
            File.Delete(RegistrationRecord.PathFor(place.DataRoot));
            return true;
        });

        // In the program folder, which the second install renames aside with everything in it.
        var session = await MovedSession.LayDownAsync(Path.Combine(place.Current, "work", "one"));
        var second = await InstallAsync(setup, place, Path.Combine(logs.Path, "setup-2.log"));

        await Assert.That(second).IsEqualTo(0);

        // The control, from Velopack's own log: the root really was renamed aside. An installer that refused
        // the second install would leave the data alone for another reason.
        var setupLog = await File.ReadAllTextAsync(Path.Combine(logs.Path, "setup-2.log"));

        await Assert.That(setupLog).Contains("Renaming existing directory");

        // The hook took the session out of the renamed folder before that one was deleted.
        await Assert.That(session.IsWhole).IsTrue();

        // The one executable is there, and the server executable that no longer exists did not come back.
        await Assert.That(File.Exists(place.App)).IsTrue();
        await Assert.That(File.Exists(Path.Combine(place.Current, InstalledLayout.RetiredServerFileName))).IsFalse();

        // What the hook recorded about the AI apps. The record is in the data root, so it outlives an install
        // that deletes the install root.
        var left = await WhatTheHookRecordedAsync(place, RegistrationIntent.Install);

        await Unchanged(place.DataRoot, planted);

        // Two installs over one root put its folder on the PATH once.
        await Assert.That(PathEntriesNaming(place.Current)).IsEqualTo(1).Because(place.HowTheHookEnded);

        // What the hooks put on the PC, held together so that one run names every piece that is wrong:
        // the task as the scheduler stored it, and none under the shipping id for this root; the definition
        // beside current\, from which a person's start registers a missing task again and the only other
        // place that keeps the installer's settings; the entries in the files the real clients read; and the
        // toasts' activator.
        var task = await StoredTaskOfAsync(place.TaskName);
        var saved = Path.Combine(place.InstallRoot, SignInTask.SavedDefinitionFileName);
        var kept = File.Exists(saved) ? StoredTask.Parse(await ReadOnceOthersLetGoAsync(saved)) : null;
        var hooksOnTheTask = await WhatTheHooksSaidOfTheTaskAsync(place);
        var aumid = await AppUserModelIdOfAsync(place.InstallRoot);

        using (Assert.Multiple())
        {
            await Assert.That(task?.Command is { } command ? Normalised(command) : "<no task>").IsEqualTo(Normalised(place.App));
            await Assert.That(task?.Arguments).IsEqualTo(place.TaskAction);
            await Assert.That(task?.InstancesPolicy).IsEqualTo(StoredTask.IgnoreNew);
            await Assert.That(await StoredTasks.DefinitionOfAsync(SignInTask.NameFor(ReleaseLayout.PackId, place.InstallRoot))).IsNull();

            await Assert.That(kept?.Command is { } savedCommand ? Normalised(savedCommand) : "<no saved definition>").IsEqualTo(Normalised(place.App))
                .Because($"{place.HowTheHookEnded}. Of the task and its saved copy the hook said: {hooksOnTheTask.LastOrDefault() ?? "<nothing>"}");
            await Assert.That(kept?.Arguments).IsEqualTo(place.TaskAction);
            await Assert.That(kept?.InstancesPolicy).IsEqualTo(StoredTask.IgnoreNew);

            // Without an answer about an app its entry may be there or not, and the start below makes it.
            if (left?.Apps.Contains(TestApps.ClaudeCode.Key) is not true)
            {
                await Assert.That(await ClaudeEntryInAsync(place.Homes.ClaudeConfig)).IsEqualTo(place.RelayCommand);
            }

            if (left?.Apps.Contains(TestApps.Codex.Key) is not true)
            {
                await Assert.That(await CodexEntryInAsync(place.Homes.CodexHome)).IsEqualTo(place.RelayCommand);
            }

            await Assert.That(ToastActivatorOf(aumid)).IsEqualTo(ExpectedToastActivator(aumid, place.App)).Because(place.HowTheHookEnded);

            // The folder links' scheme is the suite pack's own, and the shipping one is untouched.
            await Assert.That(LinkSchemeOf(TestScheme)).IsEqualTo(LinkScheme.CommandFor(place.App, new InstallerSettings(place.DataRoot, null))).Because(place.HowTheHookEnded);
            await Assert.That(LinkSchemeOf(LinkScheme.ShippingScheme)).IsEqualTo(shippingScheme);
        }

        // The hook's own lines reach the installer's log, although a hook ends as soon as it is done. What each of them
        // has to say was asked for after its install.
        await Assert.That(hooksOnTheTask).Count().IsEqualTo(2).Because(place.HowTheHookEnded);

        // The hook ran out of time, and then the next start registers. So that is what counts.
        if (left is not null)
        {
            await SayAsync($"The install hook ran out of time for {string.Join(" and ", left.Apps)}, so the next start has to register: {left.Why}");
            await TheNextStartRegistersAsync(place);
        }

        // The uninstall is handed what the install was.
        await Assert.That(File.Exists(place.UpdateExe)).IsTrue();
        await Assert.That(await UninstallAsync(place)).IsEqualTo(0);
        await TheInstallRootWentAsync(place.InstallRoot);

        // An entry that the hook ran out of time for can stay, and nothing takes it out later: the program is gone. One
        // that stays for another reason fails here.
        var stays = await WhatTheHookRecordedAsync(place, RegistrationIntent.Uninstall);

        if (stays is not null)
        {
            await SayAsync($"The uninstall hook ran out of time for {string.Join(" and ", stays.Apps)}, so their entries may stay: {stays.Why}");
        }

        // A silent uninstall keeps the data root, byte for byte. A background that ran meanwhile wrote files of
        // its own there, so after one only the planted files are compared.
        if (left is null)
        {
            await Unchanged(place.DataRoot, planted);
        }
        else
        {
            await StillThere(planted);
        }

        // The uninstall hook took this install's folder off the PATH.
        await Assert.That(PathEntriesNaming(place.Current)).IsEqualTo(0).Because(place.HowTheHookEnded);

        // And everything else the install put on the PC.
        using (Assert.Multiple())
        {
            await Assert.That(await StoredTasks.DefinitionOfAsync(place.TaskName)).IsNull().Because(place.HowTheHookEnded);
            await Assert.That(File.Exists(saved)).IsFalse();

            if (stays?.Apps.Contains(TestApps.ClaudeCode.Key) is not true)
            {
                await Assert.That(await ClaudeEntryInAsync(place.Homes.ClaudeConfig)).IsNull();
            }

            if (stays?.Apps.Contains(TestApps.Codex.Key) is not true)
            {
                await Assert.That(await CodexEntryInAsync(place.Homes.CodexHome)).IsNull();
            }

            await Assert.That(ToastActivatorOf(aumid)).IsNull().Because(place.HowTheHookEnded);
            await Assert.That(LinkSchemeOf(TestScheme)).IsNull().Because(place.HowTheHookEnded);
            await Assert.That(LinkSchemeOf(LinkScheme.ShippingScheme)).IsEqualTo(shippingScheme);
        }
    }

    /// <summary>
    /// What the hooks write when RegisterAI gave no answer about any app. It has some 20 seconds in the install hook and
    /// 30 in the uninstall hook, and on a busy PC those can run out.
    /// </summary>
    private static string NothingIsKnownAfter(RegistrationIntent intent) => intent is RegistrationIntent.Uninstall
        ? "BrowserAI may still be registered with an AI app"
        : "whether an AI app points at it is not known, and BrowserAI tries again by itself, at its next start at the latest";

    /// <summary>
    /// What RegisterAI 1.0.1 says of an app that it had no time for. The first is also what the hook says of RegisterAI.
    /// </summary>
    /// <remarks>
    /// All apps share that time, one after the other. The program of an app is stopped at the end of it, or is not started
    /// when too little is left.
    /// </remarks>
    private static readonly string[] RanOutOfTime =
    [
        "did not finish in time and was stopped",
        "did not answer in time and was stopped",
        " s allowed was left",
        " s allowed had run out",
    ];

    /// <summary>What a hook had no time for. After an install BrowserAI's next start does it.</summary>
    /// <param name="Why">What the record says about it.</param>
    /// <param name="Apps">The apps, by their keys.</param>
    private sealed record LeftUndone(string Why, IReadOnlyList<string> Apps);

    /// <summary>
    /// Holds what a hook recorded about the AI apps, and gives those that it ran out of time for.
    /// </summary>
    /// <remarks>
    /// The record has one entry per app RegisterAI knows, in its order. Each is as it was asked for and names this
    /// install's executable, but for an app that ran out of time: an app that was refused for any other
    /// reason fails here. A record that says that RegisterAI ran out of time, and that nothing is known about any app, has
    /// none. One with another problem, or with a problem and an app, is neither, and fails. A hook that Velopack ended
    /// before it wrote a record has left every app undone: a record that is there then is of an earlier hook or start.
    /// </remarks>
    /// <param name="place">The install.</param>
    /// <param name="intent">Which hook ran last.</param>
    /// <returns>What is left undone, or <see langword="null"/> when every app is as it was asked for.</returns>
    private static async Task<LeftUndone?> WhatTheHookRecordedAsync(InstalledPlace place, RegistrationIntent intent)
    {
        var path = RegistrationRecord.PathFor(place.DataRoot);
        var written = File.Exists(path) ? await ReadOnceOthersLetGoAsync(path) : null;
        var apps = (await AppVariables.AppsAsync()).Select(app => app.Key).ToList();

        if (place.EndedHook is not null && (written is null || JsonNode.Parse(written)?["intent"]?.ToString() != intent.ToString()))
        {
            return new(place.HowTheHookEnded, apps);
        }

        await Assert.That(written).IsNotNull().Because($"the hook writes {path}. {place.HowTheHookEnded}");
        await Assert.That(written!).DoesNotContain(InstalledLayout.RetiredServerFileName);

        using var record = System.Text.Json.JsonDocument.Parse(written);
        var root = record.RootElement;

        await Assert.That(root.GetProperty("schemaVersion").GetInt32()).IsEqualTo(RegistrationRecord.CurrentSchemaVersion);
        await Assert.That(root.GetProperty("intent").GetString()).IsEqualTo(intent.ToString());
        await Assert.That(root.GetProperty("browserAiVersion").GetString()).IsEqualTo(PublishedSlice.BakedVersion());

        var clients = root.GetProperty("clients").EnumerateArray().ToList();
        var problem = root.GetProperty("problem").GetString();

        if (clients.Count is 0 && problem is not null && problem.Contains(NothingIsKnownAfter(intent), StringComparison.Ordinal) && problem.Contains(RanOutOfTime[0], StringComparison.Ordinal))
        {
            return new(problem, apps);
        }

        await Assert.That(problem).IsNull().Because(written);
        await Assert.That(string.Join(",", clients.Select(client => client.GetProperty("key").GetString()))).IsEqualTo(string.Join(",", apps)).Because(written);

        foreach (var client in clients)
        {
            await Assert.That(client.GetProperty("isWhatWasAskedFor").GetBoolean() || ranOutOfTime(client))
                .IsTrue()
                .Because(client.GetProperty("detail").GetString() ?? "<no detail>");
            await Assert.That(Normalised(client.GetProperty("command").GetString() ?? "<none>")).IsEqualTo(Normalised(place.App));
        }

        var late = clients.Where(ranOutOfTime).ToList();

        return late.Count is 0
            ? null
            : new(string.Join(" ", late.Select(client => client.GetProperty("error").GetString())), [.. late.Select(client => client.GetProperty("key").GetString()!)]);

        static bool ranOutOfTime(System.Text.Json.JsonElement client) =>
            client.GetProperty("error").GetString() is { } error && RanOutOfTime.Any(words => error.Contains(words, StringComparison.Ordinal));
    }

    /// <summary>The scheme the suite pack's hooks register for the folder links, never the shipping one.</summary>
    private static string TestScheme { get; } = LinkScheme.NameFor(ReleaseLayout.TestPackId)!;

    /// <summary>
    /// The command the person's own classes register for a scheme, or <see langword="null"/> when there is
    /// none.
    /// </summary>
    private static string? LinkSchemeOf(string scheme)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"Software\Classes\{scheme}\{LinkScheme.CommandKey}");

        return key?.GetValue(string.Empty) as string;
    }

    /// <summary>How many entries of the person's real PATH name a folder.</summary>
    private static int PathEntriesNaming(string folder) =>
        RegistryUserPathStore.User.Read() is { } value
            ? UserPath.Segments(value.Text).Count(segment => UserPath.Names(segment, folder))
            : 0;

    /// <summary>
    /// Takes back whatever a test left: the install, the scratch root, and what this install put on the PC.
    /// </summary>
    /// <remarks>
    /// It runs on the failure path, so it has to work after an install that half happened, and each step
    /// stands on its own. Nothing here throws, because that would replace the reason the test failed. Only
    /// the suite pack's names are ever removed.
    /// </remarks>
    private static async Task ReclaimAsync(InstalledPlace place)
    {
        var installRoot = place.InstallRoot;

        // The install's own Update.exe goes back first, or a stand-in that a test left at its path, a copy
        // of cmd.exe, would run as the uninstaller. When that fails it is not run at all.
        var theInstallersOwn = await PutTheUpdaterBackAsync(installRoot);

        if (theInstallersOwn && File.Exists(place.UpdateExe))
        {
            try
            {
                _ = await UninstallAsync(place);
            }
#pragma warning disable CA1031 // A cleanup on the failure path reports nothing and must replace no finding.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        // By target and never by name: a shortcut that names this scratch root is this test's, and one
        // matched on its name could be the person's.
        foreach (var (name, bytes) in await ReadStartMenuShortcutsAsync())
        {
            if (!PackComparison.Mentions(bytes, installRoot))
            {
                continue;
            }

            try
            {
                File.Delete(Path.Combine(ReleaseLayout.StartMenuPrograms, name));
            }
#pragma warning disable CA1031 // A cleanup on the failure path reports nothing and must replace no finding.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        // Whatever the uninstall left, and not a finding here. Velopack's own command finds nothing to remove
        // when it runs.
        var stays = await ScratchDirectory.RemoveTreeWhenReleasedAsync(installRoot, TestDefaults.ProcessHang);

        if (stays.Count is not 0)
        {
            await SayAsync($"{installRoot} could not be removed within {TestDefaults.ProcessHang}: {string.Join("; ", stays)}");
        }

        // This root's own PATH entry and no other, through the product's own remover.
        _ = UserPath.Remove(RegistryUserPathStore.User, place.Current);

        // This root's own sign-in task: its name holds the suite pack's id and this root's key.
        _ = await PatientScheduler.Real.RemoveAsync(place.TaskName);

        try
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(ReleaseLayout.TestUninstallKey, throwOnMissingSubKey: false);
        }
#pragma warning disable CA1031 // Same: the next run's capability check is what reports a key that would not go.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        // The toasts' activator is not taken back here, because no test may write under the person's own
        // classes. When the uninstall never ran, the clearance names what is left with the line that removes
        // it.
    }

    /// <summary>
    /// One uninstall entry as a comparable string: every value, its kind and its content, in a fixed order.
    /// An absent key answers <c>&lt;absent&gt;</c>, which an empty one does not.
    /// </summary>
    /// <param name="path">The key, relative to <c>HKEY_CURRENT_USER</c>.</param>
    /// <returns>Its contents.</returns>
    private static string ReadUninstallKey(string path)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(path);

        if (key is null)
        {
            return "<absent>";
        }

        var read = new StringBuilder();

        foreach (var name in key.GetValueNames().Order(StringComparer.Ordinal))
        {
            var value = key.GetValue(name, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);

            _ = read.Append(CultureInfo.InvariantCulture, $"{name}\t{key.GetValueKind(name)}\t{value}\n");
        }

        foreach (var child in key.GetSubKeyNames().Order(StringComparer.Ordinal))
        {
            _ = read.Append(CultureInfo.InvariantCulture, $"[{child}]\n");
        }

        return read.ToString();
    }

    /// <summary>The suite's pack and a pack of the same publish under the shipping names are the same package.</summary>
    /// <remarks>
    /// <para>
    /// This is what makes the tests of the suite's installer say something about the one that ships. An
    /// entry may differ only when it mentions an id, or the suite pack's title. That is a rule and no list
    /// of file names, which would go stale when upstream adds one.
    /// </para>
    /// <para>
    /// The shipping title does not count, because every binary in the package carries the word: with it
    /// nothing could fail.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task TheSuitesPackAndTheShippingPackDifferOnlyWhereTheIdAppears()
    {
        _ = await SuiteEnvironment.RequireReleaseInstallerAsync();

        // `New-Release.ps1 -TestPackOnly` packs the same publish once more under the shipping id. The last
        // release's own package would come from another publish.
        var mine = ReleaseLayout.FullPackage(test: true);

        await Assert.That(mine is null ? "no test .nupkg" : string.Empty).IsEmpty();

        var shipping = ReleaseLayout.ShippingTwinOf(mine!);

        await Assert.That(shipping is null ? $"no shipping-id package of {mine!.Name}'s version under {ReleaseLayout.TwinDirectory} or {ReleaseLayout.Directory}" : string.Empty)
            .IsEmpty();

        var left = await PackComparison.EntriesAsync(shipping!.FullName, ReleaseLayout.PackId);
        var right = await PackComparison.EntriesAsync(mine!.FullName, ReleaseLayout.TestPackId);

        // The same files, once the id is taken out of their names.
        await Assert.That(string.Join(", ", left.Keys.Except(right.Keys).Order(StringComparer.Ordinal))).IsEmpty();
        await Assert.That(string.Join(", ", right.Keys.Except(left.Keys).Order(StringComparer.Ordinal))).IsEmpty();

        var (differing, offenders) = PackComparison.Compare(left, right);

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The control: the id is in there somewhere, so something has to differ.
        await Assert.That(differing).IsGreaterThan(0);
    }

    /// <summary>The suite's installer carries, byte for byte, the executable this run tested.</summary>
    /// <remarks>
    /// Without this the installer tests would run the hooks of an older build. What lets these tests run is a
    /// look at the package beside the installer, taken once per run. The installer is another file, and the one
    /// that is run, so both are read here: the installer holds that package whole, and the package holds the
    /// executable.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task TheSuitesInstallerIsTheBuildThisRunTested()
    {
        var setup = await SuiteEnvironment.RequireReleaseInstallerAsync();
        var package = ReleaseLayout.FullPackage(test: true);

        await Assert.That(package is null ? "no test pack .nupkg" : string.Empty).IsEmpty();
        await Assert.That(await ReleaseLayout.MismatchBetweenAsync(package!.FullName, ReleaseLayout.PackedBinaries)).IsNull();

        var installer = await File.ReadAllBytesAsync(setup);
        var carried = await File.ReadAllBytesAsync(package.FullName);

        await Assert.That(installer.AsSpan().IndexOf(carried)).IsGreaterThan(0)
            .Because($"{setup} installs what it carries, and that is not {package.Name}, which was compared with the program this run tested");
    }

    /// <summary>The pack carries the one executable alone and names it as its main one.</summary>
    /// <remarks>
    /// Read from the package and not from the script, because a <c>vpk</c> that ignores an argument would
    /// satisfy a test of the script. <c>mainExe</c> decides what <c>Setup.exe</c> starts after an install,
    /// what the root stub is called, what <c>Update.exe start</c> launches, what every hook runs as and
    /// what the Start Menu shortcut points at.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task ThePackNamesTheOneExecutableAsItsMainExeAndCarriesItAlone()
    {
        _ = await SuiteEnvironment.RequireReleaseInstallerAsync();

        var package = ReleaseLayout.FullPackage(test: true);

        await Assert.That(package is null ? "no test pack .nupkg" : string.Empty).IsEmpty();

        using var archive = await ZipFile.OpenReadAsync(package!.FullName);

        var nuspec = archive.Entries.SingleOrDefault(entry => entry.FullName.EndsWith(".nuspec", StringComparison.Ordinal));

        await Assert.That(nuspec is null ? "no .nuspec in the package" : string.Empty).IsEmpty();

        string text;

        using (var stream = await nuspec!.OpenAsync())
        using (var reader = new StreamReader(stream))
        {
            text = await reader.ReadToEndAsync();
        }

        await Assert.That(text).Contains($"<mainExe>{RegistrationTarget.AppFileName}</mainExe>");
        await Assert.That(text).DoesNotContain($"<mainExe>{InstalledLayout.RetiredServerFileName}</mainExe>");
        await Assert.That(text).Contains("<shortcutLocations>StartMenuRoot</shortcutLocations>");

        // The one executable, at the root of the application's folder. The stub is another file, and
        // Velopack's.
        var app = archive.Entries.Select(entry => entry.FullName).ToList();

        await Assert.That(app).Contains($"lib/app/{RegistrationTarget.AppFileName}");
        await Assert.That(app).DoesNotContain($"lib/app/{InstalledLayout.RetiredServerFileName}");

        // And the payload the server needs, without which the package is no install.
        await Assert.That(app).Contains("lib/app/payload/payload.json");
    }

    /// <summary>Plants files with a content of their own in the data root, and gives each path with its SHA-256.</summary>
    private static async Task<List<(string Path, string Sha256)>> PlantAsync(LocalAppDataPaths paths)
    {
        var planted = new List<(string Path, string Sha256)>();

        foreach (var (directory, name) in new[]
        {
            (paths.BrowsersDirectory, "chromium-0000.marker"),
            (paths.IndexDirectory, "0123456789abcdef.json"),
            (paths.LogDirectory, "browserai-planted.log"),
            (paths.RootAppDir, "a-file-at-the-root.txt"),
        })
        {
            _ = Directory.CreateDirectory(directory);

            var path = Path.Combine(directory, name);

            await File.WriteAllTextAsync(path, $"planted by the suite at {DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture)} -- {path}");
            planted.Add((path, await HashAsync(path)));
        }

        return planted;
    }

    /// <summary>
    /// Holds that the data root has the planted files, byte for byte, and nothing else but what the install
    /// itself wrote.
    /// </summary>
    /// <remarks>
    /// The whole tree is read and not only the planted paths, because a BrowserAI that another test started
    /// can write here when it inherits this root.
    /// </remarks>
    private static async Task Unchanged(string dataRoot, IReadOnlyList<(string Path, string Sha256)> planted)
    {
        await StillThere(planted);

        var known = planted
            .Select(entry => entry.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var foreign = Directory.EnumerateFiles(dataRoot, "*", SearchOption.AllDirectories)
            .Where(path => !known.Contains(path))
            .Where(path => !WrittenByTheInstall(dataRoot, path))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => $"{Path.GetRelativePath(dataRoot, path)} ({new FileInfo(path).Length} bytes) is in the data root and neither this arm nor the install put it there")
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, foreign)).IsEmpty();
    }

    /// <summary>Holds that every planted file is there, byte for byte.</summary>
    private static async Task StillThere(IReadOnlyList<(string Path, string Sha256)> planted)
    {
        var moved = new List<string>();

        foreach (var (path, sha) in planted)
        {
            if (!File.Exists(path))
            {
                moved.Add($"{path} is gone");
                continue;
            }

            var now = await HashAsync(path);

            if (!string.Equals(now, sha, StringComparison.Ordinal))
            {
                moved.Add($"{path} was {sha} and is now {now}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, moved)).IsEmpty();
    }

    /// <summary>
    /// Whether a file in the data root is one the install itself wrote: the registration record or the
    /// hook's own process log.
    /// </summary>
    private static bool WrittenByTheInstall(string dataRoot, string path)
    {
        var relative = Path.GetRelativePath(dataRoot, path);

        if (string.Equals(relative, RegistrationRecord.FileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return segments.Length is 2
            && segments[0].Equals("logs", StringComparison.OrdinalIgnoreCase)
            && RolledProcessLog().IsMatch(segments[1]);
    }

    /// <summary>
    /// The text of a file that BrowserAI just wrote and nobody writes any more. A virus scanner can have it open meanwhile,
    /// which is waited for.
    /// </summary>
    private static async Task<string> ReadOnceOthersLetGoAsync(string path)
    {
        await using var alone = await TestFiles.OpenAloneAsync(path, FileAccess.Read);
        using var reader = new StreamReader(alone);

        return await reader.ReadToEndAsync();
    }

    private static async Task<string> HashAsync(string path) => Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path)));

    /// <summary>Runs a place's installer or updater to its end, with what the hooks have to inherit, and gives its exit code.</summary>
    private static async Task<int> RunAsync(string executable, string[] arguments, InstalledPlace place)
    {
        var run = await ChildRunner.RunAsync(executable, arguments, Environment.CurrentDirectory, TestDefaults.ProcessHang, place.Variables);

        return run.ExitCode
            ?? throw new TimeoutException($"'{executable}' did not exit within {TestDefaults.ProcessHang} and was terminated. It said: {run.StandardOutput}{run.StandardError}");
    }

    /// <summary>Holds that an uninstall took its install root away, the folder itself included.</summary>
    private static async Task TheInstallRootWentAsync(string installRoot)
    {
        await TheRemovalWasStartedAsync(installRoot);
        await Assert.That(await StandingAfterTheUninstallAsync(installRoot)).IsEmpty()
            .Because("Velopack removes the whole install root a moment after Update.exe has ended");
    }

    /// <summary>
    /// Holds that <c>Update.exe</c> started the command that removes the install root, by its own log. The folder alone
    /// cannot tell, because the test finishes a removal whose one try was refused.
    /// </summary>
    private static async Task TheRemovalWasStartedAsync(string installRoot)
    {
        var lines = (await VelopackLogOfAsync(ReleaseLayout.TestPackId)).Split('\n');
        var started = lines.LastOrDefault(line => line.Contains($"rmdir /s /q \"{installRoot}\"", StringComparison.OrdinalIgnoreCase));

        await Assert.That(started).IsNotNull()
            .Because($"Update.exe logs the command that removes {installRoot} once it has ended. The end of its log:{Environment.NewLine}{string.Join('\n', lines.TakeLast(10))}");

        // The line comes before the start, and a start that fails has a line of its own. Each line begins with its process.
        var process = started![..(started.IndexOf(']', StringComparison.Ordinal) + 1)];
        var refused = lines.LastOrDefault(line => line.StartsWith(process, StringComparison.Ordinal) && line.Contains("Unable to schedule self delete", StringComparison.Ordinal));

        await Assert.That(refused).IsNull();
    }

    /// <summary>Ten times the wait of the command that Velopack leaves behind. By then it has had its one try.</summary>
    private static readonly TimeSpan VelopacksOneTry = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Waits until the install root is gone after an uninstall, and gives what still stands there when the hang
    /// detector runs out, or nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>Update.exe</c> empties the root itself, <c>current\</c> included, and cannot delete the folder it
    /// runs from. It leaves that to a command that runs a few seconds after it has ended, and that tries once.
    /// So the root is what has to go, and <c>current\</c> says nothing.
    /// </para>
    /// <para>
    /// When another program has <c>Update.exe</c> open at that one moment, the file stays for good. Nothing else
    /// may stay, and nothing of BrowserAI may hold it: so when it stands there alone, it is deleted here, and a
    /// file that is still held then stays until the hang detector runs out. The output says so, because the test then no
    /// longer shows that Velopack can remove its own folder.
    /// </para>
    /// </remarks>
    private static async Task<string> StandingAfterTheUninstallAsync(string installRoot)
    {
        var waiting = Stopwatch.StartNew();
        var updater = Path.Combine(installRoot, "Update.exe");
        var finished = false;

        while (Directory.Exists(installRoot))
        {
            if (waiting.Elapsed > TestDefaults.ProcessHang)
            {
                return StandingIn(installRoot);
            }

            if (waiting.Elapsed > VelopacksOneTry && StandingIn(installRoot) == installRoot + Environment.NewLine + updater)
            {
                if (!finished)
                {
                    finished = true;
                    Patience.AskedAgain("the removal of an install folder that Velopack tried once", VelopacksOneTry);
                    await SayAsync($"Velopack's one try left {updater}, so the test removes it.");
                }

                _ = ScratchDirectory.RemoveTree(installRoot);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        if (finished)
        {
            await SayAsync($"{installRoot} was gone {waiting.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s after its uninstall.");
        }

        return string.Empty;
    }

    /// <summary>A folder and everything in it, one line each, for a failure message. Never throws.</summary>
    private static string StandingIn(string directory)
    {
        try
        {
            return string.Join(Environment.NewLine, Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories).Prepend(directory));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return $"{directory}, whose contents could not be listed: {failure.Message}";
        }
    }

    /// <summary>The hook's own process log: <c>browserai-{yyyyMMdd}-{nnn}.log</c>.</summary>
    /// <remarks>
    /// Not <c>browserai-*.log</c>, which would also take the planted <c>browserai-planted.log</c> and any
    /// foreign file with such a name.
    /// </remarks>
    [GeneratedRegex(@"^browserai-\d{8}-\d{3}\.log$", RegexOptions.IgnoreCase)]
    private static partial Regex RolledProcessLog();
}
