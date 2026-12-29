// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Registration;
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
/// The hooks inherit this process's environment, so every test names scratch folders for the data root
/// and for the AI apps' settings. Without them a real installer would write the person's own settings.
/// <c>[NotInParallel]</c> has no key, because those variables reach every BrowserAI that any other test
/// starts meanwhile, and none of those holds a key.
/// </para>
/// </remarks>
[NotInParallel]
internal sealed partial class RealInstallerTests
{
    /// <summary>
    /// A second install over the same root replaces the install root and leaves the data root as it was,
    /// byte for byte, and an uninstall takes back all that the hooks put on the PC.
    /// </summary>
    [Test]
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
        var homes = await ScratchHomes.CreateAsync(clientConfig.Path);

        using var sandbox = new EnvironmentScope(new Dictionary<string, string?>
        {
            [HarnessHomes.InstallerVariable] = homes.Homes.InstallerValue,
            [BrowserAiPaths.AppRootOverride] = dataRoot.Path,
            [UpdateConfiguration.FeedVariable] = feed.Path,
        });

        // What a person's own install has, read before anything runs and compared at the end. Absent is a
        // good state too, and must still be absent then.
        var realKeyBefore = ReadUninstallKey($@"{ReleaseLayout.UninstallKeyPath}\{ReleaseLayout.PackId}");

        var startMenuBefore = await ReadStartMenuShortcutsAsync();

        // The install hook writes the person's real PATH, because a hook cannot be handed another one.
        var pathBefore = RegistryUserPathStore.User.Read();

        try
        {
            await InstallTwiceAndUninstall(setup, installRoot, dataRoot, logs, planted, new ClientSandbox(homes, feed.Path));
        }
        finally
        {
            // In a finally, so that a red test leaves nothing behind for the next run.
            await ReclaimAsync(installRoot.Path);
        }

        // The person's own entry is what it was, or still absent.
        var realKeyAfter = ReadUninstallKey($@"{ReleaseLayout.UninstallKeyPath}\{ReleaseLayout.PackId}");

        await Assert.That(realKeyAfter).IsEqualTo(realKeyBefore);

        var startMenuAfter = await ReadStartMenuShortcutsAsync();

        // No BrowserAI shortcut points into this test's scratch root, which a shared title would cause.
        var repointed = startMenuAfter
            .Where(shortcut => Mentions(shortcut.Value, installRoot.Path))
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
    /// so <see cref="Mentions"/> finds one that points into a scratch root.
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

    /// <summary>Polls a condition until it holds or the hang detector runs out.</summary>
    private static Task<bool> WaitForAsync(Func<bool> condition) => WaitForAsync(() => Task.FromResult(condition()));

