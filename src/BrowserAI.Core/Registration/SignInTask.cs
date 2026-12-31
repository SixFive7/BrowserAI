// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>What a hook did to the per-user logon task.</summary>
/// <param name="Name">The task's name, or <see langword="null"/> when no name could be composed.</param>
/// <param name="Change">What happened.</param>
/// <param name="Detail">A sentence for the log.</param>
/// <param name="UnderWay">The call to the Task Scheduler that was not answered in time (<see cref="TaskReport.UnderWay"/>), or <see langword="null"/>.</param>
/// <param name="CopyFailed">Whether the task's saved copy could not be changed, which a late answer about the task does not make good.</param>
internal sealed record SignInTaskReport(string? Name, TaskChange Change, string Detail, Task<TaskReport>? UnderWay = null, bool CopyFailed = false);

/// <summary>
/// The per-user logon task that starts the background: what it is called, what it runs, and what
/// each installer hook does to it.
/// </summary>
/// <remarks>
/// <para>
/// One task per install root, registered by the install hook, brought up to date by the update hook
/// and removed by the uninstall hook. Its trigger names the installing user, because Windows
/// refuses a token that is not elevated a trigger for any user (<c>0x80070005</c>).
/// </para>
/// <para>
/// What a person did to the task outlives an update: a task they disabled stays disabled, and one
/// they deleted stays away until they start BrowserAI themselves
/// (<see cref="NeverHadOne"/>).
/// </para>
/// <para>
/// The name carries the pack id and the install root's key, so a test pack under a scratch root
/// never touches the real install's task.
/// </para>
/// <para>
/// A registration that fails never fails a hook. It costs the start at sign-in and after an
/// update, until a person's start registers the task again.
/// </para>
/// </remarks>
internal static partial class SignInTask
{
    /// <summary>The argument that starts the executable as the background.</summary>
    public const string BackgroundArgument = "--background";

    /// <summary>The argument that carries the data root the install was made for.</summary>
    public const string DataRootArgument = "--data-root";

    /// <summary>The argument that carries who asked the task for a start, filled from <c>$(Arg0)</c>.</summary>
    public const string StartedByArgument = "--started-by";

    /// <summary>
    /// The action's arguments when the installer named no setting. <c>$(Arg0)</c> stays literal at
    /// sign-in, which is how the background tells the trigger's start from a requested one.
    /// </summary>
    public const string Arguments = BackgroundArgument + " " + StartedByArgument + " $(Arg0)";

    /// <summary>The file in the install root that keeps the definition the hooks last wrote.</summary>
    /// <remarks>
    /// A person's start registers a missing task again from it. It is the only place that still has
    /// the settings the installer was run with. Outside <c>current\</c>, so an update keeps it.
    /// </remarks>
    public const string SavedDefinitionFileName = "background-task.xml";

    /// <summary>The end of the sentence about a scheduler that was still busy when the hook had no more time for it.</summary>
    internal const string InTheTimeLeft = "in the time that the installer leaves.";

    /// <summary>What stands before the scheduler's answer when it came after a hook had given up on it. That answer is the last word on the task.</summary>
    internal const string AnsweredLater = "The Task Scheduler answered later: ";

    /// <summary>
    /// Whether an install has never had its task, because it comes from a version without one: no background has
    /// run for its data yet.
    /// </summary>
    /// <remarks>
    /// Every version with a task has a background, and only a background installs an update. So a task that is
    /// missing at any later update was deleted by a person, and stays away until that person starts BrowserAI.
    /// <see cref="SavedDefinitionFileName"/> tells nothing about that, because it can fail by itself. A file under the
    /// folder's name counts as well: no background can make its folder there, and one may have run.
    /// </remarks>
    /// <param name="dataRoot">The data root of the install.</param>
    public static bool NeverHadOne(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);

