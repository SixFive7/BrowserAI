// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Text.RegularExpressions;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A file that is not a Windows program is refused, with its path, before anything is created, at every
/// way into <see cref="JobLauncher"/>.
/// </summary>
/// <remarks>
/// <para>
/// Handed to <c>CreateProcessW</c>, a text file with an <c>.exe</c> name puts Windows' dialog
/// "Unsupported 16-Bit Application" on the screen and holds the call until somebody closes it.
/// </para>
/// <para>
/// No such file reaches <c>CreateProcessW</c> here, whatever the launcher does: each way in is handed
/// no environment, and reads the file before it. A launcher that lets the file through throws
/// <see cref="ArgumentNullException"/> at the environment.
/// </para>
/// </remarks>
internal sealed partial class NotAProgramTests
{
    /// <summary>What a refusal before <c>CreateProcessW</c> carries: <c>ERROR_BAD_EXE_FORMAT</c>.</summary>
    private const int ErrorBadExeFormat = 193;

    /// <summary>How a refusal is asked for in <c>JobLauncher.cs</c>.</summary>
    private const string TheCheck = "await RefuseWhatIsNotAProgramAsync(command)";

    /// <summary>
    /// The call this file looks for, in two parts, so that the scan for a launch without
    /// <c>CreateNoWindow</c> does not read this file as one.
    /// </summary>
    private const string TheCall = "CreateProcess" + "W(";

    /// <summary>The call's declaration, which is not a call.</summary>
    private const string TheDeclaration = "static partial bool " + TheCall;

    [Test]
    [Arguments(nameof(JobLauncher.Start))]
    [Arguments(nameof(JobLauncher.StartOutsideAnyJob))]
    public async Task EachWayInRefusesAFileThatIsNotAProgramBeforeAnythingIsCreated(string way)
    {
        using var scratch = await ScratchDirectory.CreateAsync("not-a-program");

        var text = Path.Combine(scratch.Path, "RegisterAI.exe");

        await InstalledLayout.WriteSomethingThatIsNotAnExecutableAsync(text);

        // The header is read with one try.
        await KeptOnRed.WaitUntilOthersLetGoAsync(scratch.Path);

        var refused = await Assert.ThrowsAsync<Win32Exception>(() => StartThroughAsync(way, text, scratch.Path));

        await Assert.That(refused!.NativeErrorCode).IsEqualTo(ErrorBadExeFormat);
        await Assert.That(refused.Message).Contains(text);

        // The control: a program goes past the read and stops at the environment it was not handed.
        _ = await Assert.ThrowsAsync<ArgumentNullException>(() => StartThroughAsync(way, Path.Combine(Environment.SystemDirectory, "cmd.exe"), scratch.Path));
    }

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

        // Each header is read with one try.
        await KeptOnRed.WaitUntilOthersLetGoAsync(scratch.Path);

        await Assert.That(await JobLauncher.WhyNotAProgramAsync(windowed)).IsNull();
        await Assert.That(await JobLauncher.WhyNotAProgramAsync(console)).IsNull();

        // Real ones: a console program, the test host itself, and a windowed one.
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

    /// <summary>A file that is not there and an app execution alias are left to the start.</summary>
    /// <remarks>
    /// Nothing can read an alias's header: the Store's PowerShell 7.7.1 refuses the open with
    /// <c>ERROR_CANT_ACCESS_FILE</c>. So an alias is let through for being an alias, and not by its header.
    /// </remarks>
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

    /// <summary>A way in that is added later cannot start a file unread.</summary>
    /// <remarks>
    /// Read as text, with a control in each direction. The count of calls keeps a scan that finds none from
    /// passing.
    /// </remarks>
    [Test]
    public async Task EveryMethodThatCallsCreateProcessRefusesWhatIsNotAProgramFirst()
    {
        var file = RepositoryLayout.ProductSourceFiles.Single(candidate => candidate.Name is "JobLauncher.cs");
        var code = await RepositoryLayout.ReadCodeAsync(file);

        await Assert.That(LaunchesIn(code).Count).IsEqualTo(1);
        await Assert.That(string.Join(", ", LaunchesWithoutTheCheck(code))).IsEmpty();

        await Assert.That(LaunchesWithoutTheCheck(Synthetic(checks: false))).IsEquivalentTo(["Launch"]);
        await Assert.That(LaunchesWithoutTheCheck(Synthetic(checks: true))).IsEmpty();
    }

    /// <summary>Starts through one way in, with no environment, so that nothing can be created.</summary>
    private static async Task StartThroughAsync(string way, string command, string directory)
    {
        using var job = JobObject.CreateKillOnClose();

        IReadOnlyDictionary<string, string> none = null!;

        switch (way)
        {
            case nameof(JobLauncher.Start):
                (await JobLauncher.Start(job, command, [], directory, none)).Dispose();
                break;
            case nameof(JobLauncher.StartOutsideAnyJob):
                (await JobLauncher.StartOutsideAnyJob(command, [], directory, none)).Dispose();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(way), way, "not a way into JobLauncher");
        }
    }

    /// <summary>Where <c>CreateProcessW</c> is called in the code, its declaration left out.</summary>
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
    [GeneratedRegex(@"^    (?:public|private|internal)\s+static\s+(?:async\s+)?\S+\s+(?<name>\w+)\(", RegexOptions.Multiline)]
    private static partial Regex Signature();
}