    /// <summary>Polls an awaited condition until it holds or the hang detector runs out.</summary>
    private static async Task<bool> WaitForAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + TestDefaults.ProcessHang;

        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }

        return true;
    }

    /// <summary>
    /// Two installs of one pack id into two roots share one Add/Remove key, and uninstalling either root
    /// deletes it, also the root the key does not name.
    /// </summary>
    /// <remarks>
    /// Velopack 1.2.158 makes the key from the pack id alone (<c>registry.rs</c>) and deletes it without
    /// comparing <c>InstallLocation</c>. That is why the suite's pack needs an id of its own.
    /// </remarks>
    [Test]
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

        using var sandbox = new EnvironmentScope(new Dictionary<string, string?>
        {
            [HarnessHomes.InstallerVariable] = homes.Homes.InstallerValue,
            [BrowserAiPaths.AppRootOverride] = dataRoot.Path,
        });

        var realKeyBefore = ReadUninstallKey($@"{ReleaseLayout.UninstallKeyPath}\{ReleaseLayout.PackId}");
        var startMenuBefore = await ReadStartMenuShortcutsAsync();
        var pathBefore = RegistryUserPathStore.User.Read();
        var realTaskBefore = await ScheduledTasks.DefinitionOfAsync(RealSignInTask);

        try
        {
            // The root the key names goes first, and then the root it does not name.
            await InstallTwoRootsAndUninstall(setup, namedRootFirst.Path, namedRootSecond.Path, uninstallTheNamedRootFirst: true, logs.Path, dataRoot.Path, homes.Homes);
            await InstallTwoRootsAndUninstall(setup, otherRootFirst.Path, otherRootSecond.Path, uninstallTheNamedRootFirst: false, logs.Path, dataRoot.Path, homes.Homes);
        }
        finally
        {
            foreach (var root in new[] { namedRootFirst, namedRootSecond, otherRootFirst, otherRootSecond })
            {
                await ReclaimAsync(root.Path);
            }
        }

        // The person's own entry and Start Menu are what they were, byte for byte.
        await Assert.That(ReadUninstallKey($@"{ReleaseLayout.UninstallKeyPath}\{ReleaseLayout.PackId}")).IsEqualTo(realKeyBefore);
        await Assert.That(Describe(await ReadStartMenuShortcutsAsync())).IsEqualTo(Describe(startMenuBefore));
        await Assert.That(ReadUninstallKey(ReleaseLayout.TestUninstallKey)).IsEqualTo("<absent>");

        // So is the PATH, after four installs and four uninstalls.
        await Assert.That(RegistryUserPathStore.User.Read()).IsEqualTo(pathBefore);

        // And the sign-in task of the person's own install, whether or not there is one.
        await Assert.That(await ScheduledTasks.DefinitionOfAsync(RealSignInTask)).IsEqualTo(realTaskBefore);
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
    /// <param name="dataRoot">The scratch data root, which each task's action carries.</param>
    /// <param name="homes">The scratch folders of the apps' settings, which each task's action carries.</param>
    private static async Task InstallTwoRootsAndUninstall(
        string setup,
        string first,
        string second,
        bool uninstallTheNamedRootFirst,
        string logs,
        string dataRoot,
        HarnessHomes homes)
    {
        var order = uninstallTheNamedRootFirst ? "named-first" : "other-first";

        await Assert.That(await RunAsync(setup, ["--silent", "--log", Path.Combine(logs, $"{order}-install-1.log"), "--installto", first])).IsEqualTo(0);
        await Assert.That(InstallLocationOfTheTestKey()).IsEqualTo(Normalised(first));

        // The second install rewrites the one key. The first root is still a complete install that no entry
        // points at.
        await Assert.That(await RunAsync(setup, ["--silent", "--log", Path.Combine(logs, $"{order}-install-2.log"), "--installto", second])).IsEqualTo(0);
        await Assert.That(InstallLocationOfTheTestKey()).IsEqualTo(Normalised(second));
        await Assert.That(IsACompleteInstall(first)).IsTrue();

        // Each root put its own folder on the PATH, and an uninstall takes off its own alone, which keeps
        // the suite's pack away from a person's entry.
        var firstEntry = Path.Combine(first, RegistrationTarget.CurrentDirectoryName);
        var secondEntry = Path.Combine(second, RegistrationTarget.CurrentDirectoryName);

        await Assert.That(PathEntriesNaming(firstEntry)).IsEqualTo(1);
        await Assert.That(PathEntriesNaming(secondEntry)).IsEqualTo(1);

        // Each root registered a sign-in task of its own, for the data root and the folders the installer
        // named.
        var background = SignInTask.ArgumentsFor(dataRoot, updateSource: null, homes);

        await Assert.That(await SignInCommandOfAsync(first, background)).IsEqualTo(Path.Combine(first, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName));
        await Assert.That(await SignInCommandOfAsync(second, background)).IsEqualTo(Path.Combine(second, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName));

        var (goesFirst, staysBehind) = uninstallTheNamedRootFirst ? (second, first) : (first, second);

        await Assert.That(await RunAsync(Path.Combine(goesFirst, "Update.exe"), ["--uninstall", "--silent"])).IsEqualTo(0);
        await WaitOutTheDeferredRemoval(Path.Combine(goesFirst, RegistrationTarget.CurrentDirectoryName));

        // Either uninstall deletes the one key, while the other root still holds a complete install.
        await Assert.That(ReadUninstallKey(ReleaseLayout.TestUninstallKey)).IsEqualTo("<absent>");
        await Assert.That(IsACompleteInstall(staysBehind)).IsTrue();

        // The PATH lost the uninstalled root's entry and kept the other's.
        await Assert.That(PathEntriesNaming(Path.Combine(goesFirst, RegistrationTarget.CurrentDirectoryName))).IsEqualTo(0);
        await Assert.That(PathEntriesNaming(Path.Combine(staysBehind, RegistrationTarget.CurrentDirectoryName))).IsEqualTo(1);

        // So did the scheduler.
        await Assert.That(await SignInCommandOfAsync(goesFirst, background)).IsNull();
        await Assert.That(await SignInCommandOfAsync(staysBehind, background)).IsNotNull();

        // The root left behind still uninstalls cleanly, with no key to find.
        await Assert.That(await RunAsync(Path.Combine(staysBehind, "Update.exe"), ["--uninstall", "--silent"])).IsEqualTo(0);
        await WaitOutTheDeferredRemoval(Path.Combine(staysBehind, RegistrationTarget.CurrentDirectoryName));
        await Assert.That(ReadUninstallKey(ReleaseLayout.TestUninstallKey)).IsEqualTo("<absent>");
        await Assert.That(PathEntriesNaming(Path.Combine(staysBehind, RegistrationTarget.CurrentDirectoryName))).IsEqualTo(0);
        await Assert.That(await SignInCommandOfAsync(staysBehind, background)).IsNull();
    }

    /// <summary>
    /// The command the suite's sign-in task for one root starts, as the scheduler stored it, or
    /// <see langword="null"/> when there is no such task.
    /// </summary>
    /// <remarks>The arguments are compared here too: a command alone would pass a task that starts something else.</remarks>
    private static async Task<string?> SignInCommandOfAsync(string installRoot, string arguments)
    {
        if (await StoredTaskOfAsync(SignInTask.NameFor(ReleaseLayout.TestPackId, installRoot)) is not { } task)
        {
            return null;
        }

        return task.Arguments == arguments
            ? task.Command
            : $"<a task whose arguments are '{task.Arguments}'>";
    }

    /// <summary>The scratch settings of the AI apps and the empty update feed an installer is given.</summary>
    private sealed record ClientSandbox(ScratchHomes Homes, string UpdateFeed);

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
        await ScheduledTasks.DefinitionOfAsync(name) is { } xml ? StoredTask.Parse(xml) : null;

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

    /// <summary>
    /// A server started as the installer starts one, with <c>VELOPACK_FIRSTRUN</c> set and no client on its
    /// standard input, takes the general exit, installed or copied outside any install.
    /// </summary>
    /// <remarks>
    /// Velopack 1.2.158 clears the variable on an installed process and only there, so the copy still has
    /// it. Both start in a rig that shows no window.
    /// </remarks>
    [Test]
    public async Task AnInstalledServerNeverSeesTheInstallersVariableAndACopyOutsideAnyInstallDoes()
    {
        var setup = await SuiteEnvironment.RequireReleaseInstallerAsync();

        using var installRoot = await ScratchDirectory.CreateUnderProfileAsync("firstrun-installed");
        using var outside = await ScratchDirectory.CreateUnderProfileAsync("firstrun-outside");
        using var installedData = await ScratchDirectory.CreateUnderProfileAsync("firstrun-installed-data");
        using var outsideData = await ScratchDirectory.CreateUnderProfileAsync("firstrun-outside-data");
        using var dataRoot = await ScratchDirectory.CreateUnderProfileAsync("firstrun-hooks-data");
        using var clientConfig = await ScratchDirectory.CreateAsync("firstrun-client");
        using var logs = await ScratchDirectory.CreateAsync("firstrun-logs");

        using var sandbox = new EnvironmentScope(new Dictionary<string, string?>
        {
            [HarnessHomes.InstallerVariable] = (await ScratchHomes.CreateAsync(clientConfig.Path)).Homes.InstallerValue,
            [BrowserAiPaths.AppRootOverride] = dataRoot.Path,
        });

        var realKeyBefore = ReadUninstallKey($@"{ReleaseLayout.UninstallKeyPath}\{ReleaseLayout.PackId}");
        var startMenuBefore = await ReadStartMenuShortcutsAsync();

        try
        {
            await Assert.That(await RunAsync(setup, ["--silent", "--log", Path.Combine(logs.Path, "setup.log"), "--installto", installRoot.Path])).IsEqualTo(0);

            var installed = Path.Combine(installRoot.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName);
            var copy = Path.Combine(outside.Path, RegistrationTarget.AppFileName);

            await Assert.That(File.Exists(installed)).IsTrue();

            await TestFiles.CopyAsync(installed, copy);

            // The installed server, for which Velopack cleared the variable.
            await using (var run = await OrphanedConsoleStart.BeginAsync(installed, installedData.Path, startedByTheInstaller: true, TestDefaults.ProcessHang))
            {
                await Assert.That(run.Started).IsTrue();
                await Assert.That(await run.WaitUntilItSaysOneOfAsync(TestDefaults.ProcessHang, GeneralExitSentence, InstallerExitSentence, "Watching the MCP client"))
                    .IsEqualTo(GeneralExitSentence)
                    .Because(await run.RecordsAsync());
                await Assert.That(await run.WaitUntilItExitsAsync(TestDefaults.ProcessHang)).IsTrue();
            }

            // The copy outside any install, which still has the variable when it reads its environment.
            await using (var run = await OrphanedConsoleStart.BeginAsync(copy, outsideData.Path, startedByTheInstaller: true, TestDefaults.ProcessHang))
            {
                await Assert.That(run.Started).IsTrue();
                await Assert.That(await run.WaitUntilItSaysOneOfAsync(TestDefaults.ProcessHang, GeneralExitSentence, InstallerExitSentence, "Watching the MCP client"))
                    .IsEqualTo(GeneralExitSentence)
                    .Because(await run.RecordsAsync());
                await Assert.That(await run.WaitUntilItExitsAsync(TestDefaults.ProcessHang)).IsTrue();
            }

            await Assert.That(await RunAsync(Path.Combine(installRoot.Path, "Update.exe"), ["--uninstall", "--silent"])).IsEqualTo(0);
            await WaitOutTheDeferredRemoval(Path.Combine(installRoot.Path, RegistrationTarget.CurrentDirectoryName));
        }
        finally
        {
            await ReclaimAsync(installRoot.Path);
        }

        await Assert.That(ReadUninstallKey($@"{ReleaseLayout.UninstallKeyPath}\{ReleaseLayout.PackId}")).IsEqualTo(realKeyBefore);
        await Assert.That(Describe(await ReadStartMenuShortcutsAsync())).IsEqualTo(Describe(startMenuBefore));
    }

    /// <summary>What the general exit says. The rig gives the server a console as standard input, and a console is no pipe.</summary>
    private const string GeneralExitSentence = "standard input is not a pipe, so there is no client to serve";

    /// <summary>
    /// What a separate exit for the installer would say. BrowserAI has none, and the run stops on the
    /// sentence so that a build with one fails naming it.
    /// </summary>
    private const string InstallerExitSentence = "started by the installer";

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
    private static bool IsACompleteInstall(string root) =>
        File.Exists(Path.Combine(root, "Update.exe"))
        && File.Exists(Path.Combine(root, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName));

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
    /// <param name="installRoot">The scratch install root.</param>
    /// <param name="dataRoot">The scratch data root.</param>
    /// <param name="logs">Where Velopack's own logs go.</param>
    /// <param name="planted">Each planted path and the SHA-256 it held.</param>
    /// <param name="sandbox">The scratch client configurations and update feed the installer was given.</param>
    private static async Task InstallTwiceAndUninstall(
        string setup,
        ScratchDirectory installRoot,
        ScratchDirectory dataRoot,
        ScratchDirectory logs,
        IReadOnlyList<(string Path, string Sha256)> planted,
        ClientSandbox sandbox)
    {
        // A person's own install owns the shipping scheme. It is read here and never written.
        var shippingScheme = LinkSchemeOf(LinkScheme.ShippingScheme);

        // Twice: the first install only makes a root for the second one to rename aside and delete.
        var first = await RunAsync(setup, ["--silent", "--log", Path.Combine(logs.Path, "setup-1.log"), "--installto", installRoot.Path]);
        var second = await RunAsync(setup, ["--silent", "--log", Path.Combine(logs.Path, "setup-2.log"), "--installto", installRoot.Path]);

        await Assert.That(first).IsEqualTo(0);
        await Assert.That(second).IsEqualTo(0);

        // The control, from Velopack's own log: the root really was renamed aside. An installer that refused
        // the second install would leave the data alone for another reason.
        var setupLog = await File.ReadAllTextAsync(Path.Combine(logs.Path, "setup-2.log"));

        await Assert.That(setupLog).Contains("Renaming existing directory");

        // The one executable is there, and the server executable that no longer exists did not come back.
        await Assert.That(File.Exists(
            Path.Combine(installRoot.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName))).IsTrue();
        await Assert.That(File.Exists(
            Path.Combine(installRoot.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.RetiredServerFileName))).IsFalse();

        // The registration the hook wrote names the one executable.
        var written = await File.ReadAllTextAsync(RegistrationRecord.PathFor(dataRoot.Path));

        await Assert.That(written).Contains(RegistrationTarget.AppFileName);
        await Assert.That(written).DoesNotContain(RegistrationTarget.RetiredServerFileName);

        // The record as this tree's hooks wrote it through a real Setup.exe: one entry per app RegisterAI
        // knows, in its order, each what was asked for and naming this install's executable.
        using (var record = System.Text.Json.JsonDocument.Parse(written))
        {
            var root = record.RootElement;

            await Assert.That(root.GetProperty("schemaVersion").GetInt32()).IsEqualTo(RegistrationRecord.CurrentSchemaVersion);
            await Assert.That(root.GetProperty("intent").GetString()).IsEqualTo(nameof(RegistrationIntent.Install));
            await Assert.That(root.GetProperty("browserAiVersion").GetString()).IsEqualTo(PublishedSlice.BakedVersion());

            var clients = root.GetProperty("clients").EnumerateArray().ToList();

            await Assert.That(string.Join(",", clients.Select(client => client.GetProperty("key").GetString())))
                .IsEqualTo(string.Join(",", (await HarnessVariables.AppsAsync()).Select(app => app.Key)));

            var server = Path.Combine(installRoot.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName);

            foreach (var client in clients)
            {
                await Assert.That(client.GetProperty("isWhatWasAskedFor").GetBoolean())
                    .IsTrue()
                    .Because(client.GetProperty("detail").GetString() ?? "<no detail>");
                await Assert.That(Normalised(client.GetProperty("command").GetString() ?? "<none>")).IsEqualTo(Normalised(server));
            }
        }

        await Unchanged(dataRoot.Path, planted);

        // The record is in the data root, so it outlives an install that deletes the install root.
        await Assert.That(File.Exists(RegistrationRecord.PathFor(dataRoot.Path))).IsTrue();

        // Two installs over one root put its folder on the PATH once.
        var entry = Path.Combine(installRoot.Path, RegistrationTarget.CurrentDirectoryName);

        await Assert.That(PathEntriesNaming(entry)).IsEqualTo(1);

        // What the hooks put on the PC, held together so that one run names every piece that is wrong:
        // the task as the scheduler stored it, and none under the shipping id for this root; the definition
        // beside current\, from which a person's start registers a missing task again and the only other
        // place that keeps the installer's settings; the entries in the files the real clients read; and the
        // toasts' activator.
        var app = Path.Combine(installRoot.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName);
        var taskName = SignInTask.NameFor(ReleaseLayout.TestPackId, installRoot.Path);
        var action = SignInTask.ArgumentsFor(dataRoot.Path, sandbox.UpdateFeed, sandbox.Homes.Homes);
        var task = await StoredTaskOfAsync(taskName);
        var saved = Path.Combine(installRoot.Path, SignInTask.SavedDefinitionFileName);
        var kept = File.Exists(saved) ? StoredTask.Parse(await File.ReadAllTextAsync(saved)) : null;
        var aumid = await AppUserModelIdOfAsync(installRoot.Path);

        IReadOnlyList<string> relay = [app, RegistrationTarget.McpArgument, SignInTask.DataRootArgument, dataRoot.Path];

        using (Assert.Multiple())
        {
            await Assert.That(task?.Command is { } command ? Normalised(command) : "<no task>").IsEqualTo(Normalised(app));
            await Assert.That(task?.Arguments).IsEqualTo(action);
            await Assert.That(task?.InstancesPolicy).IsEqualTo(StoredTask.IgnoreNew);
            await Assert.That(await ScheduledTasks.DefinitionOfAsync(SignInTask.NameFor(ReleaseLayout.PackId, installRoot.Path))).IsNull();

            await Assert.That(kept?.Command is { } savedCommand ? Normalised(savedCommand) : "<no saved definition>").IsEqualTo(Normalised(app));
            await Assert.That(kept?.Arguments).IsEqualTo(action);
            await Assert.That(kept?.InstancesPolicy).IsEqualTo(StoredTask.IgnoreNew);

            await Assert.That(await ClaudeEntryInAsync(sandbox.Homes.ClaudeConfig)).IsEqualTo(Spelled(relay));
            await Assert.That(await CodexEntryInAsync(sandbox.Homes.CodexHome)).IsEqualTo(Spelled(relay));

            await Assert.That(ToastActivatorOf(aumid)).IsEqualTo(ExpectedToastActivator(aumid, app));

            // The folder links' scheme is the suite pack's own, and the shipping one is untouched.
            await Assert.That(LinkSchemeOf(TestScheme)).IsEqualTo(LinkScheme.CommandFor(app, new InstallerSettings(dataRoot.Path, null)));
            await Assert.That(LinkSchemeOf(LinkScheme.ShippingScheme)).IsEqualTo(shippingScheme);
        }

        // The hook's own lines reach the installer's log, although a hook ends as soon as it is done. The
        // task's name holds this install root's key, so the line is of this test and of no other run.
        await Assert.That(await VelopackLogOfAsync(ReleaseLayout.TestPackId))
            .Contains($"-- sign-in task ({RegistrationIntent.Install}): The task '{taskName}' is registered.");

        // The uninstall runs in the same sandbox.
        var update = Path.Combine(installRoot.Path, "Update.exe");

        await Assert.That(File.Exists(update)).IsTrue();

        var removed = await RunAsync(update, ["--uninstall", "--silent"]);

        await Assert.That(removed).IsEqualTo(0);

        // Velopack removes the install root a moment after Update.exe has ended.
        await WaitOutTheDeferredRemoval(Path.Combine(installRoot.Path, RegistrationTarget.CurrentDirectoryName));

        // A silent uninstall keeps the data root, byte for byte.
        await Unchanged(dataRoot.Path, planted);

        // The uninstall hook took this install's folder off the PATH.
        await Assert.That(PathEntriesNaming(entry)).IsEqualTo(0);

        // And everything else the install put on the PC.
        using (Assert.Multiple())
        {
            await Assert.That(await ScheduledTasks.DefinitionOfAsync(taskName)).IsNull();
            await Assert.That(File.Exists(saved)).IsFalse();
            await Assert.That(await ClaudeEntryInAsync(sandbox.Homes.ClaudeConfig)).IsNull();
            await Assert.That(await CodexEntryInAsync(sandbox.Homes.CodexHome)).IsNull();
            await Assert.That(ToastActivatorOf(aumid)).IsNull();
            await Assert.That(LinkSchemeOf(TestScheme)).IsNull();
            await Assert.That(LinkSchemeOf(LinkScheme.ShippingScheme)).IsEqualTo(shippingScheme);
        }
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
    private static async Task ReclaimAsync(string installRoot)
    {
        // The install's own Update.exe goes back first, or a stand-in that a test left at its path, a copy
        // of cmd.exe, would run as the uninstaller. When that fails it is not run at all.
        var theInstallersOwn = await PutTheUpdaterBackAsync(installRoot);
        var update = Path.Combine(installRoot, "Update.exe");

        if (theInstallersOwn && File.Exists(update))
        {
            try
            {
                _ = await RunAsync(update, ["--uninstall", "--silent"]);
                await WaitOutTheDeferredRemoval(Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName));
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
            if (!Mentions(bytes, installRoot))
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

        _ = ScratchDirectory.RemoveTree(installRoot);

        // This root's own PATH entry and no other, through the product's own remover.
        _ = UserPath.Remove(RegistryUserPathStore.User, Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName));

        // This root's own sign-in task: its name holds the suite pack's id and this root's key.
        _ = await PatientScheduler.Real.RemoveAsync(SignInTask.NameFor(ReleaseLayout.TestPackId, installRoot));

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

        using var a = await ZipFile.OpenReadAsync(shipping!.FullName);
        using var b = await ZipFile.OpenReadAsync(mine!.FullName);

        var left = await EntriesAsync(a, ReleaseLayout.PackId);
        var right = await EntriesAsync(b, ReleaseLayout.TestPackId);

        // The same files, once the id is taken out of their names.
        await Assert.That(string.Join(", ", left.Keys.Except(right.Keys).Order(StringComparer.Ordinal))).IsEmpty();
        await Assert.That(string.Join(", ", right.Keys.Except(left.Keys).Order(StringComparer.Ordinal))).IsEmpty();

        var (differing, offenders) = Compare(left, right);

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The control: the id is in there somewhere, so something has to differ.
        await Assert.That(differing).IsGreaterThan(0);

        // The control on packages made here: a difference is reported in an entry that names no id, and
        // allowed in one that does.
        var plain = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a.txt"] = Encoding.UTF8.GetBytes("nothing to see") };
        var doctored = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a.txt"] = Encoding.UTF8.GetBytes("nothing to sea") };
        var named = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a.txt"] = Encoding.UTF8.GetBytes($"id is {ReleaseLayout.PackId}") };
        var namedToo = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a.txt"] = Encoding.UTF8.GetBytes($"id is {ReleaseLayout.TestPackId}") };

        var (_, caught) = Compare(plain, doctored);
        await Assert.That(caught.Count).IsEqualTo(1);

        var (moved, spared) = Compare(named, namedToo);
        await Assert.That(spared.Count).IsEqualTo(0);
        await Assert.That(moved).IsEqualTo(1);

        // The suite pack's title allows a difference, and the shipping title does not.
        var titled = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a.txt"] = Encoding.UTF8.GetBytes($"called {ReleaseLayout.PackTitle}") };
        var titledToo = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a.txt"] = Encoding.UTF8.GetBytes($"called {ReleaseLayout.TestPackTitle}") };

        var (retitled, allowed) = Compare(titled, titledToo);
        await Assert.That(allowed.Count).IsEqualTo(0);
        await Assert.That(retitled).IsEqualTo(1);

        var underShippingTitle = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a.txt"] = Encoding.UTF8.GetBytes($"{ReleaseLayout.PackTitle} says see") };
        var underShippingTitleToo = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a.txt"] = Encoding.UTF8.GetBytes($"{ReleaseLayout.PackTitle} says sea") };

        var (_, stillCaught) = Compare(underShippingTitle, underShippingTitleToo);
        await Assert.That(stillCaught.Count).IsEqualTo(1);

        // Velopack names a pack's stub after its title, so the two stubs' names have to come out equal.
        await Assert.That(NormaliseEntryName($"lib/app/{ReleaseLayout.PackTitle}_ExecutionStub.exe", ReleaseLayout.PackId))
            .IsEqualTo(NormaliseEntryName($"lib/app/{ReleaseLayout.TestPackTitle}_ExecutionStub.exe", ReleaseLayout.TestPackId));

        // Nothing else is renamed: an ordinary binary that carries the shipping title keeps its own key.
        await Assert.That(NormaliseEntryName($"lib/app/{ReleaseLayout.PackTitle}.exe", ReleaseLayout.PackId))
            .IsEqualTo($"lib/app/{ReleaseLayout.PackTitle}.exe");

        await Assert.That(NormaliseEntryName($"lib/app/{ReleaseLayout.PackTitle}.Server.exe", ReleaseLayout.PackId))
            .IsNotEqualTo(NormaliseEntryName($"lib/app/{ReleaseLayout.PackTitle}.exe", ReleaseLayout.PackId));

        // The content-types part may differ in its order and in nothing else.
        const string Xml = """<Default Extension="xml" ContentType="application/octet" />""";
        const string Exe = """<Default Extension="exe" ContentType="application/octet" />""";
        const string Ico = """<Default Extension="ico" ContentType="application/octet" />""";

        var inOneOrder = Encoding.UTF8.GetBytes($"<Types>{Ico}{Xml}{Exe}</Types>");
        var inTheOther = Encoding.UTF8.GetBytes($"<Types>{Ico}{Exe}{Xml}</Types>");
        var missingOne = Encoding.UTF8.GetBytes($"<Types>{Ico}{Exe}</Types>");
        var nothingAtAll = Encoding.UTF8.GetBytes("<Types></Types>");

        // The same declarations in another order are no offence.
        await Assert.That(SameDeclarations(inOneOrder, inTheOther)).IsTrue();

        // A declaration that one side lacks is an offence.
        await Assert.That(SameDeclarations(inOneOrder, missingOne)).IsFalse();

        // Two empty reads are never the same, or a parse that stopped matching would allow everything.
        await Assert.That(SameDeclarations(nothingAtAll, nothingAtAll)).IsFalse();

        // Only that one part may be ordered otherwise.
        var elsewhere = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a.xml"] = inOneOrder };
        var elsewhereToo = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a.xml"] = inTheOther };

        var (_, notExempt) = Compare(elsewhere, elsewhereToo);
        await Assert.That(notExempt.Count).IsEqualTo(1);
    }

    /// <summary>The suite's installer carries, byte for byte, the executable this run tested.</summary>
    /// <remarks>
    /// Without this the installer tests would run the hooks of an older build. The comparison is checked
    /// on packages made here too, because a pair that agrees looks the same as a comparison that reads
    /// nothing.
    /// </remarks>
    [Test]
    public async Task TheSuitesInstallerIsTheBuildThisRunTested()
    {
        using var scratch = await ScratchDirectory.CreateAsync("test-pack-bytes");

        var app = Path.Combine(scratch.Path, "app.bin");

        await File.WriteAllTextAsync(app, "the one executable's bytes");

        (string Entry, string Published)[] binaries = [("lib/app/BrowserAI.exe", app)];

        var same = Path.Combine(scratch.Path, "same.nupkg");
        var other = Path.Combine(scratch.Path, "other.nupkg");
        var missing = Path.Combine(scratch.Path, "missing.nupkg");

        await PackageAsync(same, ("lib/app/BrowserAI.exe", "the one executable's bytes"));
        await PackageAsync(other, ("lib/app/BrowserAI.exe", "the one executable's bytes, one release ago"));
        await PackageAsync(missing, ("lib/app/payload/payload.json", "a package with no executable"));

        await Assert.That(await ReleaseLayout.MismatchBetweenAsync(same, binaries)).IsNull();
        await Assert.That(await ReleaseLayout.MismatchBetweenAsync(other, binaries)).Contains("BrowserAI.exe");
        await Assert.That(await ReleaseLayout.MismatchBetweenAsync(missing, binaries)).Contains("carries no lib/app/BrowserAI.exe");

        // The installer of this run is this run's build.
        _ = await SuiteEnvironment.RequireReleaseInstallerAsync();

        await Assert.That(await ReleaseLayout.TestPackMismatchAsync()).IsNull();
    }

    /// <summary>Writes a package holding the given entries.</summary>
    private static async Task PackageAsync(string path, params (string Entry, string Text)[] entries)
    {
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

        foreach (var (entry, text) in entries)
        {
            await using var writer = new StreamWriter(await archive.CreateEntry(entry).OpenAsync());
            await writer.WriteAsync(text);
        }
    }

    /// <summary>The pack carries the one executable alone and names it as its main one.</summary>
    /// <remarks>
    /// Read from the package and not from the script, because a <c>vpk</c> that ignores an argument would
    /// satisfy a test of the script. <c>mainExe</c> decides what <c>Setup.exe</c> starts after an install,
    /// what the root stub is called, what <c>Update.exe start</c> launches, what every hook runs as and
    /// what the Start Menu shortcut points at.
    /// </remarks>
    [Test]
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
        await Assert.That(text).DoesNotContain($"<mainExe>{RegistrationTarget.RetiredServerFileName}</mainExe>");
        await Assert.That(text).Contains("<shortcutLocations>StartMenuRoot</shortcutLocations>");

        // The one executable, at the root of the application's folder. The stub is another file, and
        // Velopack's.
        var app = archive.Entries.Select(entry => entry.FullName).ToList();

        await Assert.That(app).Contains($"lib/app/{RegistrationTarget.AppFileName}");
        await Assert.That(app).DoesNotContain($"lib/app/{RegistrationTarget.RetiredServerFileName}");

        // And the payload the server needs, without which the package is no install.
        await Assert.That(app).Contains("lib/app/payload/payload.json");
    }

    /// <summary>Every entry of one package, keyed on its name with the id removed.</summary>
    private static async Task<Dictionary<string, byte[]>> EntriesAsync(ZipArchive archive, string id)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        foreach (var entry in archive.Entries)
        {
            await using var stream = await entry.OpenAsync();
            using var bytes = new MemoryStream();

            await stream.CopyToAsync(bytes);
            entries[NormaliseEntryName(entry.FullName, id)] = bytes.ToArray();
        }

        return entries;
    }

    /// <summary>
    /// An entry's name without the two things that may differ between the packs: the pack id and the
    /// stub's base name.
    /// </summary>
    /// <remarks>
    /// Velopack 1.2.158 names the stub in the package after the pack's title. Only that one entry is
    /// renamed: taking the shipping title out of every name would give two binaries one key. The bytes are
    /// still compared.
    /// </remarks>
    private static string NormaliseEntryName(string name, string id) =>
        StubEntryName.Replace(name.Replace(id, "<id>", StringComparison.Ordinal), "${dir}<stub>_ExecutionStub.exe");

    /// <summary>The embedded execution stub, whose base name follows the pack's title.</summary>
    private static readonly Regex StubEntryName =
        new(@"(?<dir>^|.*/)[^/]+_ExecutionStub\.exe$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The part of a package that lists one content type per extension.</summary>
    private const string ContentTypesPart = "[Content_Types].xml";

    /// <summary>One <c>Default</c> or <c>Override</c> declaration.</summary>
    private static readonly Regex ContentTypeDeclaration =
        new(@"<(?:Default|Override)\b[^>]*/?>", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Whether two content-types parts declare the same things, in any order.</summary>
    private static bool SameDeclarations(byte[] left, byte[] right)
    {
        static List<string> declarations(byte[] bytes) =>
        [
            .. ContentTypeDeclaration
                .Matches(Encoding.UTF8.GetString(bytes))
                .Select(match => match.Value)
                .Order(StringComparer.Ordinal),
        ];

        var a = declarations(left);
        var b = declarations(right);

        // Two empty reads are not "the same".
        return a.Count > 0 && a.SequenceEqual(b, StringComparer.Ordinal);
    }

    /// <summary>The strings whose presence allows an entry to differ between the two packs.</summary>
    /// <remarks>
    /// The shipping title is not one of them: every binary carries it, so it would allow every difference.
    /// </remarks>
    private static readonly string[] Licensed =
    [
        ReleaseLayout.PackId,
        ReleaseLayout.TestPackId,
        ReleaseLayout.TestPackTitle,
    ];

    /// <summary>
    /// Compares two packages' entries: how many differ, and which of those mention none of
    /// <see cref="Licensed"/>.
    /// </summary>
    private static (int Differing, List<string> Offenders) Compare(
        Dictionary<string, byte[]> left,
        Dictionary<string, byte[]> right)
    {
        var differing = 0;
        var offenders = new List<string>();

        foreach (var (name, bytes) in left.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (!right.TryGetValue(name, out var other) || bytes.AsSpan().SequenceEqual(other))
            {
                continue;
            }

            // `vpk` writes one declaration per extension in the order it first meets them, and the suite's
            // stub, `BrowserAI (suite)_ExecutionStub.exe`, sorts elsewhere. So the order depends on the title.
            // The set is still compared.
            if (name is ContentTypesPart && SameDeclarations(bytes, other))
            {
                continue;
            }

            differing++;

            if (!Array.Exists(Licensed, text => Mentions(bytes, text) || Mentions(other, text)))
            {
                offenders.Add(
                    $"{name} differs ({bytes.Length} vs {other.Length} bytes) and neither copy mentions any of"
                    + $" '{string.Join("', '", Licensed)}', so the two packs did not come from one publish");
            }
        }

        return (differing, offenders);
    }

    /// <summary>Whether some bytes carry a string, in UTF-8 or in UTF-16.</summary>
    private static bool Mentions(byte[] bytes, string text) =>
        bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0
        || bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text)) >= 0;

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

    private static async Task<string> HashAsync(string path) => Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path)));

    private static async Task<int> RunAsync(string executable, string[] arguments)
    {
        var run = await ChildRunner.RunAsync(executable, arguments, Environment.CurrentDirectory, TestDefaults.ProcessHang);

        return run.ExitCode
            ?? throw new TimeoutException($"'{executable}' did not exit within {TestDefaults.ProcessHang} and was terminated. It said: {run.StandardOutput}{run.StandardError}");
    }

    /// <summary>
    /// Waits until Velopack has removed the install root, or the hang detector is out. <c>Update.exe</c>
    /// cannot delete the folder it runs from, so it schedules that and exits.
    /// </summary>
    private static async Task WaitOutTheDeferredRemoval(string directory)
    {
        var deadline = DateTime.UtcNow + TestDefaults.ProcessHang;

        while (Directory.Exists(directory) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(250);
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
