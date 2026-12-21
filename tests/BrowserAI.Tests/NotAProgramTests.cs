// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Text.RegularExpressions;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A file that is not a Windows program is refused, with its path, before anything is
/// created, at every way into <see cref="JobLauncher"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-21</b>, after a text file named <c>RegisterAI.exe</c>, handed to
/// <c>CreateProcessW</c>, put Windows' dialog <i>"Unsupported 16-Bit Application"</i> on
/// the screen and held the call until the dialog was closed
/// (<see cref="JobLauncher.WhyNotAProgramAsync"/>).
/// </para>
/// <para>
/// ⚠️ <b>NO FILE THAT IS NOT A PROGRAM REACHES <c>CreateProcessW</c> HERE, WHATEVER THE
/// LAUNCHER DOES.</b> Each way in is handed no environment, and every way reads the file
/// before any argument but the job and the file itself, so a launcher that refuses the file throws the
/// refusal and one that lets it through throws <see cref="ArgumentNullException"/> at the
/// environment, both before anything is created. That is how these arms were planted red,
/// with the refusal taken out, and it needs no seam in the product.
/// </para>
/// </remarks>
internal sealed partial class NotAProgramTests
{
    /// <summary>What a refusal before <c>CreateProcessW</c> carries: <c>ERROR_BAD_EXE_FORMAT</c>.</summary>
    private const int ErrorBadExeFormat = 193;

    /// <summary>How a refusal is asked for in <c>JobLauncher.cs</c>.</summary>
    private const string TheCheck = "await RefuseWhatIsNotAProgramAsync(command)";

    /// <summary>
    /// The call this file looks for, spelled in two parts, as <c>HouseRuleTests</c> spells it, so
    /// that the scan for a launch without <c>CreateNoWindow</c> does not read this file as one.
    /// </summary>
    private const string TheCall = "CreateProcess" + "W(";

    /// <summary>The call's declaration, which is not a call.</summary>
    private const string TheDeclaration = "static partial bool " + TheCall;

    /// <summary>
    /// Each way into the launcher refuses a text file named as a program with
    /// <c>ERROR_BAD_EXE_FORMAT</c> and the file's path, and lets a program through.
    /// </summary>
    /// <param name="way">The way in.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(nameof(JobLauncher.Start))]
    [Arguments(nameof(JobLauncher.StartOutsideAnyJob))]
    [Arguments(nameof(JobLauncher.StartInJob))]
    public async Task EachWayInRefusesAFileThatIsNotAProgramBeforeAnythingIsCreated(string way)
    {
        using var scratch = await ScratchDirectory.CreateAsync("not-a-program");

        var text = Path.Combine(scratch.Path, "RegisterAI.exe");

        await InstalledLayout.WriteSomethingThatIsNotAnExecutableAsync(text);

        var refused = await Assert.ThrowsAsync<Win32Exception>(() => StartThroughAsync(way, text, scratch.Path));

        await Assert.That(refused!.NativeErrorCode).IsEqualTo(ErrorBadExeFormat);
        await Assert.That(refused.Message).Contains(text);

        // The control: a program goes past the read through the same way, and stops at
        // the environment it was not handed.
        _ = await Assert.ThrowsAsync<ArgumentNullException>(() => StartThroughAsync(way, Path.Combine(Environment.SystemDirectory, "cmd.exe"), scratch.Path));
    }