        return !Path.Exists(Path.Combine(dataRoot, BackgroundRecord.DirectoryName));
    }

    /// <summary>The task's name for one pack id and one install root, in the scheduler's root folder.</summary>
    /// <param name="appId">The Velopack pack id: <c>BrowserAI.app</c>, or the tests' <c>BrowserAI.app.test</c>.</param>
    /// <param name="installRoot">The install root.</param>
    public static string NameFor(string appId, string installRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);

        return $"{appId} sign-in {RootKey.For(installRoot)}";
    }

    /// <summary>The task's Task Scheduler 1.2 definition.</summary>
    /// <remarks>
    /// <para>
    /// <c>IgnoreNew</c> keeps the task from starting a second background while one runs.
    /// <c>DisallowStartIfOnBatteries</c> is false, or a laptop on battery would start nothing.
    /// <c>ExecutionTimeLimit</c> <c>PT0S</c> is no limit; the default ends the process after three
    /// days. <c>Priority</c> 5 starts the background at Normal, and it lowers itself first thing
    /// (<see cref="Interop.ProcessPriority"/>). The default 7 would also give memory priority 2
    /// where 5 gives 4, which every browser would inherit.
    /// </para>
    /// <para>
    /// The description tells a person what deleting the task costs. A start from the Start Menu
    /// registers it again from <see cref="DefinitionToRegisterAsync"/>.
    /// </para>
    /// </remarks>
    /// <param name="appImage">What the task starts: <c>&lt;install root&gt;\current\BrowserAI.exe</c>.</param>
    /// <param name="userSid">The installing user's SID.</param>
    /// <param name="installRoot">The install root, for the description.</param>
    /// <param name="arguments">The action's arguments: <see cref="ArgumentsFor"/>, or <see cref="Arguments"/> when the installer named no setting.</param>
    /// <param name="disabled">Whether the task is registered as disabled, for one that a person disabled.</param>
    public static string DefinitionFor(string appImage, string userSid, string installRoot, string arguments = Arguments, bool disabled = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appImage);
        ArgumentException.ThrowIfNullOrWhiteSpace(userSid);
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);

        var image = SecurityElement.Escape(appImage);
        var sid = SecurityElement.Escape(userSid);
        var root = SecurityElement.Escape(installRoot);
        var action = SecurityElement.Escape(arguments);

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>BrowserAI</Author>
                <Description>Starts BrowserAI, installed in {root}, when you sign in, when you start it from the Start Menu and after an update. BrowserAI then runs in the background and holds its browser sessions, its page and its updates. While this task is disabled, BrowserAI does not start. Deleting it keeps BrowserAI from starting at sign-in until it is started from the Start Menu, which registers the task again. If that fails, the start says why in BrowserAI's log.</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{sid}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{sid}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <StartWhenAvailable>false</StartWhenAvailable>
                <Enabled>{(disabled ? "false" : "true")}</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{image}</Command>
                  <Arguments>{action}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    /// <summary>The action's arguments for the settings the installer named.</summary>
    /// <remarks>
    /// A running BrowserAI reads no <c>BROWSERAI_</c> variable, so the hooks write what they find in
    /// the installer's environment here. Trailing separators are taken off, because a backslash
    /// before the closing quote would escape it on the process's command line.
    /// </remarks>
    /// <param name="dataRoot">The data root the installer named, or <see langword="null"/> for the default.</param>
    /// <param name="updateSource">The update source the installer named, or <see langword="null"/> for the production feed.</param>
    /// <param name="homes">The folders of the AI apps' settings the installer named, for the test pack, or <see langword="null"/>.</param>
    public static string ArgumentsFor(string? dataRoot, string? updateSource, AppHomes? homes = null)
    {
        var arguments = BackgroundArgument;

        if (dataRoot is { Length: > 0 })
        {
            arguments += $" {DataRootArgument} \"{WithoutTrailingSeparators(dataRoot)}\"";
        }

        if (updateSource is { Length: > 0 })
        {
            arguments += $" {UpdateSource.Argument} \"{updateSource.TrimEnd('\\', '/')}\"";
        }

        foreach (var (variable, folder) in homes?.Folders ?? AppHomes.None.Folders)
        {
            arguments += $" {AppHomes.Argument} \"{variable}={WithoutTrailingSeparators(folder)}\"";
        }

        return arguments + " " + StartedByArgument + " $(Arg0)";
    }

    /// <summary>A path with every trailing separator taken off, down to its root and never into it.</summary>
    /// <remarks>
    /// Every one, because <c>C:\data\\</c> trimmed once still ends in a backslash. A root keeps its
    /// separator, because <c>C:</c> alone means the current directory on that drive.
    /// </remarks>
    private static string WithoutTrailingSeparators(string path)
    {
        var trimmed = path;

        while (Path.TrimEndingDirectorySeparator(trimmed) is var shorter && shorter.Length < trimmed.Length)
        {
            trimmed = shorter;
        }

        return trimmed;
    }

    /// <summary>The data root a definition's action names, or <see langword="null"/> for the default.</summary>
    /// <remarks>
    /// A start from the Start Menu and Velopack's start after an update carry no arguments of ours,
    /// and the background's pipe is named for the data root, so they read it from the saved
    /// definition.
    /// </remarks>
    public static string? DataRootIn(string? definition) =>
        QuotedIn(definition, SavedDataRoot()) is { } root && Path.IsPathFullyQualified(root) ? root : null;

    /// <summary>The update source a definition's action names, or <see langword="null"/> for the production feed.</summary>
    /// <remarks>
    /// The update hook has no installer's environment, so it reads the source the install hook wrote
    /// back from the saved definition.
    /// </remarks>
    public static string? UpdateSourceIn(string? definition) => QuotedIn(definition, SavedUpdateSource());

    /// <summary>
    /// The folders of the AI apps' settings a definition's action names: all of them, or none when
    /// one of them cannot be used (<see cref="AppHomes.Of"/>).
    /// </summary>
    public static AppHomes AppHomesIn(string? definition) =>
        ArgumentsIn(definition) is { } arguments
            ? AppHomes.Of(SavedAppHome().Matches(arguments).Select(match => match.Groups["value"].Value))
            : AppHomes.None;

    /// <summary>One quoted value of a definition's action, as <see cref="ArgumentsFor"/> writes it.</summary>
    private static string? QuotedIn(string? definition, Regex argument) =>
        ArgumentsIn(definition) is { } arguments && argument.Match(arguments) is { Success: true } named
            ? named.Groups["value"].Value
            : null;

    /// <summary>The arguments of a definition's action.</summary>
    private static string? ArgumentsIn(string? definition)
    {
        if (definition is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            return XDocument.Parse(definition).Descendants()
                .FirstOrDefault(element => element.Name.LocalName == "Arguments")?.Value;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"(^|\s)--data-root\s+""(?<value>[^""]+)""")]
    private static partial Regex SavedDataRoot();

    [GeneratedRegex(@"(^|\s)--update-source\s+""(?<value>[^""]+)""")]
    private static partial Regex SavedUpdateSource();

    [GeneratedRegex(@"(^|\s)--(?:app|harness)-home\s+""(?<value>[^""]+)""")]
    private static partial Regex SavedAppHome();

    /// <summary>
    /// The definition the hooks last wrote for an install, whether or not the scheduler took it, or
    /// <see langword="null"/> when there is none. A file without text is none.
    /// </summary>
    /// <param name="installRoot">The install.</param>
    /// <param name="clock">What the wait for a program that has the file open is counted on, or <see langword="null"/> for the PC's clock.</param>
    public static async Task<string?> SavedDefinitionAsync(string installRoot, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);

        var saved = (await TextRecord.ReadAsync(Path.Combine(installRoot, SavedDefinitionFileName), clock).ConfigureAwait(false)).Text;

        return string.IsNullOrWhiteSpace(saved) ? null : saved;
    }

    /// <summary>
    /// The definition to register a missing task from: the copy that the hooks saved. When there is none, the shipping
    /// install's own, which is saved again too. <see langword="null"/> when the install is another, because only its
    /// installer knows what its task has to say.
    /// </summary>
    /// <remarks>
    /// A hook that Velopack ends before its first step for Windows leaves neither the task nor its copy. For a person's
    /// start only: that one brings back a task that the person deleted as well.
    /// </remarks>
    /// <param name="installRoot">The install.</param>
    /// <param name="appId">The pack id, or <see langword="null"/> to take the saved copy and nothing else.</param>
    /// <param name="standardRoot">The folder a shipping install has to be in, or <see langword="null"/> for this user's.</param>
    /// <param name="clock">What the wait for a program that has the copy open is counted on, or <see langword="null"/> for the PC's clock.</param>
    /// <exception cref="IOException">The copy is there and could not be read now. It can be read later.</exception>
    public static async Task<string?> DefinitionToRegisterAsync(string installRoot, string? appId = null, string? standardRoot = null, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);

        var copy = Path.Combine(installRoot, SavedDefinitionFileName);
        var (saved, unreadable) = await TextRecord.ReadAsync(copy, clock).ConfigureAwait(false);

        if (unreadable is not null)
        {
            throw new IOException($"The copy of the task that starts BrowserAI, '{copy}', could not be read: {unreadable}");
        }

        if (!string.IsNullOrWhiteSpace(saved))
        {
            return saved;
        }

        // An uninstall under way takes the copy and the task away, and a task made now would name a program that is gone.
        if (!StandardLocation.IsShipping(appId)
            || StandardLocation.Judge(appId, installRoot, standardRoot ?? StandardLocation.InstallRoot) is not null
            || SettingsRegistration.UninstallUnderWayIn(installRoot))
        {
            return null;
        }

        var definition = DefinitionFor(Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName), NamedPipes.CurrentUserSid(), installRoot);

        try
        {
            await TextRecord.WriteAsync(copy, definition, ProcessBounds.SavedTaskPatience).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The task is what starts BrowserAI. The next start that finds neither makes both again.
        }

        return definition;
    }

    /// <summary>What one installer hook does to the task: register it, bring it up to date, or remove it.</summary>
    /// <param name="intent">Which hook is running.</param>
    /// <param name="target">The install the hook runs in.</param>
    /// <param name="dataRoot">The data root of that install.</param>
    /// <param name="appId">The pack id, or <see langword="null"/> when the locator gave none.</param>
    /// <param name="tasks">The scheduler.</param>
    /// <param name="logger">Where the outcome is recorded.</param>
    /// <param name="arguments">The action's arguments (<see cref="ArgumentsFor"/>).</param>
    /// <param name="patience">
    /// How long the hook can wait for the scheduler now, or <see langword="null"/> for as long as one call may take. A call
    /// that is not answered by then goes on (<see cref="AnsweredAsync"/>).
    /// </param>
    /// <param name="clock">What that is counted on, or <see langword="null"/> for the PC's clock.</param>
    /// <returns>What happened.</returns>
    public static async Task<SignInTaskReport> ApplyAsync(
        RegistrationIntent intent,
        RegistrationTarget target,
        string dataRoot,
        string? appId,
        ILogonTasks tasks,
        ILogger logger,
        string arguments = Arguments,
        TimeSpan? patience = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(logger);

        SignInTaskReport report;

        if (appId is not { Length: > 0 })
        {
            report = new SignInTaskReport(
                null,
                TaskChange.Failed,
                "The pack id is unknown, so the task that starts BrowserAI has no name and was not changed. BrowserAI starts again only once it is reinstalled.");
        }
        else
        {
            report = await ChangeTheTaskAndItsCopyAsync(intent, target, dataRoot, NameFor(appId, target.InstallRoot), tasks, arguments, patience ?? Timeout.InfiniteTimeSpan, clock ?? TimeProvider.System).ConfigureAwait(false);
        }

        SignInTaskLog.Changed(logger, report.Detail);

        return report;
    }

    /// <summary>
    /// The task first, then the copy saved beside the install, each with a failure of its own, so
    /// that the sentence says which part failed. A failed copy is a failure too: a person's start
    /// could not register the task again once it goes missing.
    /// </summary>
    private static async Task<SignInTaskReport> ChangeTheTaskAndItsCopyAsync(
        RegistrationIntent intent,
        RegistrationTarget target,
        string dataRoot,
        string name,
        ILogonTasks tasks,
        string arguments,
        TimeSpan patience,
        TimeProvider clock)
    {
        var saved = Path.Combine(target.InstallRoot, SavedDefinitionFileName);
        var removing = intent is RegistrationIntent.Uninstall;
        string? definition = null;
        TaskReport outcome;

        try
        {
            if (removing)
            {
                outcome = await inTimeAsync(tasks.RemoveAsync(name)).ConfigureAwait(false);
            }
            else
            {
                var image = Path.Combine(target.InstallRoot, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName);
                var user = NamedPipes.CurrentUserSid();

                definition = DefinitionFor(image, user, target.InstallRoot, arguments);

                outcome = intent is RegistrationIntent.Update
                    ? await inTimeAsync(tasks.ReplaceAsync(name, definition, DefinitionFor(image, user, target.InstallRoot, arguments, disabled: true), orCreate: NeverHadOne(dataRoot))).ConfigureAwait(false)
                    : await inTimeAsync(tasks.RegisterAsync(name, definition)).ConfigureAwait(false);

                if (outcome.Change is TaskChange.NotRegistered)
                {
                    outcome = outcome with { Detail = $"The task '{name}' was deleted, and the update leaves it so. A start from the Start Menu registers it again." };
                }
            }
        }
#pragma warning disable CA1031 // A hook must not fail on the task: a sentence in the installer's log, and the install goes on.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return new SignInTaskReport(name, TaskChange.Failed, $"The task '{name}' was not changed: {failure.Message}");
        }

        try
        {
            if (definition is { } written)
            {
                // Saved whatever the scheduler said: a task the hook could not register is exactly the one a
                // person's start will find missing. Moved into place, so that a full disk or a hook that is ended
                // meanwhile leaves the old copy or the new one, and never an empty one.
                await TextRecord.WriteAsync(saved, written, ProcessBounds.SavedTaskPatience).ConfigureAwait(false);
            }
            else
            {
                await FileSystemThread.DeleteFileAsync(saved).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // As above: the copy's failure is a sentence too, and the install goes on.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return new SignInTaskReport(
                name,
                TaskChange.Failed,
                $"{outcome.Detail} Its saved copy, {SavedDefinitionFileName}, could not be {(removing ? "deleted" : "written")}: {failure.Message}",
                outcome.UnderWay,
                CopyFailed: true);
        }

        return new SignInTaskReport(name, outcome.Change, outcome.Detail, outcome.UnderWay);

        async Task<TaskReport> inTimeAsync(Task<TaskReport> call)
        {
            try
            {
                return await call.WaitAsync(patience, clock).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return new TaskReport(TaskChange.Failed, $"The Task Scheduler did not answer about the task '{name}' {InTheTimeLeft}", CanStillCome: true) { UnderWay = call };
            }
        }
    }

    /// <summary>
    /// Waits for a call to the Task Scheduler that was not answered in time, and says what came of it. The call is made by a
    /// thread of this process, so a hook that ends before it asks for nothing: the task of a removed install would stay.
    /// </summary>
    /// <param name="report">What the hook did to the task.</param>
    /// <param name="patience">How long the hook can still wait.</param>
    /// <param name="clock">What that is counted on.</param>
    public static async Task<SignInTaskReport?> AnsweredAsync(SignInTaskReport? report, TimeSpan patience, TimeProvider clock)
    {
        if (report?.UnderWay is not { } call)
        {
            return report;
        }

        try
        {
            var late = await toItsAnswerAsync().WaitAsync(patience, clock).ConfigureAwait(false);

            return report with
            {
                Change = report.CopyFailed ? TaskChange.Failed : late.Change,
                Detail = $"{report.Detail} {AnsweredLater}{late.Detail}",
                UnderWay = null,
            };
        }
        catch (TimeoutException)
        {
            return report;
        }

        // A hook with little time gives up on a call before the call gives up on the scheduler. What the call comes to
        // then is only the word that it did, with what still runs.
        async Task<TaskReport> toItsAnswerAsync()
        {
            var come = await call.ConfigureAwait(false);

            return come.UnderWay is { } still ? await still.ConfigureAwait(false) : come;
        }
    }
}

/// <summary>Log messages for the sign-in task.</summary>
internal static partial class SignInTaskLog
{
    /// <summary>What a hook did to the task.</summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Sign-in task: {Detail}")]
    public static partial void Changed(ILogger logger, string detail);
}