    /// <summary>
    /// Only a file whose PE header declares the Windows subsystem or the console subsystem
    /// is let through: a text file, an empty file, a DOS header alone and a header that
    /// declares any other subsystem are refused, each naming the file.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task OnlyAHeaderThatDeclaresAWindowedOrAConsoleProgramIsLetThrough()
    {
        using var scratch = await ScratchDirectory.CreateAsync("not-a-program-headers");

        async Task<string> headerAsync(string name, int subsystem)
        {
            var path = Path.Combine(scratch.Path, name);
            await InstalledLayout.WritePortableExecutableAsync(path, subsystem);
            return path;
        }

        var windowed = await headerAsync("windowed.exe", PeSubsystem.WindowsGui);
        var console = await headerAsync("console.exe", PeSubsystem.WindowsCui);
        var native = await headerAsync("native.exe", 1);
        var efi = await headerAsync("efi.exe", 10);

        var text = Path.Combine(scratch.Path, "text.exe");
        await InstalledLayout.WriteSomethingThatIsNotAnExecutableAsync(text);

        var empty = Path.Combine(scratch.Path, "empty.exe");
        await File.WriteAllBytesAsync(empty, []);

        // "MZ" and a DOS header whose pointer to a PE header is zero.
        var dos = Path.Combine(scratch.Path, "dos.exe");
        var dosHeader = new byte[0x40];
        dosHeader[0] = (byte)'M';
        dosHeader[1] = (byte)'Z';
        await File.WriteAllBytesAsync(dos, dosHeader);

        await Assert.That(await JobLauncher.WhyNotAProgramAsync(windowed)).IsNull();
        await Assert.That(await JobLauncher.WhyNotAProgramAsync(console)).IsNull();

        // The real ones beside them: a console program, the test host itself, and a
        // windowed one.
        await Assert.That(await JobLauncher.WhyNotAProgramAsync(Path.Combine(Environment.SystemDirectory, "cmd.exe"))).IsNull();
        await Assert.That(await JobLauncher.WhyNotAProgramAsync(Environment.ProcessPath!)).IsNull();
        await Assert.That(await JobLauncher.WhyNotAProgramAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))).IsNull();

        foreach (var refused in new[] { native, efi, text, empty, dos })
        {
            var why = await JobLauncher.WhyNotAProgramAsync(refused);

            await Assert.That(why).IsNotNull().Because($"'{Path.GetFileName(refused)}' is not a Windows program and was let through");
            await Assert.That(why!).Contains(refused);
        }

        await Assert.That((await JobLauncher.WhyNotAProgramAsync(native))!).Contains("subsystem 1");
        await Assert.That((await JobLauncher.WhyNotAProgramAsync(efi))!).Contains("subsystem 10");
    }

    /// <summary>
    /// A file that is not there and an app execution alias are left to the start, which
    /// answers them as it did before the read.
    /// </summary>
    /// <remarks>
    /// <b>The alias is the PowerShell the search path names</b>, an alias exactly when it is
    /// under <c>%LOCALAPPDATA%\Microsoft\WindowsApps</c>, as
    /// <c>JobContainmentTests.OnlyAnAppExecutionAliasTakesThePackagedLaunch</c> reads it. Its
    /// header cannot be read, which is the control that the alias is let through by being an
    /// alias and not by its header: measured 2026-12-21, the Store's PowerShell 7.7.1 refuses
    /// the open with <c>ERROR_CANT_ACCESS_FILE</c>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFileThatIsNotThereAndAnAppExecutionAliasAreLeftToTheStart()
    {
        using var scratch = await ScratchDirectory.CreateAsync("not-a-program-left");

        await Assert.That(await JobLauncher.WhyNotAProgramAsync(Path.Combine(scratch.Path, "absent.exe"))).IsNull();

        var shell = Shells.PowerShell;

        await Assert.That(shell).IsNotNull().Because("no pwsh.exe is on the search path, and every PowerShell driver runs under it");

        if (JobLauncher.IsAppExecutionAlias(shell!))
        {
            await Assert.That(await PeSubsystem.OfAsync(shell!)).IsNull().Because($"the alias '{shell}' has a header that can be read, so this proves nothing about letting an alias through");
        }

        await Assert.That(await JobLauncher.WhyNotAProgramAsync(shell!)).IsNull();
    }

    /// <summary>
    /// Every method of <c>JobLauncher.cs</c> that calls <c>CreateProcessW</c> awaits the
    /// refusal before the call, so a way in added later cannot start a file unread.
    /// </summary>
    /// <remarks>
    /// Read as text, with a synthetic control in each direction. The count of calls is held
    /// as well, two today, so a scan that found none could not pass.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryMethodThatCallsCreateProcessRefusesWhatIsNotAProgramFirst()
    {
        var file = RepositoryLayout.ProductSourceFiles.Single(candidate => candidate.Name is "JobLauncher.cs");
        var code = await RepositoryLayout.ReadCodeAsync(file);

        await Assert.That(LaunchesIn(code).Count).IsEqualTo(2);
        await Assert.That(string.Join(", ", LaunchesWithoutTheCheck(code))).IsEmpty();

        await Assert.That(LaunchesWithoutTheCheck(Synthetic(checks: false))).IsEquivalentTo(["Launch"]);
        await Assert.That(LaunchesWithoutTheCheck(Synthetic(checks: true))).IsEmpty();
    }

    /// <summary>Starts through one way in, with no environment, so nothing can be created.</summary>
    /// <param name="way">The way in.</param>
    /// <param name="command">The file to start.</param>
    /// <param name="directory">The working directory.</param>
    /// <returns>The task, which always faults.</returns>
    private static async Task StartThroughAsync(string way, string command, string directory)
    {
        using var job = JobObject.CreateKillOnClose();

        // No environment: see the class remarks.
        IReadOnlyDictionary<string, string> none = null!;

        switch (way)
        {
            case nameof(JobLauncher.Start):
                (await JobLauncher.Start(job, command, [], directory, none)).Dispose();
                break;
            case nameof(JobLauncher.StartOutsideAnyJob):
                (await JobLauncher.StartOutsideAnyJob(command, [], directory, none)).Dispose();
                break;
            case nameof(JobLauncher.StartInJob):
                (await JobLauncher.StartInJob(job, command, [], directory, none)).Dispose();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(way), way, "not a way into JobLauncher");
        }
    }

    /// <summary>Where <c>CreateProcessW</c> is called in the code, its declaration left out.</summary>
    /// <param name="code">The code, its comment lines left out.</param>
    /// <returns>The offsets of the calls.</returns>
    private static List<int> LaunchesIn(string code)
    {
        var calls = new List<int>();

        for (var at = code.IndexOf(TheCall, StringComparison.Ordinal); at >= 0; at = code.IndexOf(TheCall, at + 1, StringComparison.Ordinal))
        {
            var lineStart = code.LastIndexOf('\n', at, StringComparison.Ordinal) + 1;
            var lineEnd = code.IndexOf('\n', at, StringComparison.Ordinal);
            var line = code[lineStart..(lineEnd < 0 ? code.Length : lineEnd)];

            if (!line.Contains(TheDeclaration, StringComparison.Ordinal))
            {
                calls.Add(at);
            }
        }

        return calls;
    }

    /// <summary>The methods whose call of <c>CreateProcessW</c> no refusal comes before.</summary>
    /// <param name="code">The code, its comment lines left out.</param>
    /// <returns>Their names, one per call.</returns>
    private static List<string> LaunchesWithoutTheCheck(string code)
    {
        var signatures = Signature().Matches(code);
        var missing = new List<string>();

        foreach (var at in LaunchesIn(code))
        {
            var method = signatures.LastOrDefault(signature => signature.Index < at);
            var body = code[(method?.Index ?? 0)..at];

            if (!body.Contains(TheCheck, StringComparison.Ordinal))
            {
                missing.Add(method?.Groups["name"].Value ?? "<no method>");
            }
        }

        return missing;
    }

    /// <summary>A launcher of one method, with or without the refusal before its call.</summary>
    /// <param name="checks">Whether the refusal is there.</param>
    /// <returns>The code.</returns>
    private static string Synthetic(bool checks) => string.Join(
        '\n',
        [
            "internal static partial class JobLauncher",
            "{",
            "    public static async Task<int> Launch(string command)",
            "    {",
            "        ArgumentNullException.ThrowIfNull(command);",
            checks ? "        " + TheCheck + ".ConfigureAwait(false);" : string.Empty,
            "        if (!" + TheCall + "command, commandLine))",
            "        {",
            "        }",
            "        return 0;",
            "    }",
            string.Empty,
            "    private " + TheDeclaration + "string command, Span<char> commandLine);",
            "}",
        ]);

    /// <summary>A method's signature at the class's member indent, its name captured.</summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex(@"^    (?:public|private|internal)\s+static\s+(?:async\s+)?\S+\s+(?<name>\w+)\(", RegexOptions.Multiline)]
    private static partial Regex Signature();
}
