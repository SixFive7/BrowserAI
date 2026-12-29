// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Rules of this repository that no compiler checks, each held by a scan that reads the tree as text.
/// </summary>
/// <remarks>
/// A scan that matches nothing looks the same as a clean tree. So each scan has a control in both
/// directions and a floor under how much it read. The words it looks for are put together from parts,
/// because this file is in the tree that is read.
/// </remarks>
internal sealed partial class HouseRuleTests
{
    [Test]
    public async Task EverySourceFileCarriesTheTwoLineSpdxHeader()
    {
        // The licence forbids the bare FSL-1.1-MIT identifier, so the LicenseRef- form is asked for.
        var offenders = new List<string>();

        foreach (var file in Scope())
        {
            // The first lines only: a file that mentions SPDX further down has no header.
            var head = string.Join('\n', (await File.ReadAllLinesAsync(file.FullName)).Take(4));

            if (!head.Contains("SPDX-FileCopyrightText", StringComparison.Ordinal))
            {
                offenders.Add($"{Relative(file)}: no SPDX-FileCopyrightText line in the first four");
            }

            if (!head.Contains("SPDX-License-Identifier: LicenseRef-", StringComparison.Ordinal))
            {
                offenders.Add($"{Relative(file)}: no SPDX-License-Identifier line in the LicenseRef- form");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // Not vacuous: a scope that stopped resolving would leave nothing to check.
        await Assert.That(Scope().Count).IsGreaterThan(200);
    }

    [Test]
    public async Task NoTestInTheTreeIsSkipped()
    {
        // Comments are taken out, because one may name the attribute.
        var needle = "[" + "Skip";
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.SourceAndScriptFiles.Where(file => file.Extension is ".cs"))
        {
            if ((await RepositoryLayout.ReadCodeAsync(file)).Contains(needle, StringComparison.Ordinal))
            {
                offenders.Add($"{Relative(file)}: carries a skip attribute");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // Not covered: a test that is skipped at run time because something it depends on failed. That is a
        // consequence of a red test, and the run's summary carries it.
        await Assert.That(RepositoryLayout.SourceAndScriptFiles.Count(file => file.Extension is ".cs")).IsGreaterThan(100);
    }

    /// <summary>
    /// Every process this tree starts is started without a console window, asserted at each launch.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Redirecting the streams does not suppress the window (internals/kb/windows/processes.md). A run from
    /// a terminal does not show that, because the child joins the terminal's own console. Started by a
    /// program without a console, each such launch puts a terminal window on the screen.
    /// </para>
    /// <para>
    /// In a script the flag is <c>windowsHide: true</c> for Node, and <c>-WindowStyle Hidden</c> or
    /// <c>-NoNewWindow</c> for PowerShell. A Windows-subsystem binary is not credited with the flag, which
    /// governs a console and not the window such a program shows: it is started with
    /// <see cref="PrivateDesktop.LaunchAsync"/>.
    /// </para>
    /// <para>
    /// Not seen: a launch through something the scan does not name, and JavaScript inside a C# string. A
    /// flag further than <see cref="LaunchWindowLines"/> lines from the launch does not count, so a method
    /// that returns a half-built <c>ProcessStartInfo</c> is reported.
    /// </para>
    /// </remarks>
    [Test]
    public async Task EveryProcessLaunchInTheTreeSuppressesTheConsoleWindow()
    {
        var offenders = new List<string>();
        var sites = 0;
        var scriptSites = 0;

        foreach (var file in RepositoryLayout.SourceAndScriptFiles)
        {
            if (file.Extension is ".cs")
            {
                var lines = (await RepositoryLayout.ReadCodeAsync(file)).Split('\n');

                foreach (var (line, what) in LaunchSites(lines))
                {
                    sites++;
                    offenders.AddRange(ConsoleOffences(lines, line, what).Select(offence => $"{Relative(file)}: {offence}"));
                }

                continue;
            }

            if (file.Extension is not (".js" or ".cjs" or ".mjs" or ".ps1" or ".psm1"))
            {
                continue;
            }

            var code = CodeOnly(await File.ReadAllTextAsync(file.FullName), file.Extension).Split('\n');

            var offences = ScriptLaunchOffences(code, file.Extension, out var found);

            offenders.AddRange(offences.Select(offence => $"{Relative(file)}: {offence}"));
            scriptSites += found;
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The control: a launch with redirected streams and no flag is found.
        string[] planted =
        [
            "        var start = new Process" + "StartInfo(\"pwsh\")",
            "        {",
            "            RedirectStandardOutput = true,",
            "            UseShellExecute = false,",
            "        };",
        ];

        await Assert.That(LaunchSites(planted).Count).IsEqualTo(1);
        await Assert.That(Window(planted, LaunchSites(planted)[0].Line).Contains(Flag, StringComparison.Ordinal)).IsFalse();

        // The same launch with the flag is not reported.
        var corrected = planted.Take(4).Append("            " + Flag + " = true,").Append("        };").ToArray();

        await Assert.That(Window(corrected, LaunchSites(corrected)[0].Line).Contains(Flag, StringComparison.Ordinal)).IsTrue();
        await Assert.That(ConsoleOffences(corrected, LaunchSites(corrected)[0].Line, LaunchSites(corrected)[0].What)).IsEmpty();

        // A Windows-subsystem binary is not credited with the flag, whether it is named on the launch line or
        // in a local a few lines above it.
        string[] gui =
        [
            "        var start = new Process" + "StartInfo(PublishedSlice." + WindowsSubsystemBinaries[0] + ")",
            "        {",
            "            " + Flag + " = true,",
            "        };",
        ];

        string[] guiThroughALocal =
        [
            "        var app = Path.Combine(root, RegistrationTarget." + WindowsSubsystemBinaries[1] + ");",
            "",
            "        using var process = new Process { StartInfo = new Process" + "StartInfo(app)",
            "        {",
            "            " + Flag + " = true,",
            "        } };",
        ];

        await Assert.That(ConsoleOffences(gui, LaunchSites(gui)[0].Line, LaunchSites(gui)[0].What).Count).IsEqualTo(1);
        await Assert.That(ConsoleOffences(guiThroughALocal, LaunchSites(guiThroughALocal)[0].Line, LaunchSites(guiThroughALocal)[0].What).Count).IsEqualTo(1);

        // The scripts, in both directions, through the reader that the tree goes through, so a comment that
        // mentions a launch is not one.
        await Assert.That(ScriptLaunchOffences(["const c = spawn(node, [], { stdio: 'pipe' });"], ".mjs", out _).Count).IsEqualTo(1);
        await Assert.That(ScriptLaunchOffences(["const c = spawn(node, [], {", "  windowsHide: true,", "});"], ".mjs", out _)).IsEmpty();
        await Assert.That(ScriptLaunchOffences(["cp.execFileSync('pwsh', ['-c', 'x']);"], ".cjs", out _).Count).IsEqualTo(1);
        await Assert.That(ScriptLaunchOffences(CodeOnly("// spawn(node) is how it used to be done\n", ".js").Split('\n'), ".js", out _)).IsEmpty();

        await Assert.That(ScriptLaunchOffences(["Start-Process pwsh -ArgumentList '-NoProfile'"], ".ps1", out _).Count).IsEqualTo(1);
        await Assert.That(ScriptLaunchOffences(["Start-Process pwsh -WindowStyle Hidden -ArgumentList '-NoProfile'"], ".ps1", out _)).IsEmpty();
        await Assert.That(ScriptLaunchOffences(["Start-Process pwsh `", "    -NoNewWindow -Wait"], ".ps1", out _)).IsEmpty();
        await Assert.That(ScriptLaunchOffences(CodeOnly("<#\n.EXAMPLE\n    Start-Process pwsh -ArgumentList x\n#>\n", ".ps1").Split('\n'), ".ps1", out _)).IsEmpty();

        // Not vacuous: launches were read, in C# and in scripts.
        await Assert.That(sites).IsGreaterThanOrEqualTo(8);
        await Assert.That(scriptSites).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>
    /// The Windows-subsystem executables this tree builds, by the names a launch spells them with.
    /// </summary>
    /// <remarks>
    /// By name, so a launch of another such program through a variable is not seen. Velopack's
    /// <c>Setup.exe</c> and <c>Update.exe</c>, run with <c>--silent</c>, are started that way.
    /// </remarks>
    private static readonly string[] WindowsSubsystemBinaries = ["App" + "Executable", "App" + "FileName"];

    /// <summary>
    /// How far above a launch a Windows-subsystem binary may be named and still be read as its executable.
    /// </summary>
    private const int GuiLookbackLines = 10;

    /// <summary>The complaints about one <c>.cs</c> launch.</summary>
    private static List<string> ConsoleOffences(string[] lines, int line, string what)
    {
        var above = string.Join('\n', lines.Skip(Math.Max(0, line - GuiLookbackLines)).Take(Math.Min(line, GuiLookbackLines) + 1));

        if (WindowsSubsystemBinaries.FirstOrDefault(name => above.Contains(name, StringComparison.Ordinal)) is { } gui)
        {
            return [$"{what} starts a Windows-subsystem binary ({gui}), where {Flag} does nothing for the window it shows"
                + " -- start it on a PrivateDesktop through PrivateDesktop.Launch"];
        }

        return Window(lines, line).Contains(Flag, StringComparison.Ordinal)
            ? []
            : [$"{what} with no {Flag} within {LaunchWindowLines} lines"
                + " -- every suite run started by a windowless parent flashes a console window from it"];
    }

    /// <summary>A script's text with its comments blanked, line structure kept.</summary>
    private static string CodeOnly(string text, string suffix)
    {
        var characters = text.ToCharArray();

        foreach (var (start, end) in Harness.Commentary.SpansOf(text, suffix))
        {
            for (var at = start; at < end; at++)
            {
                if (characters[at] is not '\n')
                {
                    characters[at] = ' ';
                }
            }
        }

        return new string(characters);
    }

    /// <summary>A <c>child_process</c> call, bare or through the usual names of the module.</summary>
    [GeneratedRegex(@"(?:(?<![\w.$])|\b(?:cp|childProcess|child_process)\.)(?:spawnSync|spawn|execFileSync|execFile|execSync|exec|fork)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex NodeLaunch();

    /// <summary>Node's spelling of the flag.</summary>
    [GeneratedRegex(@"windowsHide\s*:\s*true", RegexOptions.CultureInvariant)]
    private static partial Regex NodeHide();

    /// <summary>A <c>Start-Process</c> call.</summary>
    [GeneratedRegex(@"\bStart-Process\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PowerShellLaunch();

    /// <summary>What keeps the console of a <c>Start-Process</c> child off the screen.</summary>
    [GeneratedRegex(@"-WindowStyle\s+['""]?Hidden\b|-NoNewWindow\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PowerShellHide();

    /// <summary>The complaints about one script's launches, and how many launches were read.</summary>
    private static List<string> ScriptLaunchOffences(string[] code, string suffix, out int sites)
    {
        var offences = new List<string>();
        sites = 0;

        for (var line = 0; line < code.Length; line++)
        {
            if (suffix is ".ps1" or ".psm1")
            {
                if (!PowerShellLaunch().IsMatch(code[line]))
                {
                    continue;
                }

                sites++;

                // The call is the line and every line that a trailing backtick carries it onto.
                var invocation = code[line];

                for (var next = line; next < code.Length - 1 && next - line < GuiLookbackLines && code[next].TrimEnd().EndsWith('`', StringComparison.Ordinal); next++)
                {
                    invocation += "\n" + code[next + 1];
                }

                if (!PowerShellHide().IsMatch(invocation))
                {
                    offences.Add(
                        $"line {line + 1}: Start-Process with neither -WindowStyle Hidden nor -NoNewWindow"
                        + " -- the child gets a console window of its own on whatever screen is in front of it");
                }

                continue;
            }

            if (!NodeLaunch().IsMatch(code[line]))
            {
                continue;
            }

            sites++;

            if (!NodeHide().IsMatch(Window(code, line)))
            {
                offences.Add(
                    $"line {line + 1}: a child_process launch with no windowsHide: true within {LaunchWindowLines} lines"
                    + " -- Node's spelling of " + Flag + ", and without it a console child of a windowless parent flashes a window");
            }
        }

        return offences;
    }

    /// <summary>
    /// How far below a launch the flag may be set and still count: far enough for every honest launch, and
    /// near enough that whoever reads the launch sees it.
    /// </summary>
    private const int LaunchWindowLines = 40;

    /// <summary>The flag. The managed property and the native creation flag share this name.</summary>
    private const string Flag = "CreateNo" + "Window";

    /// <summary>Every place in one file's lines that starts a process, and what it is.</summary>
    private static List<(int Line, string What)> LaunchSites(string[] lines)
    {
        var managed = "Process" + "StartInfo";
        var native = "CreateProcess" + "W(";
        var found = new List<(int, string)>();

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];

            // The type name and `new ` separately, because the type may be written with its namespace between the
            // two. Without `new ` a `using` would count as a launch.
            if (line.Contains(managed, StringComparison.Ordinal)
                && line.Contains("new ", StringComparison.Ordinal))
            {
                found.Add((index, managed));
            }
            else if (line.Contains(native, StringComparison.Ordinal)
                && !line.Contains("partial", StringComparison.Ordinal)
                && !line.Contains("extern", StringComparison.Ordinal))
            {
                // The declaration is not a launch. It is left out by what declares it and not by its file, so a second
                // call is still seen.
                found.Add((index, native));
            }
        }

        return found;
    }

    /// <summary>No test raises a real toast, by either way to one.</summary>
    /// <remarks>
    /// <para>
    /// The shell draws a toast over whatever the person at the machine is doing, and
    /// <see cref="WindowWatch"/> cannot tell which run raised it.
    /// </para>
    /// <para>
    /// The WinRT projection is banned in <c>tests/BrowserAI.Tests/BannedSymbols.txt</c>, which both test
    /// projects have to read. The other way needs no projection: the runtime class name handed to
    /// <c>RoGetActivationFactory</c>, which is what this reads the tests' code for.
    /// </para>
    /// </remarks>
    [Test]
    public async Task NoTestRaisesARealToast()
    {
        var offenders = new List<string>();
        var read = 0;

        foreach (var file in RepositoryLayout.SourceFilesUnder(["tests"], ["*.cs"]))
        {
            read++;

            var code = CodeOnly(await File.ReadAllTextAsync(file.FullName), ".cs");

            offenders.AddRange(ToastActivations(code).Select(needle =>
                $"{Relative(file)}: names {needle}, which is how a real toast is raised"
                + " -- no ordinary test raises one; the shell draws it over whatever the person at the machine is doing"));
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // Both test projects read the ban, or one of them could reference the projection without an error.
        foreach (var project in new[] { "BrowserAI.Tests.csproj", "BrowserAI.TestProbe.csproj" })
        {
            var file = RepositoryLayout.ProjectFiles.Single(candidate => string.Equals(candidate.Name, project, StringComparison.OrdinalIgnoreCase));
            var text = await File.ReadAllTextAsync(file.FullName);

            await Assert.That(ReadsTheSuitesBans(text)).IsTrue().Because($"{project} must read tests/BrowserAI.Tests/BannedSymbols.txt");
        }

        // The control: the activation is found, and the same words in a comment are not.
        var activation = "var factory = Activate(\"Windows.UI.Notifications." + "ToastNotificationManager\");";

        await Assert.That(ToastActivations(CodeOnly(activation, ".cs")).Count).IsEqualTo(1);
        await Assert.That(ToastActivations(CodeOnly("// " + activation, ".cs"))).IsEmpty();
        await Assert.That(ReadsTheSuitesBans("<AdditionalFiles Include=\"..\\BrowserAI.Tests\\" + "BannedSymbols.txt\" />")).IsTrue();
        await Assert.That(ReadsTheSuitesBans("<AdditionalFiles Include=\"..\\..\\build\\" + "BannedSymbols.txt\" />")).IsFalse();

        // Not vacuous: the whole suite's code was read.
        await Assert.That(read).IsGreaterThan(100);
    }

    /// <summary>What names the activation of a real toast.</summary>
    private static readonly string[] ToastNeedles =
    [
        "Windows.UI.Notifications." + "ToastNotificationManager",
        "Windows.UI.Notifications." + "ToastNotifier",
        "CreateToast" + "Notifier",
    ];

    /// <summary>The toast names that one file's code carries.</summary>
    private static List<string> ToastActivations(string code) =>
        [.. ToastNeedles.Where(needle => code.Contains(needle, StringComparison.Ordinal))];

    /// <summary>Whether a project file reads the suite's own banned-symbols file.</summary>
    private static bool ReadsTheSuitesBans(string project) =>
        SuitesBans().IsMatch(project);

    /// <summary>
    /// An additional file that is the suite's banned-symbols file and not the repository's.
    /// </summary>
    [GeneratedRegex(@"<AdditionalFiles\s+Include=""(?:\.\.\\BrowserAI\.Tests\\)?BannedSymbols\.txt""", RegexOptions.CultureInvariant)]
    private static partial Regex SuitesBans();

    /// <summary>The lines a launch's flag may be set in.</summary>
    private static string Window(string[] lines, int start) =>
        string.Join('\n', lines.Skip(start).Take(LaunchWindowLines));

    /// <summary>
    /// No assertion in the tree bounds a measured duration from above by a number written at the assertion.
    /// </summary>
    /// <remarks>
    /// <para>
    /// On a busy machine such a number decides by itself when the test goes red. An upper bound may only
    /// detect a hang, so it comes from <c>TestDefaults</c> or from the product's constant the call is
    /// governed by.
    /// </para>
    /// <para>
    /// Not seen: a claim about speed that wears a named constant. Lower bounds are not read, because load
    /// can only make one pass.
    /// </para>
    /// </remarks>
    [Test]
    public async Task NoAssertionBoundsAMeasuredDurationWithANumberItInvented()
    {
        var offenders = new List<string>();
        var bounds = 0;

        foreach (var file in RepositoryLayout.SourceAndScriptFiles.Where(file => file.Extension is ".cs"))
        {
            var lines = (await RepositoryLayout.ReadCodeAsync(file)).Split('\n');

            foreach (var (line, bound) in DurationBounds(lines))
            {
                bounds++;

                if (IsInvented(bound))
                {
                    offenders.Add(
                        $"{Relative(file)}: an assertion over a measured duration is bounded above by '{bound}'"
                        + " -- a hang detector derives its bound; a number written here is a promptness claim,"
                        + " and a busy machine decides when it goes red");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The control: an assertion with a bare number is found.
        var measured = "(double)report[\"" + ClockKey + "\"]!)";
        string[] planted = ["        await " + Assertion + measured + "." + Upper + "(1000);"];

        var caught = DurationBounds(planted);

        await Assert.That(caught.Count).IsEqualTo(1);
        await Assert.That(IsInvented(caught[0].Bound)).IsTrue();

        // The same assertion with a derived bound is not reported.
        string[] corrected = ["        await " + Assertion + measured + "." + Upper + "(LockScopes.PerDirectoryGate.TotalMilliseconds);"];

        await Assert.That(IsInvented(DurationBounds(corrected)[0].Bound)).IsFalse();

        // A number wrapped in a duration is found as well.
        string[] wrapped = ["        await " + Assertion + measured + "." + Upper + "(TimeSpan.FromSeconds(5));"];

        await Assert.That(IsInvented(DurationBounds(wrapped)[0].Bound)).IsTrue();

        // Not vacuous: the tree has such bounds.
        await Assert.That(bounds).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>
    /// A raw handle value that outlives the expression that read it is held by a reference count for as
    /// long as it does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A <c>SafeHandle</c>'s protection ends at <c>DangerousGetHandle</c>. The number that comes back keeps
    /// nothing alive, does not stop another thread's <c>Dispose</c>, and Windows may give it to another
    /// object. Used inside one expression that is fine. Written into native memory, or wrapped in a handle
    /// that a thread pool reads later, it is used after it was closed.
    /// </para>
    /// <para>
    /// The scan holds that a file where a value escapes carries such a pair, and not that the pair stands
    /// in the right place.
    /// </para>
    /// </remarks>
    [Test]
    public async Task EveryRawHandleThatOutlivesItsExpressionIsRefCounted()
    {
        var offenders = new List<string>();
        var escapes = 0;

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            escapes += HandleEscapes(code.Split('\n')).Count;

            if (Offends(code) is { } escaped)
            {
                offenders.Add(
                    $"{Relative(file)}: {escaped} -- the raw value outlives the expression that read it,"
                    + $" and this file has no {AddRef}/{ReleaseRef} pair holding the handle open across it");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The control, for both shapes of an escape: a job handle written into the process attribute list, and
        // a process handle wrapped for a wait of the thread pool.
        var intoNativeStorage = "                " + Storage + "IntPtr(jobStorage, job.Handle." + Raw + "());";
        var intoANonOwningHandle = "            signal.SafeWaitHandle = new SafeWaitHandle(handle." + Raw + "(), " + NonOwning + ");";

        await Assert.That(HandleEscapes([intoNativeStorage, intoANonOwningHandle]).Count).IsEqualTo(2);
        await Assert.That(Offends(string.Join('\n', [intoNativeStorage, intoANonOwningHandle]))).IsNotNull();

        // The same two shapes with the pair are not reported.
        string[] held =
        [
            "                job.Handle." + AddRef + "(ref counted);",
            intoNativeStorage,
            intoANonOwningHandle,
            "            _job." + ReleaseRef + "();",
        ];

        await Assert.That(Offends(string.Join('\n', held))).IsNull();

        // A value passed straight into one call is no escape.
        string[] inline = ["        if (!IsProcessInJob(process, Handle." + Raw + "(), out var result))"];

        await Assert.That(HandleEscapes(inline).Count).IsEqualTo(0);
        await Assert.That(Offends(string.Join('\n', inline))).IsNull();

        // Not vacuous: the tree has such escapes.
        await Assert.That(escapes).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>
    /// Every test in a file that overrides a process-wide environment variable carries
    /// <c>[NotInParallel]</c> with no key, which in TUnit means that it runs beside nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every child that any test starts inherits the variable, and those tests hold no key, so a key holds
    /// nothing apart. With <c>BROWSERAI_ROOT</c> pointed at an empty folder for a few seconds, the browsers
    /// of other tests find nothing installed and start to download one.
    /// </para>
    /// <para>
    /// The unit is the file and not the test, because the scope is usually opened through a helper. The
    /// attribute on the class is enough.
    /// </para>
    /// <para>
    /// The scan reads lines. The attribute has to stand on a line of its own, exactly as above, and a
    /// construction of the scope that is spread over two lines is not seen, which the floor at the end
    /// catches.
    /// </para>
    /// </remarks>
    [Test]
    public async Task EveryArmInAFileThatOverridesTheEnvironmentRunsBesideNothing()
    {
        var offenders = new List<string>();
        var files = 0;

        foreach (var file in RepositoryLayout.SourceFilesUnder(["tests"], ["*.cs"]))
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            if (!OverridesTheEnvironment(code))
            {
                continue;
            }

            files++;
            offenders.AddRange(Offences(code).Select(arm =>
                $"{Relative(file)}: {arm} -- this file constructs a scope over a PROCESS-wide environment"
                + " variable, and every child every other arm starts inherits it, so the arm has to carry"
                + $" a keyless {Exclusive} rather than a key or nothing"));
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The controls.
        var construction = "        using var sandbox = new " + Sandbox + "(name, value);";
        string[] armAndBody = ["    [Test]", "    public async Task AnArmThatScopesOne()", "    {", construction, "    }"];

        // With a key: not enough.
        string[] keyed = ["internal sealed class Synthetic", "{", "    [NotInParallel(Group)]", .. armAndBody, "}"];

        await Assert.That(OverridesTheEnvironment(string.Join('\n', keyed))).IsTrue();
        await Assert.That(Offences(string.Join('\n', keyed)).Count).IsEqualTo(1);

        // With nothing.
        string[] absent = ["internal sealed class Synthetic", "{", .. armAndBody, "}"];

        await Assert.That(Offences(string.Join('\n', absent)).Count).IsEqualTo(1);

        // On the test or on the class: both are enough.
        string[] onTheArm = ["internal sealed class Synthetic", "{", "    " + Exclusive, .. armAndBody, "}"];
        string[] onTheClass = [Exclusive, "internal sealed class Synthetic", "{", .. armAndBody, "}"];

        await Assert.That(Offences(string.Join('\n', onTheArm))).IsEmpty();
        await Assert.That(Offences(string.Join('\n', onTheClass))).IsEmpty();

        // The construction as a factory method writes it, `new(` on a line that names the type.
        string[] throughAFactory =
        [
            "internal sealed class Synthetic",
            "{",
            .. armAndBody,
            "    private static " + Sandbox + " PointItAt(string directory) => new(Variable, directory);",
            "}",
        ];

        await Assert.That(OverridesTheEnvironment(string.Join('\n', throughAFactory))).IsTrue();
        await Assert.That(Offences(string.Join('\n', throughAFactory)).Count).IsEqualTo(1);

        // A file that opens no scope is not read at all: an ordinary test without the attribute is what every
        // other file has.
        string[] noScope = ["internal sealed class Synthetic", "{", "    [Test]", "    public async Task AnOrdinaryArm()", "    {", "    }", "}"];

        await Assert.That(OverridesTheEnvironment(string.Join('\n', noScope))).IsFalse();
        await Assert.That(Offences(string.Join('\n', noScope))).IsEmpty();

        // Not vacuous: the tree has files that open one.
        await Assert.That(files).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>The attribute without a key.</summary>
    private const string Exclusive = "[NotInParallel]";

    /// <summary>The harness type that opens a scope.</summary>
    private const string Sandbox = "Environment" + "Scope";

    /// <summary>The whole rule for one file, with nothing to say unless it opens a scope.</summary>
    /// <remarks>
    /// That question is inside the rule, so that the controls exercise what the scan applies.
    /// </remarks>
    private static List<string> Offences(string code) =>
        OverridesTheEnvironment(code) ? Unserialised(code) : [];

    /// <summary>
    /// Whether a file opens a process-wide environment scope: <c>new Name(</c>, or <c>new(</c> on a line
    /// that names the type.
    /// </summary>
    private static bool OverridesTheEnvironment(string code) =>
        code.Split('\n').Any(line =>
            line.Contains("new " + Sandbox + "(", StringComparison.Ordinal)
            || (line.Contains(Sandbox, StringComparison.Ordinal) && line.Contains("new(", StringComparison.Ordinal)));

    /// <summary>The tests in a file that are not held apart from the whole suite.</summary>
    private static List<string> Unserialised(string code)
    {
        var lines = code.Split('\n');
        var uncovered = new List<string>();

        // On the class, whatever other attributes stand between: one line covers every test below it.
        if (lines.Index().Any(entry => entry.Item.Trim() is Exclusive && DeclaresAType(lines, entry.Index + 1)))
        {
            return [];
        }

        for (var index = 0; index < lines.Length; index++)
        {
            if (lines[index].Trim() is not "[Test]")
            {
                continue;
            }

            var (first, last) = AttributeBlock(lines, index);

            if (!Enumerable.Range(first, last - first + 1).Any(line => lines[line].Trim() is Exclusive))
            {
                uncovered.Add(Member(lines, last));
            }
        }

        return uncovered;
    }

    /// <summary>Whether a type declaration follows, past any further attributes.</summary>
    private static bool DeclaresAType(string[] lines, int from)
    {
        for (var index = from; index < lines.Length; index++)
        {
            var line = lines[index].Trim();

            if (line.Length is 0 || line.StartsWith('[', StringComparison.Ordinal))
            {
                continue;
            }

            return line.Contains(" class ", StringComparison.Ordinal)
                || line.Contains(" record ", StringComparison.Ordinal)
                || line.Contains(" struct ", StringComparison.Ordinal);
        }

        return false;
    }

    /// <summary>
    /// The first and the last line of the run of attributes that one attribute stands in.
    /// </summary>
    private static (int First, int Last) AttributeBlock(string[] lines, int at)
    {
        var first = at;
        var last = at;

        while (first > 0 && lines[first - 1].Trim().StartsWith('[', StringComparison.Ordinal))
        {
            first--;
        }

        while (last + 1 < lines.Length && lines[last + 1].Trim().StartsWith('[', StringComparison.Ordinal))
        {
            last++;
        }

        return (first, last);
    }

    /// <summary>
    /// Every folder in which this suite lets a real AI app keep its settings comes from
    /// <see cref="ScratchHomes"/>, which marks Claude Code's as onboarded before any <c>claude</c> runs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// To that client an empty folder is a machine nobody has signed in on, and the flow it may run then
    /// opens a browser window on the desktop the suite runs on. A folder that was forgotten is the person's
    /// own. <see cref="OnboardedClientConfig"/> says what the mark is.
    /// </para>
    /// <para>
    /// The scan holds that the seeding is there, and not that it works: showing that means running the
    /// sign-in flow. It reads one line at a time. A variable that reaches a child some other way meets the
    /// empty folder of <see cref="HomeCanaries"/>, which fails the run.
    /// </para>
    /// </remarks>
    [Test]
    public async Task EveryScratchClientConfigurationIsSeededAsOnboardedBeforeTheClientRuns()
    {
        var offenders = new List<string>();
        var made = new List<string>();

        foreach (var file in RepositoryLayout.SourceFilesUnder(["tests"], ["*.cs"]))
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            if (code.Contains(Seam + "(", StringComparison.Ordinal))
            {
                made.Add(file.Name);
            }

            offenders.AddRange(NamesAnAppsFolder(code).Select(line =>
                $"{Relative(file)}: {line} -- this hands a real client the folder of its settings, and that"
                + $" comes from {nameof(ScratchHomes)} alone, which makes every app's and seeds Claude Code's:"
                + " an empty one reads as a machine nobody has signed in on, and a missing one is the person's own"));
        }

        // Two tests of SuiteCoverageTests hand a script a folder where the client's settings are not, and that
        // script starts no client.
        await Assert.That(string.Join(Environment.NewLine, offenders.Where(offender => !offender.Contains("SuiteCoverageTests.", StringComparison.Ordinal)))).IsEmpty();

        // Not vacuous: the one place that seeds, and the two tests that are let through.
        await Assert.That(string.Join(", ", made)).IsEqualTo("ScratchHomes.cs");
        await Assert.That(offenders.Count).IsEqualTo(2);

        // The controls, for each name and each shape.
        foreach (var name in HarnessVariables.KnownToday.Select(variable => "\"" + variable + "\"").Concat(["HarnessVariables." + nameof(HarnessVariables.CodexHome)]))
        {
            await Assert.That(NamesAnAppsFolder("            [" + name + "] = clientConfig.Path,").Count).IsEqualTo(1);
            await Assert.That(NamesAnAppsFolder("        using var scope = new(" + name + ", directory);").Count).IsEqualTo(1);
            await Assert.That(NamesAnAppsFolder("        Environment.SetEnvironmentVariable(" + name + ", directory);").Count).IsEqualTo(1);

            // A line that reads one hands nothing over.
            await Assert.That(NamesAnAppsFolder("        var read = homes.Environment[" + name + "];")).IsEmpty();
        }
    }

    /// <summary>The call that seeds a scratch configuration folder.</summary>
    private const string Seam = nameof(OnboardedClientConfig) + "." + nameof(OnboardedClientConfig.SeedAsync);

    /// <summary>
    /// Lines that give a process the folder an AI app keeps its settings in: an entry of a block, a
    /// constructor's argument, or a call that sets the variable.
    /// </summary>
    /// <remarks>
    /// A line that reads the variable, or declares its name, gives no folder.
    /// </remarks>
    private static List<string> NamesAnAppsFolder(string code) =>
        [.. code.Split('\n')
            .Where(line => AppVariableNames.Any(name =>
                line.Contains("[" + name + "] =", StringComparison.Ordinal)
                || line.Contains("(" + name + ",", StringComparison.Ordinal)))
            .Select(line => line.Trim())];

    /// <summary>
    /// How a line of the suite can name one of the apps' variables: quoted, or by its constant.
    /// </summary>
    private static readonly string[] AppVariableNames =
    [
        .. HarnessVariables.KnownToday.Select(variable => "\"" + variable + "\""),
        "HarnessVariables." + nameof(HarnessVariables.ClaudeConfigDir),
        "HarnessVariables." + nameof(HarnessVariables.CodexHome),
        "HarnessVariables." + nameof(HarnessVariables.DeepSeekHome),
    ];

    /// <summary>The member an attribute block belongs to, for the failure message.</summary>
    private static string Member(string[] lines, int last) =>
        last + 1 < lines.Length && lines[last + 1].Trim().Length > 0
            ? lines[last + 1].Trim()
            : $"the arm declared at line {(last + 1).ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// No walk over the session index follows every entry on the machine and then throws away the ones
    /// outside its folder.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Following an entry opens that session's store and waits out whoever holds it, so one stuck session
    /// anywhere on the machine would delay a walk of a folder it is not in. The filter belongs above the
    /// open.
    /// </para>
    /// <para>
    /// Readers that need every session keep the whole read, and the floor below keeps the two loops this
    /// scan can see on it.
    /// </para>
    /// <para>
    /// Not seen: a filter outside the loop's body, such as a <c>Where</c> over the walk.
    /// </para>
    /// </remarks>
    [Test]
    public async Task NoIndexWalkFiltersBySubtreeAfterFollowingTheEntry()
    {
        var offenders = new List<string>();
        var walks = 0;

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var lines = (await RepositoryLayout.ReadCodeAsync(file)).Split('\n');

            foreach (var (line, body) in IndexWalks(lines))
            {
                walks++;

                if (body.Contains(Subtree, StringComparison.Ordinal))
                {
                    offenders.Add(
                        $"{Relative(file)}: the loop opened at line {(line + 1).ToString(CultureInfo.InvariantCulture)}"
                        + $" follows every entry on the machine and then applies {Subtree} to what came back"
                        + " -- every session's record is opened and strictly parsed to report the few under the prefix");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The control: the loop that filters in its body is found.
        string[] planted =
        [
            "        foreach (var entry in await _index." + Walk + "().ConfigureAwait(false))",
            "        {",
            "            if (entry.Session is not { } session || !" + Subtree + "session, prefix))",
            "            {",
            "                continue;",
            "            }",
            "        }",
        ];

        await Assert.That(IndexWalks(planted).Count).IsEqualTo(1);
        await Assert.That(IndexWalks(planted)[0].Body.Contains(Subtree, StringComparison.Ordinal)).IsTrue();

        // The same loop over the scoped read is not reported.
        string[] corrected =
        [
            "        foreach (var entry in await _index.FollowUnderAsync(prefix))",
            "        {",
            "            if (entry.Session is not { } session)",
            "            {",
            "                continue;",
            "            }",
            "        }",
        ];

        await Assert.That(IndexWalks(corrected)).IsEmpty();

        // Not vacuous: two loops in the product take the whole read, SessionManager's before a reinstall and
        // StraySweep's, and both have to. SessionIndex.Sweep takes it too, but into a local, which this scan
        // does not see.
        await Assert.That(walks).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>
    /// The prefix that decides whether a path lies in a folder, case folded and then a separator, is made
    /// in <c>CanonicalPath</c> and nowhere else.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two spellings of it can come to disagree, and then a session is in a folder for one reader and
    /// outside it for another.
    /// </para>
    /// <para>
    /// A caller that only adds a separator to a key that is already folded makes no prefix and is not
    /// reported. Not seen: a fold through a helper, and a separator further below the fold than
    /// <see cref="PrefixWindow"/> lines.
    /// </para>
    /// </remarks>
    [Test]
    public async Task ThePrefixIsDerivedInOnePlaceAndTheRestOfTheTreeAsksForIt()
    {
        var offenders = new List<string>();
        var folds = 0;

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var lines = (await RepositoryLayout.ReadCodeAsync(file)).Split('\n');

            folds += lines.Count(line => line.Contains(Fold, StringComparison.Ordinal));

            if (string.Equals(file.Name, Home, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var line in PrefixDerivations(lines))
            {
                offenders.Add(
                    $"{Relative(file)}: line {(line + 1).ToString(CultureInfo.InvariantCulture)} case-folds a path and then extends it"
                    + $" with a directory separator, which is a second spelling of the subtree prefix. Call {Home[..^3]}.PrefixOf instead");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The control: a fold and a separator on two lines are found.
        string[] planted =
        [
            "        var prefix = root." + Fold + ";",
            "        prefix = prefix.EndsWith(Path.DirectorySeparatorChar) ? prefix : prefix + Path.DirectorySeparatorChar;",
        ];

        await Assert.That(PrefixDerivations(planted).Count).IsEqualTo(1);

        // A call to the one place is not reported, nor is a caller that folds nothing.
        string[] corrected =
        [
            "        var prefix = " + Home[..^3] + ".PrefixOf(root);",
            "        return (candidate.Key + Path.DirectorySeparatorChar).StartsWith(prefix, StringComparison.Ordinal);",
        ];

        await Assert.That(PrefixDerivations(corrected)).IsEmpty();

        // Not vacuous: the product folds paths in more than one place.
        await Assert.That(folds).IsGreaterThanOrEqualTo(3);
    }

    /// <summary>
    /// The three readers of the session index that need every session on the machine still read them all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Scoped to a folder, <c>SessionIndex.Sweep</c> would leave entries unswept for good,
    /// <c>SessionManager.LiveSessionsAsync</c> would miss sessions that use the machine-wide browsers, and
    /// <c>StraySweep</c> would miss browsers.
    /// <see cref="NoIndexWalkFiltersBySubtreeAfterFollowingTheEntry"/> sees two of the three and names
    /// none.
    /// </para>
    /// <para>
    /// It reads the member's whole body, so the call may stand in a loop, in a local or in an expression.
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheThreeWholeMachineIndexReadersStillTakeTheWholeMachineRead()
    {
        (string File, string Member)[] readers =
        [
            (Path.Combine("src", "BrowserAI", "Sessions", "SessionIndex.cs"), "public async Task<SessionIndexSweep> SweepAsync()"),
            (Path.Combine("src", "BrowserAI", "Sessions", "SessionManager.cs"), "private async Task<List<string>> LiveSessionsAsync()"),
            (Path.Combine("src", "BrowserAI", "Sessions", "StraySweep.cs"), "private async Task<int> AttributeByProfileLockAsync("),
        ];

        var offenders = new List<string>();

        foreach (var (file, member) in readers)
        {
            var full = new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, file));

            if (!full.Exists)
            {
                offenders.Add($"{file}: there is no such file, so the reader it was supposed to hold cannot be checked");
                continue;
            }

            offenders.AddRange(NotTakingTheWholeMachineRead((await RepositoryLayout.ReadCodeAsync(full)).Split('\n'), file, member));
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The control, in both directions.
        string[] moved =
        [
            "    private List<string> LiveSessions()",
            "    {",
            "        foreach (var entry in await _index.FollowUnderAsync(prefix))",
            "        {",
            "        }",
            "    }",
        ];

        string[] kept =
        [
            "    private List<string> LiveSessions()",
            "    {",
            "        foreach (var entry in await _index." + Walk + "().ConfigureAwait(false))",
            "        {",
            "        }",
            "    }",
        ];

        // The same for the read that also chooses a depth: `under: null` is the whole machine at any depth,
        // and a prefix is not.
        string[] atADepth =
        [
            "    private List<string> LiveSessions()",
            "    {",
            "        foreach (var entry in " + WholeMachine + ", SessionIndexDepth.Guard))",
            "        {",
            "        }",
            "    }",
        ];

        string[] scopedAtADepth =
        [
            "    private List<string> LiveSessions()",
            "    {",
            "        foreach (var entry in " + WholeMachine.Replace("under: null", "prefix", StringComparison.Ordinal) + ", SessionIndexDepth.Guard))",
            "        {",
            "        }",
            "    }",
        ];

        await Assert.That(NotTakingTheWholeMachineRead(moved, "synthetic.cs", "private List<string> LiveSessions()").Count).IsEqualTo(1);
        await Assert.That(NotTakingTheWholeMachineRead(kept, "synthetic.cs", "private List<string> LiveSessions()")).IsEmpty();
        await Assert.That(NotTakingTheWholeMachineRead(atADepth, "synthetic.cs", "private List<string> LiveSessions()")).IsEmpty();
        await Assert.That(NotTakingTheWholeMachineRead(scopedAtADepth, "synthetic.cs", "private List<string> LiveSessions()").Count).IsEqualTo(1);

        // A member that is not there is a finding, or a renamed one would go unchecked.
        await Assert.That(NotTakingTheWholeMachineRead(kept, "synthetic.cs", "private List<string> Renamed()").Count).IsEqualTo(1);
    }

    /// <summary>Whether one named member still reads the whole machine, as findings.</summary>
    private static List<string> NotTakingTheWholeMachineRead(string[] lines, string file, string member)
    {
        var declared = Array.FindIndex(lines, line => line.Contains(member, StringComparison.Ordinal));

        if (declared < 0)
        {
            return [$"{file}: '{member}' is not declared there, so nothing holds it to the whole-machine read"];
        }

        var body = Body(lines, declared);

        // Two spellings of one read. What counts is its scope and not its depth: `under: null` is the whole
        // machine too.
        return body.Contains(Walk + "()", StringComparison.Ordinal) || body.Contains(WholeMachine, StringComparison.Ordinal)
            ? []
            : [$"{file}: '{member}' calls neither {Walk}() nor {WholeMachine}...), so a whole-machine reader has been scoped to a subtree"];
    }

    /// <summary>What decides whether a session is in a folder.</summary>
    private const string Subtree = "IsUnder" + "(";

    /// <summary>The read of the whole machine.</summary>
    private const string Walk = "Fol" + "lowAsync";

    /// <summary>
    /// The same read as a caller writes it that also chooses a depth. The scope is in <c>under: null</c>.
    /// </summary>
    private const string WholeMachine = "Wal" + "kAsync(under: null";

    /// <summary>The case fold of a prefix.</summary>
    private const string Fold = "ToUpper" + "Invariant()";

    /// <summary>The one file that may make a prefix.</summary>
    private const string Home = "Canonical" + "Path.cs";

    /// <summary>How many lines below a case fold the separator may stand and still belong to it.</summary>
    /// <remarks>
    /// Two, because a window over a whole method would report code that folds a path for a hash and makes
    /// no prefix.
    /// </remarks>
    private const int PrefixWindow = 2;

    /// <summary>The line of every prefix that one file's lines make.</summary>
    private static List<int> PrefixDerivations(string[] lines)
    {
        var found = new List<int>();

        for (var at = 0; at < lines.Length; at++)
        {
            if (!lines[at].Contains(Fold, StringComparison.Ordinal))
            {
                continue;
            }

            var window = string.Join('\n', lines.Skip(at).Take(PrefixWindow + 1));

            if (window.Contains("DirectorySeparatorChar", StringComparison.Ordinal))
            {
                found.Add(at);
            }
        }

        return found;
    }

    /// <summary>Every loop in one file's lines that walks the whole index, and its body.</summary>
    private static List<(int Line, string Body)> IndexWalks(string[] lines)
    {
        var walks = new List<(int Line, string Body)>();

        for (var at = 0; at < lines.Length; at++)
        {
            if (!lines[at].Contains("foreach", StringComparison.Ordinal)
                || !lines[at].Contains("." + Walk + "()", StringComparison.Ordinal))
            {
                continue;
            }

            walks.Add((at, Body(lines, at)));
        }

        return walks;
    }

    /// <summary>One body, matched by its braces from the header down.</summary>
    private static string Body(string[] lines, int header)
    {
        var body = new List<string>();
        var depth = 0;
        var opened = false;

        for (var at = header; at < lines.Length; at++)
        {
            foreach (var character in lines[at])
            {
                if (character is '{')
                {
                    depth++;
                    opened = true;
                }
                else if (character is '}')
                {
                    depth--;
                }
            }

            if (opened)
            {
                body.Add(lines[at]);
            }

            if (opened && depth <= 0)
            {
                break;
            }
        }

        return string.Join('\n', body);
    }

    /// <summary>
    /// Every <c>STARTUPINFO</c> field this tree assigns is paired with the flag that makes
    /// <c>CreateProcessW</c> read it, and every flag it sets is paired with a field.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing reports a mistake here. A field without its flag looks like a setting and is ignored. A flag
    /// without its field makes Windows use the zero that <c>default</c> left, which for
    /// <c>STARTF_USESHOWWINDOW</c> is <c>SW_HIDE</c>. <c>CREATE_NO_WINDOW</c> is no stand-in for that one:
    /// it is about a console and says nothing of the first window of a windowed program.
    /// </para>
    /// <para>
    /// Not seen: a struct that is built any other way than <c>= default(...)</c>.
    /// </para>
    /// </remarks>
    [Test]
    public async Task EveryStartupInfoFieldIsPairedWithTheFlagThatMakesWindowsReadIt()
    {
        var offenders = new List<string>();
        var sites = 0;

        foreach (var file in RepositoryLayout.SourceAndScriptFiles.Where(file => file.Extension is ".cs"))
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            foreach (var site in StartupInfoSites(code))
            {
                sites++;
                offenders.AddRange(Unpaired(site).Select(complaint => $"{Relative(file)}: {complaint}"));
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The control: a field without its flag is found.
        var declared = $"            var startupInfo = default({Struct}Ex);";
        var showWindow = $"            startupInfo.{Struct}.ShowWindow = ShowNoActivate;";
        var handles = $"            startupInfo.{Struct}.StdInput = pipes.ChildStandardInput;";
        const string Constants = "    private const uint UseStd = 0x00000100;\n    private const uint UseShow = 0x00000001;\n    private const uint UseSize = 0x00000002;";

        var dead = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = UseStd;\n{handles}\n{showWindow}";

        await Assert.That(StartupInfoSites(dead).Count).IsEqualTo(1);
        await Assert.That(Unpaired(StartupInfoSites(dead)[0])).IsNotEmpty();

        // The same struct with the flag is not reported.
        var paired = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = UseStd | UseShow;\n{handles}\n{showWindow}";

        await Assert.That(Unpaired(StartupInfoSites(paired)[0])).IsEmpty();

        // The other direction: a flag that promises a value the struct does not carry.
        var promised = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = UseStd | UseSize;\n{handles}";

        await Assert.That(Unpaired(StartupInfoSites(promised)[0])).IsNotEmpty();

        // A flag that cannot be resolved to a number is an offence, and does not count as zero.
        var opaque = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = SomethingElse;\n{handles}";

        await Assert.That(Unpaired(StartupInfoSites(opaque)[0])).IsNotEmpty();

        // A field the table does not name is an offence, so one has to be looked up before anything assigns
        // it.
        var unnamed = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = UseStd;\n{handles}\n            startupInfo.{Struct}.Title = title;";

        await Assert.That(Unpaired(StartupInfoSites(unnamed)[0])).IsNotEmpty();

        // The field that Windows reads without a flag is in the table and may be assigned.
        var desktop = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = UseStd;\n{handles}\n            startupInfo.{Struct}.Desktop = name;";

        await Assert.That(Unpaired(StartupInfoSites(desktop)[0])).IsEmpty();

        // Not vacuous: the product's launcher and a probe build one.
        await Assert.That(sites).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>How many lines of a fluent assertion carry its bound.</summary>
    private const int AssertionWindowLines = 4;

    /// <summary>
    /// What the scans look for, put together from parts so that this file does not match.
    /// </summary>
    private const string Assertion = "Assert" + ".That(";

    private const string Upper = "IsLess" + "Than";

    private const string ClockKey = "elapsed" + "Milliseconds";

    private const string Raw = "Dangerous" + "GetHandle";

    private const string AddRef = "Dangerous" + "AddRef";

    private const string ReleaseRef = "Dangerous" + "Release";

    private const string NonOwning = "owns" + "Handle: false";

    private const string Storage = "Marshal" + ".Write";

    /// <summary>The words that mean a value was read off a clock.</summary>
    private static readonly string[] ClockWords = ["Elap" + "sed", ClockKey, "Stop" + "watch"];

    /// <summary>
    /// Every upper bound that an assertion in one file's lines puts on a measured duration.
    /// </summary>
    /// <remarks>
    /// Read over several lines, because the bound of a wrapped assertion stands below its subject. Lines
    /// that name no clock are passed over, which keeps every ordinary comparison out.
    /// </remarks>
    private static List<(int Line, string Bound)> DurationBounds(string[] lines)
    {
        var found = new List<(int, string)>();

        for (var index = 0; index < lines.Length; index++)
        {
            if (!lines[index].Contains(Assertion, StringComparison.Ordinal))
            {
                continue;
            }

            var window = string.Join('\n', lines.Skip(index).Take(AssertionWindowLines));

            if (!ClockWords.Any(word => window.Contains(word, StringComparison.Ordinal)))
            {
                continue;
            }

            found.AddRange(FluentUpperBound().Matches(window)
                .Concat(ComparedUpperBound().Matches(window))
                .Select(match => (index, match.Groups["bound"].Value.Trim())));
        }

        return found;
    }

    /// <summary>Whether a bound is a number and not the name of one.</summary>
    private static bool IsInvented(string bound) =>
        BareNumber().IsMatch(bound) || WrappedNumber().IsMatch(bound);

    /// <summary>Every line in which a raw handle value is stored and not used up.</summary>
    private static List<string> HandleEscapes(string[] lines) =>
    [
        .. lines
            .Where(line => line.Contains(Raw, StringComparison.Ordinal)
                && (line.Contains(Storage, StringComparison.Ordinal) || line.Contains(NonOwning, StringComparison.Ordinal)))
            .Select(line => line.Trim()),
    ];

    /// <summary>The struct's own name.</summary>
    private const string Struct = "Startup" + "Info";

    /// <summary>How long the regex of a scan may run before the scan itself is at fault.</summary>
    private static readonly TimeSpan ScanPatience = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The <c>STARTUPINFO</c> fields that Windows reads only when a flag says so, with the bit that says
    /// so.
    /// </summary>
    /// <remarks>
    /// The bit and not the spelling: the flags are resolved to a number through the file's own constants,
    /// so a renamed constant does not satisfy this and a number written by hand does not evade it.
    /// </remarks>
    private static readonly (uint Bit, string Flag, string[] Fields)[] GatedFields =
    [
        (0x00000001, "STARTF_USESHOWWINDOW", ["ShowWindow"]),
        (0x00000002, "STARTF_USESIZE", ["XSize", "YSize"]),
        (0x00000004, "STARTF_USEPOSITION", ["X", "Y"]),
        (0x00000008, "STARTF_USECOUNTCHARS", ["XCountChars", "YCountChars"]),
        (0x00000010, "STARTF_USEFILLATTRIBUTE", ["FillAttribute"]),
        (0x00000100, "STARTF_USESTDHANDLES", ["StdInput", "StdOutput", "StdError"]),

        // Fields that Windows reads with no flag stand here too, because a field that this table does not name
        // is refused.
        (NoFlag, "no flag: the size CreateProcessW reads first", ["Cb"]),

        // lpDesktop: read whenever it is not NULL, and NULL means the caller's own desktop. JobLauncher sets
        // it to start a child on a PrivateDesktop.
        (NoFlag, "no flag: read whenever it is not NULL", ["Desktop"]),
        (NoFlag, "no flag: read under EXTENDED_STARTUPINFO_PRESENT, which is a creation flag", ["AttributeList"]),
    ];

    /// <summary>The bit of an entry whose field Windows reads with no flag.</summary>
    private const uint NoFlag = 0;

    /// <summary>
    /// Every <c>STARTUPINFO</c> a file builds: the fields it assigned, the flags as written, and the file's
    /// constants.
    /// </summary>
    private static List<(HashSet<string> Fields, string? Flags, IReadOnlyDictionary<string, uint> Constants)> StartupInfoSites(string code)
    {
        var constants = new Dictionary<string, uint>(StringComparer.Ordinal);

        foreach (var declaration in Regex.Matches(code, @"\bconst\s+u?(?:int|short|long)\s+(?<name>\w+)\s*=\s*(?<value>0[xX][0-9A-Fa-f]+|\d+)\s*;", RegexOptions.None, ScanPatience).Cast<Match>())
        {
            if (TryNumber(declaration.Groups["value"].Value, out var value))
            {
                constants[declaration.Groups["name"].Value] = value;
            }
        }

        var sites = new List<(HashSet<string>, string?, IReadOnlyDictionary<string, uint>)>();

        foreach (var declaration in Regex.Matches(code, @"\b(?<name>\w+)\s*=\s*default\(" + Struct + @"(?:Ex)?\)\s*;", RegexOptions.None, ScanPatience).Cast<Match>())
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            string? flags = null;

            var pattern = @"\b" + Regex.Escape(declaration.Groups["name"].Value) + @"(?:\." + Struct + @")?\.(?<field>\w+)\s*=\s*(?<value>[^;]+);";

            foreach (var assignment in Regex.Matches(code, pattern, RegexOptions.None, ScanPatience).Cast<Match>())
            {
                var field = assignment.Groups["field"].Value;

                if (field is "Flags")
                {
                    flags = assignment.Groups["value"].Value;
                }
                else
                {
                    _ = fields.Add(field);
                }
            }

            sites.Add((fields, flags, constants));
        }

        return sites;
    }

    /// <summary>Both halves of the pairing, for one struct.</summary>
    private static List<string> Unpaired((HashSet<string> Fields, string? Flags, IReadOnlyDictionary<string, uint> Constants) site)
    {
        var complaints = new List<string>();
        var bits = 0u;

        foreach (var token in (site.Flags ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (site.Constants.TryGetValue(token, out var named))
            {
                bits |= named;
            }
            else if (TryNumber(token, out var literal))
            {
                bits |= literal;
            }
            else
            {
                complaints.Add(
                    $"the flags expression carries '{token}', which does not resolve to a number here"
                    + " -- an unreadable flags expression must be an offence rather than a silent zero");
            }
        }

        foreach (var (bit, flag, gated) in GatedFields)
        {
            if (bit is NoFlag)
            {
                continue;
            }

            var assigned = gated.Where(site.Fields.Contains).ToList();
            var set = (bits & bit) is not 0;

            if (assigned.Count is not 0 && !set)
            {
                complaints.Add(
                    $"{string.Join(", ", assigned)} is assigned and {flag} is not set"
                    + " -- CreateProcessW never reads that field, so the assignment is dead memory that reads like a setting");
            }

            if (set && assigned.Count is 0)
            {
                complaints.Add(
                    $"{flag} is set and none of {string.Join(", ", gated)} is assigned"
                    + " -- the struct promises Windows a value it does not carry, so the zero from `default` is honoured as if it had been chosen");
            }
        }

        // A field that this scan does not know is an offence and not a pass, or the pairing would say nothing
        // about a new one.
        var known = GatedFields.SelectMany(entry => entry.Fields).ToHashSet(StringComparer.Ordinal);

        foreach (var field in site.Fields.Where(field => !known.Contains(field)).Order(StringComparer.Ordinal))
        {
            complaints.Add(
                $"{field} is assigned and this scan does not know whether CreateProcessW reads it"
                + " -- name it in the table with the flag that makes Windows read it, or with no flag");
        }

        return complaints;
    }

    /// <summary>
    /// The two arguments that the session guard rests on are the ones it is written with:
    /// <c>FileShare.Read</c> where the lock is held, and <c>FileAccess.ReadWrite</c> where it is probed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The hold's share mode lets every reader in and refuses every writer, which is what makes one
    /// BrowserAI at a time drive a directory. The probe has to ask for writing, or that share mode cannot
    /// refuse it. Widen the first and two of them drive one profile. Narrow the second and every probe
    /// calls a driven session free. Both still open the file, so nothing else fails.
    /// </para>
    /// <para>
    /// Not seen: a third open of the same file somewhere else. Whether the values work is for
    /// <see cref="LockFileTests"/> to show.
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheSessionGuardsTwoLoadBearingLiteralsAreTheOnesItIsWrittenWith()
    {
        var guards = RepositoryLayout.ProductSourceFiles
            .Where(file => string.Equals(file.Name, GuardFile, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Found by name and counted, so that a file that was renamed or moved is red, and not a scan that
        // reads nothing.
        await Assert.That(guards.Count).IsEqualTo(1);

        var code = await RepositoryLayout.ReadCodeAsync(guards[0]);

        await Assert.That(string.Join(Environment.NewLine, GuardOffences(code))).IsEmpty();

        // The controls are written here and are no rewrite of the real file, whose two opens are laid out
        // differently: a search for their spelling would report a new layout as the defect.
        const string Correct = """
            public static LockFileHold Hold(string path) =>
                new(new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1), path);

            public static LockFileAnswer Probe(string path)
            {
                using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            }
            """;

        await Assert.That(GuardOffences(Correct)).IsEmpty();

        // The two edits that sound reasonable: share writing, so that a second handle can be taken, and probe
        // for reading only, so that the look disturbs nothing. Both leave a file that opens.
        var shared = Correct.Replace(
            "FileShare.Read, bufferSize: 1",
            "FileShare.ReadWrite, bufferSize: 1",
            StringComparison.Ordinal);

        await Assert.That(shared).IsNotEqualTo(Correct);
        await Assert.That(GuardOffences(shared).Count).IsEqualTo(1);

        var harmless = Correct.Replace(
            "FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete",
            "FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete",
            StringComparison.Ordinal);

        await Assert.That(harmless).IsNotEqualTo(Correct);
        await Assert.That(GuardOffences(harmless).Count).IsEqualTo(1);

        // A file in which the opens are not found is two offences and not a pass.
        await Assert.That(GuardOffences("internal static class LockFile { }").Count).IsEqualTo(2);
    }

    /// <summary>The file that decides who drives a directory.</summary>
    private const string GuardFile = "LockFile.cs";

    /// <summary>The two opens, and what each must ask for.</summary>
    /// <remarks>
    /// Found by their declaration and read out of the <c>new FileStream(</c> behind it, so a new layout or
    /// place of the method changes nothing.
    /// </remarks>
    private static readonly (string Declaration, string Required, string Because)[] GuardOpens =
    [
        (
            "LockFileHold Hold(",
            "FileShare.Read",
            "the hold's share mode is the whole of one-writer-per-directory: it admits every reader and refuses every writer, and widening it lets a second BrowserAI drive one profile"),
        (
            "LockFileAnswer Probe(",
            "FileAccess.ReadWrite",
            "the probe must ask for access outside Read or a holder's FileShare.Read cannot refuse it, and a probe nothing refuses reports every driven session as free"),
    ];

    /// <summary>The whole judgement of one file, so that the controls go through it too.</summary>
    private static List<string> GuardOffences(string code)
    {
        var offences = new List<string>();

        foreach (var (declaration, required, because) in GuardOpens)
        {
            if (Arguments(code, declaration) is not { } arguments)
            {
                offences.Add($"{GuardFile}: no 'new FileStream(' follows '{declaration}' -- {because}");
                continue;
            }

            if (!Names(arguments, required))
            {
                offences.Add($"{GuardFile}: the open in '{declaration}' does not ask for {required} -- {because}");
            }
        }

        return offences;
    }

    /// <summary>Whether an argument list names an enumeration member, whole.</summary>
    /// <remarks>
    /// A plain <c>Contains</c> would pass the very edit to catch, because <c>FileShare.ReadWrite</c> starts
    /// with <c>FileShare.Read</c>.
    /// </remarks>
    private static bool Names(string arguments, string member)
    {
        for (var at = arguments.IndexOf(member, StringComparison.Ordinal); at >= 0;
             at = arguments.IndexOf(member, at + 1, StringComparison.Ordinal))
        {
            var after = at + member.Length;

            if (after >= arguments.Length || !(char.IsLetterOrDigit(arguments[after]) || arguments[after] is '_'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The arguments of the first <c>new FileStream(</c> behind a declaration, or <see langword="null"/>.
    /// </summary>
    private static string? Arguments(string code, string declaration)
    {
        var at = code.IndexOf(declaration, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        const string Opener = "new FileStream(";

        var opened = code.IndexOf(Opener, at, StringComparison.Ordinal);
        if (opened < 0)
        {
            return null;
        }

        var start = opened + Opener.Length;
        var depth = 1;

        for (var index = start; index < code.Length; index++)
        {
            depth += code[index] switch { '(' => 1, ')' => -1, _ => 0 };

            if (depth is 0)
            {
                return code[start..index];
            }
        }

        return null;
    }

    /// <summary>Reads a hexadecimal or decimal literal as it is written in source.</summary>
    private static bool TryNumber(string token, out uint value) =>
        token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(token.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)
            : uint.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// The lines of one file in which a handle value escapes without the pair, or <see langword="null"/>.
    /// </summary>
    private static string? Offends(string code)
    {
        var escapes = HandleEscapes(code.Split('\n'));

        if (escapes.Count is 0)
        {
            return null;
        }

        return code.Contains(AddRef, StringComparison.Ordinal) && code.Contains(ReleaseRef, StringComparison.Ordinal)
            ? null
            : string.Join(" · ", escapes);
    }

    [GeneratedRegex(@"(?:IsLess" + @"ThanOrEqualTo|IsLess" + @"Than)\(\s*(?<bound>[^()]*(?:\([^()]*\)[^()]*)*?)\s*\)")]
    private static partial Regex FluentUpperBound();

    [GeneratedRegex(@"<=?\s*(?<bound>[^)\n]+)")]
    private static partial Regex ComparedUpperBound();

    [GeneratedRegex(@"^[-+]?[0-9][0-9_]*(?:\.[0-9]+)?[dDfFmM]?$")]
    private static partial Regex BareNumber();

    [GeneratedRegex(@"^TimeSpan\.From[A-Za-z]+\(\s*[-+]?[0-9][0-9_]*(?:\.[0-9]+)?[dDfFmM]?\s*\)$")]
    private static partial Regex WrappedNumber();

    /// <summary>Every file this repository writes by hand in a form that can carry a comment.</summary>
    /// <remarks>
    /// Left out: JSON, which has no comments; <c>upstream-snapshots</c>, which is compared byte for byte
    /// with what the build makes from upstream; <c>LICENSE</c>, which is the licence itself; and
    /// <c>THIRD-PARTY-NOTICES.txt</c>, which holds other people's terms. <c>.gitignore</c>,
    /// <c>.gitattributes</c> and <c>BrowserAI.slnx</c> could carry the header and do not.
    /// </remarks>
    private static IReadOnlyList<FileInfo> Scope() =>
    [
        .. RepositoryLayout.LinkBearingFiles
            .Concat(RepositoryLayout.BuildFiles)
            .DistinctBy(file => file.FullName, StringComparer.OrdinalIgnoreCase)
            .Where(file => !Relative(file).StartsWith("upstream-snapshots", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>The two update calls that reach the network.</summary>
    private static readonly string[] UpdateCalls = ["CheckAsync(", "DownloadAsync("];

    /// <summary>No update call in the product is made with <c>CancellationToken.None</c>.</summary>
    /// <remarks>
    /// Such a call is bounded only by Velopack's own web source, which waits thirty minutes. Whether the
    /// token that is passed has a sensible bound is not seen here:
    /// <see cref="BackgroundUpdatesTests.ACheckThatNeverAnswersEndsAtItsBudgetAndTheNextCheckRuns"/> holds
    /// that.
    /// </remarks>
    [Test]
    public async Task NoUpdateCallIsMadeWithAnUnboundedToken()
    {
        var offenders = new List<string>();
        var sites = 0;

        foreach (var file in RepositoryLayout.SourceAndScriptFiles.Where(
            file => file.Extension is ".cs" && Relative(file).StartsWith("src", StringComparison.OrdinalIgnoreCase)))
        {
            var lines = (await RepositoryLayout.ReadCodeAsync(file)).Split('\n');

            foreach (var (number, call) in UnboundedUpdateCalls(lines))
            {
                sites++;
                offenders.Add(
                    $"{Relative(file)}:{number.ToString(CultureInfo.InvariantCulture)}: {call}"
                    + " -- an update call with no token of its own is bounded only by Velopack's own thirty-minute HttpClient default");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
        await Assert.That(sites).IsEqualTo(0);

        // The control, in both directions.
        string[] unbounded =
        [
            "            var candidate = client.CheckAsync(CancellationToken.None).GetAwaiter().GetResult();",
            "            client.DownloadAsync(candidate, _ => { }, CancellationToken.None).GetAwaiter().GetResult();",
        ];

        await Assert.That(UnboundedUpdateCalls(unbounded).Count).IsEqualTo(2);

        string[] bounded =
        [
            "            var candidate = client.CheckAsync(token).GetAwaiter().GetResult();",
            "            client.DownloadAsync(candidate, _ => { }, token).GetAwaiter().GetResult();",
        ];

        await Assert.That(UnboundedUpdateCalls(bounded).Count).IsEqualTo(0);
    }

    /// <summary>
    /// Update calls that are handed <c>CancellationToken.None</c>, with their one-based line number.
    /// </summary>
    private static List<(int Number, string Call)> UnboundedUpdateCalls(string[] lines)
    {
        var found = new List<(int, string)>();

        for (var index = 0; index < lines.Length; index++)
        {
            if (!lines[index].Contains("CancellationToken.None", StringComparison.Ordinal))
            {
                continue;
            }

            if (Array.Exists(UpdateCalls, call => lines[index].Contains(call, StringComparison.Ordinal)))
            {
                found.Add((index + 1, lines[index].Trim()));
            }
        }

        return found;
    }

    private static string Relative(FileInfo file) =>
        Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName);

    /// <summary>
    /// No text file in the tree carries a control byte: nothing below <c>0x20</c> but tab, line feed and
    /// carriage return.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Such a byte cannot be seen in an editor or in a diff. It comes from an escape that something
    /// expanded while it wrote the file: a regex word boundary becomes a backspace, and then the pattern
    /// can never match, so a scan that uses it passes whatever the tree holds.
    /// </para>
    /// <para>
    /// A file of one of <see cref="RepositoryLayout.IsLinkBearing"/>'s kinds is always read. Any other is
    /// skipped when git would call it binary.
    /// </para>
    /// </remarks>
    [Test]
    public async Task NoTextFileInTheTreeCarriesAControlByte()
    {
        // The control first: the file with the byte is named, with the byte and its line, and the file without
        // it is not. The escapes are C#'s, so the compiler makes the byte and this file stays clean.
        using var scratch = await ScratchDirectory.CreateAsync("control-bytes");

        var planted = Path.Combine(scratch.Path, "planted.md");
        var clean = Path.Combine(scratch.Path, "clean.md");

        await File.WriteAllTextAsync(planted, "A line.\nA \bword boundary that is not one.\n");
        await File.WriteAllTextAsync(clean, "A line.\nA \\bword boundary that is one.\n\tTabs and\r\nCRLF are not controls.\n");

        var caught = await ControlByteOffencesAsync(new FileInfo(planted));

        await Assert.That(caught.Count).IsEqualTo(1);
        await Assert.That(caught[0]).Contains("0x08");
        await Assert.That(caught[0]).Contains("line 2");
        await Assert.That(await ControlByteOffencesAsync(new FileInfo(clean))).IsEmpty();

        var scanned = 0;
        var skipped = 0;
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.AllFiles)
        {
            if (await IsBinaryAsync(file))
            {
                skipped++;
                continue;
            }

            scanned++;
            offenders.AddRange(await ControlByteOffencesAsync(file));
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // Not vacuous: files were read, and only a small part was skipped as binary. A part and not a count,
        // because the number of pictures in the repository grows.
        await Assert.That(scanned).IsGreaterThan(250);
        await Assert.That(skipped * 10).IsLessThan(scanned)
            .Because($"{skipped.ToString(CultureInfo.InvariantCulture)} of "
                + $"{(scanned + skipped).ToString(CultureInfo.InvariantCulture)} files read as binary. "
                + "A tenth is the bound because the thing this catches is a classifier that called "
                + "everything binary, not a repository that holds images");
    }

    /// <summary>Every hook script is plain ASCII and starts with no byte order mark.</summary>
    /// <remarks>
    /// <c>.claude\settings.json</c> starts the hooks with <c>powershell.exe</c>, which is Windows
    /// PowerShell 5. It reads a script without the mark in the machine's own code page, so any other
    /// character in what a hook prints reaches the model as something else, while the hook still exits 0.
    /// In plain ASCII there is no such character and the mark is not needed.
    /// </remarks>
    [Test]
    public async Task EveryHookScriptIsAsciiWithNoByteOrderMark()
    {
        using var scratch = await ScratchDirectory.CreateAsync("hook-ascii");

        var marked = Path.Combine(scratch.Path, "marked.ps1");
        var accented = Path.Combine(scratch.Path, "accented.ps1");
        var clean = Path.Combine(scratch.Path, "clean.ps1");

        await File.WriteAllBytesAsync(marked, [0xEF, 0xBB, 0xBF, .. "exit 0\n"u8]);
        await File.WriteAllBytesAsync(accented, [.. "exit 0\n# caf"u8, 0xC3, 0xA9, .. "\n"u8]);
        await File.WriteAllBytesAsync(clean, [.. "exit 0\n"u8]);

        await Assert.That(await NotAsciiAsync(new FileInfo(marked))).Contains("byte order mark");
        await Assert.That(await NotAsciiAsync(new FileInfo(accented))).Contains("byte 0xC3 at line 2");
        await Assert.That(await NotAsciiAsync(new FileInfo(clean))).IsNull();

        var hooks = RepositoryLayout.AllFiles
            .Where(file => Relative(file).Replace('\\', '/').StartsWith(".claude/hooks/", StringComparison.Ordinal))
            .ToList();

        var offenders = new List<string>();

        foreach (var hook in hooks)
        {
            if (await NotAsciiAsync(hook) is { } offence)
            {
                offenders.Add(offence);
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
        await Assert.That(hooks.Count).IsGreaterThanOrEqualTo(2)
            .Because("two hooks are committed, and a walk that reaches neither would satisfy the emptiness above");
    }

    /// <summary>The first thing in a file that is not ASCII, or <see langword="null"/>.</summary>
    private static async Task<string?> NotAsciiAsync(FileInfo file)
    {
        var bytes = await File.ReadAllBytesAsync(file.FullName);

        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            return $"{Relative(file)}: starts with a byte order mark";
        }

        var at = Array.FindIndex(bytes, static value => value > 0x7F);

        return at < 0
            ? null
            : $"{Relative(file)}: byte 0x{bytes[at]:X2} at line {bytes.Take(at).Count(static value => value is 0x0A) + 1}. "
                + "Windows PowerShell 5.x, which .claude/settings.json starts the hooks with, reads it as another character";
    }

    /// <summary>Whether a file is binary, and so is not read here.</summary>
    /// <remarks>
    /// Git's own test, a NUL in the first 8,000 bytes, and only for the kinds this repository writes no
    /// prose in. A list of extensions would be out of date with the first new kind of file.
    /// </remarks>
    private static async Task<bool> IsBinaryAsync(FileInfo file)
    {
        if (RepositoryLayout.IsLinkBearing(file.Name))
        {
            return false;
        }

        var head = new byte[8000];
        await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);
        var read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false);

        return head.AsSpan(0, read).IndexOf((byte)0) >= 0;
    }

    /// <summary>Every control byte in a file, with its line and column.</summary>
    /// <remarks>
    /// For a backspace the message names the escape it came from, because that is the fix.
    /// </remarks>
    private static async Task<List<string>> ControlByteOffencesAsync(FileInfo file)
    {
        var bytes = await File.ReadAllBytesAsync(file.FullName);
        var offences = new List<string>();
        var line = 1;
        var column = 1;

        foreach (var value in bytes)
        {
            if (value is 0x0A)
            {
                line++;
                column = 1;
                continue;
            }

            if (value is >= 0x20 or 0x09 or 0x0D)
            {
                column++;
                continue;
            }

            offences.Add(
                $"{Relative(file)}: byte 0x{value:X2} at line {line}, column {column}"
                + (value is 0x08
                    ? " -- a backspace, which is what a word-boundary escape becomes when something expands it before the file is written. Whatever carries it does not mean what it reads as."
                    : " -- a C0 control byte. Nothing in this repository's text is written with one."));

            column++;
        }

        return offences;
    }

    /// <summary>What the suite scans is exactly what git says this repository holds.</summary>
    /// <remarks>
    /// <para>
    /// Every other scan of the tree rests on this. A folder the walk should pass over, such as a second
    /// checkout or build output, makes the scans read files that are not ours. A rule that passes over too
    /// much hides files from all of them.
    /// </para>
    /// <para>
    /// Git is asked and not relied on, because the suite has to run where there is no repository. Without
    /// git the test is reported as skipped (<see cref="SuiteCapability.Git"/>), and a release run fails.
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheScannedCorpusIsExactlyWhatGitSaysTheRepositoryHolds()
    {
        await SuiteEnvironment.RequireGitAsync();

        // Through RepositoryLayout.IsLinkBearing on both sides, so that the two lists cannot differ about what
        // a scanned file is.
        var oracle = (await GitOracle.RepositoryFilesAsync())
            .Where(RepositoryLayout.IsLinkBearing)
            .Select(path => Path.GetFullPath(Path.Combine(RepositoryLayout.Root.FullName, path)))
            // A file that is in git's index and no longer on the disk is another question.
            .Where(File.Exists)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var walked = RepositoryLayout.LinkBearingFiles
            .Select(file => file.FullName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Case is ignored on both sides: git has the spelling that was committed and the walk the one on the
        // disk, and a difference would be reported as one file missing and another too many.
        var invented = walked.Except(oracle, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => $"{Path.GetRelativePath(RepositoryLayout.Root.FullName, path)}: the walk scans it and git does not consider it part of the repository, so every tree-as-text rule is being applied to a file that is not ours")
            .ToList();

        var lost = oracle.Except(walked, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => $"{Path.GetRelativePath(RepositoryLayout.Root.FullName, path)}: git considers it part of the repository and the walk prunes it away, so every tree-as-text rule is silently blind to it")
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, invented.Concat(lost))).IsEmpty();

        // Not vacuous: two empty sets agree as well.
        await Assert.That(walked.Count).IsGreaterThan(200);
        await Assert.That(oracle.Count).IsEqualTo(walked.Count);
    }

    /// <summary>
    /// No running BrowserAI process reads a <c>BROWSERAI_</c> variable: the installer's hooks read the
    /// installer's environment once, and every other start is handed its settings as arguments.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A process that the Task Scheduler starts does not get its starter's environment, so a setting read
    /// there would be the default without an error. The hooks read the variables in
    /// <see cref="TheHooksOneRead"/> and write them into the task and every registration as arguments.
    /// </para>
    /// <para>
    /// The names are found and not listed: every constant under <c>src</c> that holds such a name, and
    /// every constant that stands for one of those.
    /// </para>
    /// </remarks>
    [Test]
    public async Task NoRunningBrowserAiReadsABrowserAiVariable()
    {
        var names = await BrowserAiVariableNamesAsync();
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var relative = Relative(file);
            var code = await RepositoryLayout.ReadCodeAsync(file);
            var isTheRead = relative.Equals(TheHooksOneRead, StringComparison.OrdinalIgnoreCase);

            if (!isTheRead)
            {
                offenders.AddRange(BrowserAiVariableReads(code, names)
                    .Select(read => $"{relative}: reads a BROWSERAI_ variable ({read}). A running BrowserAI is handed its settings as arguments; "
                        + $"only the installer's hooks read the installer's environment, once, in {TheHooksOneRead}."));
            }

            if (!isTheRead
                && !relative.Equals(TheHooksEntry, StringComparison.OrdinalIgnoreCase)
                && code.Contains("InstallerSettings.Read(", StringComparison.Ordinal))
            {
                offenders.Add($"{relative}: calls InstallerSettings.Read, the hooks' one read of the installer's environment, from outside the hooks ({TheHooksEntry}).");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The controls: the names are found, a read through a constant and through a literal is caught, and a
        // read of another variable is not.
        await Assert.That(names).Contains("RootVariable").Because("the data root's variable is a constant of LocalAppDataPaths");
        await Assert.That(names).Contains("FeedVariable").Because("the update source's variable is a constant of UpdateConfiguration");
        await Assert.That(names).Contains("AppRootVariable").Because("Program aliases the data root's variable, and an alias is a name too");
        await Assert.That(BrowserAiVariableReads("var root = Environment.GetEnvironmentVariable(LocalAppDataPaths.RootVariable);", names)).IsNotEmpty();
        await Assert.That(BrowserAiVariableReads("var feed = Environment.GetEnvironmentVariable(\n    \"BROWSERAI_" + "UPDATE_FEED\");", names)).IsNotEmpty();
        await Assert.That(BrowserAiVariableReads("var path = Environment.GetEnvironmentVariable(\"PATH\");", names)).IsEmpty();
    }

    /// <summary>The one file in which the hooks read the installer's environment.</summary>
    private static readonly string TheHooksOneRead = Path.Combine("src", "BrowserAI.Core", "Registration", "InstallerSettings.cs");

    /// <summary>The one file that may call that read: the hooks' own entry.</summary>
    private static readonly string TheHooksEntry = Path.Combine("src", "BrowserAI.Core", "Registration", "HookRegistration.cs");

    /// <summary>
    /// Every constant under <c>src</c> that names a <c>BROWSERAI_</c> variable, and every constant that
    /// stands for one of those.
    /// </summary>
    private static async Task<HashSet<string>> BrowserAiVariableNamesAsync()
    {
        var declarations = new List<(string Name, string Value)>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            declarations.AddRange(ConstantString().Matches(code)
                .Select(match => (match.Groups["name"].Value, match.Groups["value"].Value.Trim())));
        }

        var names = declarations
            .Where(declaration => declaration.Value.StartsWith("\"BROWSERAI_", StringComparison.Ordinal))
            .Select(declaration => declaration.Name)
            .ToHashSet(StringComparer.Ordinal);

        // One that stands for another is found on the next pass, until a pass finds nothing new.
        for (var added = true; added;)
        {
            added = false;

            foreach (var (name, value) in declarations)
            {
                var aliased = value.Split('.')[^1];

                if (!names.Contains(name) && names.Contains(aliased))
                {
                    added = names.Add(name);
                }
            }
        }

        return names;
    }

    /// <summary>
    /// Every read of the environment in a piece of code that names one of these variables, as written.
    /// </summary>
    private static List<string> BrowserAiVariableReads(string code, HashSet<string> names) =>
        [.. EnvironmentRead().Matches(code)
            .Where(match => match.Groups["argument"].Value.Contains("\"BROWSERAI_", StringComparison.Ordinal)
                || IdentifierToken().Matches(match.Groups["argument"].Value).Any(token => names.Contains(token.Value)))
            .Select(match => string.Join(' ', match.Value.Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(part => part.Trim())))];

    /// <summary>A <c>const string</c> declaration and its initializer.</summary>
    [GeneratedRegex(@"const\s+string\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*(?<value>[^;]+);")]
    private static partial Regex ConstantString();

    /// <summary>A call that reads one variable of the environment, and its argument.</summary>
    [GeneratedRegex(@"GetEnvironmentVariable\s*\(\s*(?<argument>[^)]*)\)", RegexOptions.Singleline)]
    private static partial Regex EnvironmentRead();

    /// <summary>An identifier.</summary>
    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex IdentifierToken();

    /// <summary>Nothing in this tree asks a volume how much room it has.</summary>
    /// <remarks>
    /// <para>
    /// Free space is outside what BrowserAI looks at. A check for it is quickly written and looks prudent,
    /// and no test could show that there is none, because a full volume cannot be arranged. So the scan
    /// reads for the question, in the suite as well.
    /// </para>
    /// <para>
    /// <c>DriveInfo.GetDrives</c> is allowed: it lists the mounted volumes and says nothing about room.
    /// </para>
    /// </remarks>
    [Test]
    public async Task NothingAsksAVolumeHowMuchRoomItHas()
    {
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.SourceAndScriptFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            offenders.AddRange(FreeSpaceNeedles(code)
                .Select(needle => $"{Relative(file)}: asks a volume for its free space ({needle}), "
                    + "which is out of scope by the maintainer's decision of 2026-09-17 -- see internals/DECISIONS.md"));
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The control, for each way to ask.
        await Assert.That(FreeSpaceNeedles("var free = new DriveInfo(root).Available" + "FreeSpace;")).IsNotEmpty();
        await Assert.That(FreeSpaceNeedles("var whole = drive.Total" + "FreeSpace;")).IsNotEmpty();
        await Assert.That(FreeSpaceNeedles("[LibraryImport] static partial bool GetDiskFree" + "SpaceExW(...);")).IsNotEmpty();

        // Listing the mounted volumes is allowed.
        await Assert.That(FreeSpaceNeedles("var mounted = DriveInfo.GetDrives();")).IsEmpty();
        await Assert.That(RepositoryLayout.SourceAndScriptFiles.Count).IsGreaterThan(100);
    }

    /// <summary>
    /// Every way this tree could ask a volume how much room it has, put together from parts.
    /// </summary>
    private static readonly string[] FreeSpaceSpellings =
    [
        "Available" + "FreeSpace",
        "Total" + "FreeSpace",
        "GetDiskFree" + "Space",
        "Required" + "FreeBytes",
        "Free" + "BytesOn",
    ];

    /// <summary>The ways that one file's text carries.</summary>
    private static List<string> FreeSpaceNeedles(string code) =>
        [.. FreeSpaceSpellings.Where(needle => code.Contains(needle, StringComparison.Ordinal))];

    /// <summary>
    /// No comment, no document and no text of the product carries a phrase that this repository does not
    /// write.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It reads twice. First the prose: the comments of a code file, and the whole of any other. Then the
    /// string literals of <see cref="IsProductVoice"/>, which are what a user, a model and a compiler
    /// read. A lexer tells the two apart, because a pattern would take the two slashes of a URL for a
    /// comment.
    /// </para>
    /// <para>
    /// Left out is what is not this repository's own prose: text in straight double quotes, code spans, doc
    /// code elements, fenced blocks and block quotes, and the files <see cref="IsSwept"/> leaves out. The
    /// lines of a paragraph are joined first, because a quotation that wraps is still a quotation.
    /// </para>
    /// <para>
    /// The phrases are put together from parts, because this file is read too.
    /// </para>
    /// </remarks>
    [Test]
    public async Task NoMaintainedProseCarriesATell()
    {
        var offences = new List<string>();
        var scanned = 0;
        var voices = 0;

        foreach (var file in RepositoryLayout.AllFiles)
        {
            var name = Relative(file).Replace('\\', '/');

            if (!IsSwept(name) || await IsBinaryAsync(file))
            {
                continue;
            }

            scanned++;
            offences.AddRange(TellOffences(name, await File.ReadAllTextAsync(file.FullName)));
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // The second reading: the string literals.
        foreach (var file in RepositoryLayout.AllFiles)
        {
            var name = Relative(file).Replace('\\', '/');

            if (!IsProductVoice(name) || await IsBinaryAsync(file))
            {
                continue;
            }

            voices++;
            var text = await File.ReadAllTextAsync(file.FullName);

            foreach (var literal in Harness.Commentary.LiteralsOf(text, Path.GetExtension(name)))
            {
                offences.AddRange(TellsIn(name, literal));
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // A literal is read where a comment is not, and the other way round.
        await Assert.That(Voiced("X.cs", $"var s = \"a refusal {Frame} a hang\";")).IsNotEmpty();
        await Assert.That(Voiced("X.cs", $"// a comment {Frame} nothing")).IsEmpty();
        await Assert.That(Voiced("X.ps1", $"Write-Error \"it stopped {Frame} carried on\"")).IsNotEmpty();
        await Assert.That(Voiced("X.ps1", $"# a comment {Frame} nothing")).IsEmpty();
        await Assert.That(Voiced("X.targets", $"<Error Text=\"it is absent {Frame} stale\" />")).IsNotEmpty();
        await Assert.That(Voiced("X.targets", $"<!-- a comment {Frame} nothing -->")).IsEmpty();
        await Assert.That(Voiced("X.txt", $"Symbol; error; use the other one {Frame} this")).IsNotEmpty();

        // One control for each kind.
        await Assert.That(TellOffences("internals/TESTING.md", $"the suite is a gate {Frame} a suggestion")).IsNotEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"{Lead} the order, because it matters")).IsNotEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"{Marker}, the gate is still the gate")).IsNotEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"the run is {Stock} instantaneous")).IsNotEmpty();

        // And what is ordinary English.
        await Assert.That(TellOffences("internals/TESTING.md", "the suite is a gate, not a suggestion")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", "a comment that said the peer wakes a blocked read")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", "a second user can additionally enumerate the root")).IsEmpty();

        // What is left out, over the same reader.
        await Assert.That(TellOffences("internals/TESTING.md", $"the note said \"{Frame}\" and meant it")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"a wrapped quotation \"one half\nand {Frame} the other\" ends here")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"a code span `{Frame}` is a name")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"> a blockquote {Frame} a sentence")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"```\n{Frame}\n```")).IsEmpty();
        await Assert.That(TellOffences("X.cs", $"/// a doc element <c>{Frame}</c> names it")).IsEmpty();

        // Code files are read for their comments, and a URL in a literal is no comment.
        await Assert.That(TellOffences("X.cs", $"// a comment {Frame} nothing")).IsNotEmpty();
        await Assert.That(TellOffences("X.cs", $"var s = \"a literal {Frame} nothing\";")).IsEmpty();
        await Assert.That(TellOffences("X.cs", "var u = \"https://example.invalid/x\"; // fine")).IsEmpty();
        await Assert.That(TellOffences("X.ps1", $"# a comment {Frame} nothing")).IsNotEmpty();
        await Assert.That(TellOffences("X.ps1", $"$x = 'a literal {Frame} nothing'")).IsEmpty();
        await Assert.That(TellOffences("X.csproj", $"<!-- a comment {Frame} nothing -->")).IsNotEmpty();
        await Assert.That(TellOffences("X.csproj", $"<Thing Text=\"an attribute {Frame} nothing\" />")).IsEmpty();

        // A named allowance, and the same sentence in another file.
        await Assert.That(TellOffences("internals/kb/mcp/sdk.md", QuotedLive[0].Phrase)).IsEmpty();
        await Assert.That(TellOffences("internals/kb/mcp/protocol.md", QuotedLive[0].Phrase)).IsNotEmpty();

        // The one name that is upstream's own: allowed as that literal in that file, and refused in any other
        // sentence there, in any other file and in a comment.
        var (named, literalOfIt, word) = UpstreamNames[0];

        await Assert.That(Voiced(named, $"const string Turned = \"{literalOfIt}\";")).IsEmpty();
        await Assert.That(Voiced(named, $"var s = \"the {word} of browsers\";")).IsNotEmpty();
        await Assert.That(Voiced("src/BrowserAI/Sessions/SessionErrors.cs", $"const string Turned = \"{literalOfIt}\";")).IsNotEmpty();
        await Assert.That(TellOffences(named, $"// the {word} of browsers")).IsNotEmpty();

        // The words of a build's own workflow, one control for each, in a comment and in a literal.
        await Assert.That(TellOffences("internals/HAZARDS.md", $"found by {WorkUnit} SESS on the day")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"the {WorkUnit}'s own run went red")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"read by {Reviewer} T1 on 2026-10-09")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"settled by the {Coordinator} on 2026-10-08")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"measured inside a {Delegate}'s shell")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"a conversation's {DelegateJoined}s share it")).IsNotEmpty();
        await Assert.That(TellOffences("X.cs", $"// found by {WorkUnit} FINAL")).IsNotEmpty();
        await Assert.That(Voiced("X.cs", $"var s = \"found by {WorkUnit} FINAL\";")).IsNotEmpty();

        // The same nouns as this tree's own terms, or as ordinary English.
        await Assert.That(TellOffences("internals/HAZARDS.md", $"the update {WorkUnit} defers, the server's {WorkUnit} too, and the delta {WorkUnit} works")).IsEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"the update\n{WorkUnit} wrapped, and the pre-release {WorkUnit} spends")).IsEmpty();
        await Assert.That(TellOffences("X.cs", $"/// it opened the update\n/// {WorkUnit} as well")).IsEmpty();
        await Assert.That(TellOffences("X.cs", $"/// found by the {Reviewer}\n/// T1 reading the code")).IsNotEmpty();
        await Assert.That(TellOffences("X.cs", $"/// settled by the root\n/// session that day")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"a {Reviewer} method reads the record and the {Reviewer} returns")).IsEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"the maintainer said \"under option d ({WorkUnit} c)\" and meant it")).IsEmpty();

        // A dated record keeps its words. The index beside it is prose like any other.
        await Assert.That(TellOffences("internals/ledger/2026-09-15-release-session.md", $"found by {WorkUnit} SESS")).IsEmpty();
        await Assert.That(TellOffences("internals/reviews/2026-08-18-adversarial-processes.md", $"found by {WorkUnit} SESS")).IsEmpty();
        await Assert.That(TellOffences("internals/ledger/README.md", $"found by {WorkUnit} SESS")).IsNotEmpty();
        await Assert.That(TellOffences("internals/reviews/README.md", $"found by {WorkUnit} SESS")).IsNotEmpty();

        // Which files speak for the product: the suite does not.
        await Assert.That(IsProductVoice("src/BrowserAI/Proxy/ServerInstructions.cs")).IsTrue();
        await Assert.That(IsProductVoice("src/BrowserAI/Sessions/SessionToolSurface.cs")).IsTrue();
        await Assert.That(IsProductVoice("src/BrowserAI/Sessions/SessionErrors.cs")).IsTrue();
        await Assert.That(IsProductVoice("src/BrowserAI.App/Program.cs")).IsTrue();
        await Assert.That(IsProductVoice("src/BrowserAI/BrowserAI.csproj")).IsTrue();
        await Assert.That(IsProductVoice("src/BrowserAI/BannedSymbols.txt")).IsTrue();
        await Assert.That(IsProductVoice("build/BannedSymbols.txt")).IsTrue();
        await Assert.That(IsProductVoice("build/New-Release.ps1")).IsTrue();
        await Assert.That(IsProductVoice("build/invoke-release-gate.sh")).IsTrue();
        await Assert.That(IsProductVoice("build/Sqlite.targets")).IsTrue();
        await Assert.That(IsProductVoice("build/upstream-snapshots.mjs")).IsTrue();
        await Assert.That(IsProductVoice(".claude/hooks/upstream-review-gate.ps1")).IsTrue();

        await Assert.That(IsProductVoice("tests/BrowserAI.Tests/HouseRuleTests.cs")).IsFalse();
        await Assert.That(IsProductVoice("tests/BrowserAI.Tests/Harness/SuiteEnvironment.cs")).IsFalse();
        await Assert.That(IsProductVoice("build/payload/package.json")).IsFalse();
        await Assert.That(IsProductVoice("tool-verdicts.json")).IsFalse();
        await Assert.That(IsProductVoice("upstream-review.json")).IsFalse();
        await Assert.That(IsProductVoice("README.md")).IsFalse();

        // Not vacuous, in either reading.
        await Assert.That(scanned).IsGreaterThan(300);
        await Assert.That(voices).IsGreaterThan(80);
    }

    /// <summary>Whether a file's string literals are what the product says.</summary>
    /// <remarks>
    /// <para>
    /// All of <c>src</c>, because the descriptions, the refusals and the log messages are spread over it,
    /// and its project files, whose error texts stop a build. Then the build scripts, the hook and the two
    /// banned-symbols files, which speak to whoever runs them.
    /// </para>
    /// <para>
    /// The suite's own messages are not the product's. Nor are the JSON records, which hold what somebody
    /// concluded, and rewording those would change the record.
    /// </para>
    /// </remarks>
    private static bool IsProductVoice(string name) =>
        (name.StartsWith("src/", StringComparison.Ordinal)
            && Path.GetExtension(name) is ".cs" or ".csproj" or ".props" or ".targets")
        || name is "src/BrowserAI/BannedSymbols.txt"
            or "build/BannedSymbols.txt"
            or ".claude/hooks/upstream-review-gate.ps1"
        || (name.StartsWith("build/", StringComparison.Ordinal)
            && !name.StartsWith("build/payload/", StringComparison.Ordinal)
            && Path.GetExtension(name) is ".ps1" or ".psm1" or ".sh" or ".mjs" or ".targets");

    /// <summary>Every phrase that one file's string literals carry.</summary>
    private static List<string> Voiced(string name, string text) =>
        [.. Harness.Commentary.LiteralsOf(text, Path.GetExtension(name))
            .SelectMany(literal => TellsIn(name, literal))];

    /// <summary>The comparison that is written as "not" or "and not" here.</summary>
    private const string Frame = "rather" + " than";

    /// <summary>The imperative that opens a sentence.</summary>
    private const string Lead = "Note" + " the";

    /// <summary>A marker that is refused only with the comma behind it.</summary>
    private const string Marker = "That" + " said";

    /// <summary>An intensifier.</summary>
    private const string Stock = "essent" + "ially";

    /// <summary>What Playwright adds to the name of a device that is turned on its side.</summary>
    private const string OnItsSide = "land" + "scape";

    /// <summary>What a part of a parallel build is called.</summary>
    private const string WorkUnit = "la" + "ne";

    /// <summary>What a numbered reviewer is called.</summary>
    private const string Reviewer = "hel" + "per";

    /// <summary>The session that runs a parallel build.</summary>
    private const string Coordinator = "root" + " session";

    /// <summary>An agent that another agent started, with a hyphen.</summary>
    private const string Delegate = "sub" + "-agent";

    /// <summary>The same in one word.</summary>
    private const string DelegateJoined = "sub" + "agent";

    /// <summary>Every phrase this repository does not write.</summary>
    private static string[] Tells { get; } =
    [
        "rather" + " than",
        "it's worth" + " noting",
        "it is worth" + " noting",
        "in other" + " words",
        "simply" + " put",
        "in con" + "clusion",
        "in sum" + "mary",
        "to sum" + "marise",
        "further" + "more",
        "more" + "over",
        "ultim" + "ately",
        "import" + "antly",
        "cruci" + "ally",
        "at its" + " core",
        "as men" + "tioned",
        "rob" + "ust",
        "seam" + "less",
        "lever" + "age",
        "del" + "ve",
        OnItsSide,
        "a testament" + " to",
        "stream" + "lined",
        "game-" + "changer",
        "cutting-" + "edge",
        "state-of-the-" + "art",
        "em" + "power",
        "let" + "'s",
        "a wide range" + " of",
        "a variety" + " of",
        "numer" + "ous",
        "essent" + "ially",
    ];

    /// <summary>Phrases that are refused only with the comma behind them.</summary>
    private static string[] Markers { get; } = ["that" + " said", "addition" + "ally"];

    /// <summary>
    /// Sentences that a correction in the same file quotes word for word, so that rewording them would make
    /// the quotation false. Named one by one.
    /// </summary>
    private static (string File, string Phrase)[] QuotedLive { get; } =
    [
        ("internals/kb/mcp/sdk.md", "an error " + Frame + " a hang"),
        ("tests/BrowserAI.Tests/BrowserIdleTimerTests.cs", "by construction " + Frame + " by timing"),
    ];

    /// <summary>
    /// Words that are upstream's own name for a thing, each in the one literal that carries it.
    /// </summary>
    /// <remarks>
    /// Playwright names a phone or a tablet that is turned on its side with this word, and BrowserAI hands
    /// that name over unchanged. The literal has to be this one whole.
    /// </remarks>
    private static (string File, string Literal, string Word)[] UpstreamNames { get; } =
    [
        ("src/BrowserAI/Runtime/DeviceCatalogue.cs", " " + OnItsSide, OnItsSide),
    ];

    /// <summary>Every phrase in one file's prose.</summary>
    private static List<string> TellOffences(string name, string text) =>
        TellsIn(name, Readable(name, text));

    /// <summary>
    /// Every phrase in a text that holds only what a person reads: a comment or a literal.
    /// </summary>
    private static List<string> TellsIn(string name, string body)
    {
        var offences = new List<string>();

        foreach (var tell in Tells)
        {
            foreach (var at in Occurrences(body, tell, word: true))
            {
                offences.Add($"{name}: '{tell}' -- {Excerpt(body, at)}");
            }
        }

        foreach (var marker in Markers)
        {
            foreach (var at in Occurrences(body, marker + ",", word: true))
            {
                offences.Add($"{name}: '{marker},' as a discourse marker -- {Excerpt(body, at)}");
            }
        }

        foreach (Match imperative in ImperativeNote().Matches(body))
        {
            offences.Add($"{name}: an imperative '{imperative.Value}' lead-in -- {Excerpt(body, imperative.Index)}");
        }

        // A record says what happened and when, and not which part of a build did it. A dated record keeps the
        // words it had.
        if (!IsDatedRecord(name))
        {
            foreach (Match workflow in BuildWorkflow().Matches(body))
            {
                offences.Add($"{name}: '{workflow.Value}' names the build's own workflow; say what happened and when -- {Excerpt(body, workflow.Index)}");
            }
        }

        return [.. offences.Where(offence => !IsAllowed(name, body, offence))];
    }

    /// <summary>Whether an offence is one of the named allowances.</summary>
    private static bool IsAllowed(string name, string body, string offence) =>
        QuotedLive.Any(allowed =>
            name == allowed.File
            && body.Contains(allowed.Phrase, StringComparison.OrdinalIgnoreCase)
            && offence.Contains(Frame, StringComparison.OrdinalIgnoreCase))
        || UpstreamNames.Any(named =>
            name == named.File
            && string.Equals(body, named.Literal, StringComparison.Ordinal)
            && offence.Contains(named.Word, StringComparison.Ordinal));

    /// <summary>Where a phrase occurs, optionally only where no letter touches either end.</summary>
    private static List<int> Occurrences(string body, string phrase, bool word)
    {
        var found = new List<int>();

        for (var at = body.IndexOf(phrase, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = body.IndexOf(phrase, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var before = at is 0 || !char.IsLetter(body[at - 1]);
            var after = at + phrase.Length >= body.Length || !char.IsLetter(body[at + phrase.Length]);

            if (!word || (before && after))
            {
                found.Add(at);
            }
        }

        return found;
    }

    /// <summary>Forty characters to either side, on one line.</summary>
    private static string Excerpt(string body, int at) =>
        body[Math.Max(0, at - 40)..Math.Min(body.Length, at + 40)].Replace('\n', ' ');

    /// <summary>The prose a file carries, with code and quotations taken out.</summary>
    private static string Readable(string name, string text)
    {
        var suffix = Path.GetExtension(name);
        var body = Harness.Commentary.Of(text, suffix);

        if (IsProse(suffix))
        {
            body = FencedBlock().Replace(body, string.Empty);
            body = string.Join('\n', body.Split('\n').Where(line => !line.TrimStart().StartsWith('>', StringComparison.Ordinal)));
        }

        // Lines that wrap are joined first, so that a quotation is read whole.
        body = WrappedLine().Replace(body, " ");
        body = CodeSpan().Replace(body, " `` ");
        body = DocElement().Replace(body, " <c/> ");
        body = Quoted().Replace(body, " \"\" ");

        return body;
    }

    /// <summary>Whether a file is prose, and is read whole.</summary>
    private static bool IsProse(string suffix) =>
        suffix is not (".cs" or ".js" or ".mjs" or ".ps1" or ".psm1" or ".sh"
            or ".csproj" or ".props" or ".targets" or ".slnx" or ".xml" or ".manifest");

    /// <summary>A fenced block, which is code.</summary>
    [GeneratedRegex(@"(?ms)^```.*?^```")]
    private static partial Regex FencedBlock();

    /// <summary>A line break inside a paragraph.</summary>
    [GeneratedRegex(@"(?<!\n)\n(?!\n)")]
    private static partial Regex WrappedLine();

    /// <summary>An inline code span: an identifier, a path or a command.</summary>
    [GeneratedRegex(@"`[^`\n]*`")]
    private static partial Regex CodeSpan();

    /// <summary>The doc comment's own code element.</summary>
    [GeneratedRegex(@"<c>.*?</c>")]
    private static partial Regex DocElement();

    /// <summary>Somebody else's words, in straight double quotes.</summary>
    [GeneratedRegex("\"[^\"\n]*\"")]
    private static partial Regex Quoted();

    /// <summary>An imperative at the start of a sentence that adds nothing to it.</summary>
    [GeneratedRegex(@"(?<![A-Za-z])Note (that|also|how|the)\b")]
    private static partial Regex ImperativeNote();

    /// <summary>
    /// A word of how a build was run: what a part of it is called, a numbered reviewer, the session that
    /// ran them, or an agent that one of them started.
    /// </summary>
    /// <remarks>
    /// The first noun is also this tree's word for the path that an update or a release takes, so it is
    /// allowed in the compounds that the pattern names, with a line break between the two words too. A
    /// reviewer is told by the capital behind the noun, so an ordinary use stays ordinary English.
    /// </remarks>
    [GeneratedRegex(@"(?i:(?<!\b(?:update|server's|delta|pre-release|replay|whole)[\s/#*>-]+)\blanes?\b)|\b[Hh]elpers? [A-Z][0-9]*\b|\b[Hh]elpers?[\s/#*>]+[A-Z][0-9]+\b|(?i:\broot[\s/#*>]+session\b)|(?i:\bsub-?agents?\b)")]
    private static partial Regex BuildWorkflow();

    /// <summary>
    /// Whether a file is a dated record, which keeps its words: a ledger snapshot or a review. The index of
    /// each folder is not one.
    /// </summary>
    private static bool IsDatedRecord(string name) =>
        (name.StartsWith("internals/ledger/", StringComparison.Ordinal)
            || name.StartsWith("internals/reviews/", StringComparison.Ordinal))
        && !name.EndsWith("/README.md", StringComparison.Ordinal);

    /// <summary>
    /// No text file in the tree carries a character that a person does not type: an em dash, an en dash, an
    /// ellipsis character, a curly quote or a non-breaking space.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two traps for whoever replaces one. A heading's anchor drops an em dash and keeps a hyphen
    /// (<see cref="MarkdownAnchor"/>), so a dash replaced in a heading moves its anchor. And an XML
    /// comment may not hold two hyphens in a row: MSBuild refuses the project.
    /// </para>
    /// <para>
    /// Files whose bytes are a record are left out (<see cref="IsSwept"/>). The few places that have to
    /// hold such a character are in <see cref="IsAControl"/>.
    /// </para>
    /// </remarks>
    [Test]
    public async Task NoTextFileCarriesACharacterAPersonDoesNotType()
    {
        var offences = new List<string>();
        var scanned = 0;

        foreach (var file in RepositoryLayout.AllFiles)
        {
            var name = Relative(file).Replace('\\', '/');

            if (!IsSwept(name) || await IsBinaryAsync(file))
            {
                continue;
            }

            scanned++;
            offences.AddRange(TypedCharacterOffences(name, await File.ReadAllTextAsync(file.FullName)));
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // The control, one for each character.
        foreach (var character in new[] { EmDash, EnDash, CurlyOpenSingle, CurlyCloseSingle, CurlyOpenDouble, CurlyCloseDouble, Ellipsis, NoBreakSpace })
        {
            await Assert.That(TypedCharacterOffences("internals/TESTING.md", $"a sentence {character} with one in it"))
                .IsNotEmpty()
                .Because($"U+{((int)character).ToString("X4", CultureInfo.InvariantCulture)} is one of the five classes and must be found");
        }

        await Assert.That(TypedCharacterOffences("internals/TESTING.md", "a sentence -- with two hyphens, \"straight quotes\", an apostrophe's and three full stops...")).IsEmpty();

        // A file whose bytes are a record is never read, which is not the same as read and forgiven.
        await Assert.That(IsSwept("internals/evidence/2026-09-23-release-manifest/README.md")).IsFalse();
        await Assert.That(IsSwept("third-party/sqlite/sqlite3.c")).IsFalse();
        await Assert.That(IsSwept("LICENSE")).IsFalse();
        await Assert.That(IsSwept("THIRD-PARTY-NOTICES.txt")).IsFalse();

        // A dated record is read.
        await Assert.That(IsSwept("internals/ledger/2026-09-22-release-session.md")).IsTrue();
        await Assert.That(IsSwept("internals/reviews/2026-08-18-adversarial-locking.md")).IsTrue();
        await Assert.That(IsSwept("CHANGELOG.md")).IsTrue();
        await Assert.That(IsSwept("internals/probes/2026-09-14-firstrun/observe.ps1")).IsTrue();

        // The places that have to hold such a character, in both directions.
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"var c = '{EmDash}';")).IsEmpty();
        await Assert.That(TypedCharacterOffences("internals/probes/a/rig.js", $"const EMDASH = '{EmDash}';")).IsEmpty();
        await Assert.That(TypedCharacterOffences("src/X.cs", $"var c = '{EmDash}';")).IsNotEmpty();

        // The same shape inside a comment is no character literal, so it is refused.
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"// an elision written '{Ellipsis}' in a comment")).IsNotEmpty();
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"/// a doc comment saying '{EmDash}' is a dash")).IsNotEmpty();
        await Assert.That(TypedCharacterOffences("internals/probes/a/rig.ps1", $"# a shell comment saying '{EnDash}' here")).IsNotEmpty();
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"[Arguments(\"A {EmDash} B\", \"a--b\")] // in code")).IsEmpty();
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"// [Arguments(\"A {EmDash} B\")] commented out")).IsNotEmpty();
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"[Arguments(\"A {EmDash} B\", \"a--b\")]")).IsEmpty();
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"// a comment {EmDash} with one")).IsNotEmpty();
        await Assert.That(TypedCharacterOffences("internals/kb/windows/detection.md", $"titled *Untitled {EnDash} Google Chrome for Testing*, four")).IsEmpty();
        await Assert.That(TypedCharacterOffences("internals/kb/windows/processes.md", $"titled *Untitled {EnDash} Google Chrome for Testing*, four")).IsNotEmpty();

        // Not vacuous.
        await Assert.That(scanned).IsGreaterThan(300);
    }

    /// <summary>
    /// The characters, made from their code points, because this file is in the scan. An escape is no way
    /// out: a tool that edits the file can write it as the character itself.
    /// </summary>
    private const char EmDash = (char)0x2014;

    /// <inheritdoc cref="EmDash"/>
    private const char EnDash = (char)0x2013;

    /// <inheritdoc cref="EmDash"/>
    private const char CurlyOpenSingle = (char)0x2018;

    /// <inheritdoc cref="EmDash"/>
    private const char CurlyCloseSingle = (char)0x2019;

    /// <inheritdoc cref="EmDash"/>
    private const char CurlyOpenDouble = (char)0x201C;

    /// <inheritdoc cref="EmDash"/>
    private const char CurlyCloseDouble = (char)0x201D;

    /// <inheritdoc cref="EmDash"/>
    private const char Ellipsis = (char)0x2026;

    /// <inheritdoc cref="EmDash"/>
    private const char NoBreakSpace = (char)0x00A0;

    /// <summary>What each character is, and what to write in its place.</summary>
    private static (char Character, string Instead)[] NotTyped { get; } =
    [
        (EmDash, "an em dash; write two hyphens, or a comma, or two sentences"),
        (EnDash, "an en dash; write a hyphen, or the word 'to'"),
        (CurlyOpenSingle, "a curly opening single quote; write a straight apostrophe"),
        (CurlyCloseSingle, "a curly closing single quote; write a straight apostrophe"),
        (CurlyOpenDouble, "a curly opening double quote; write a straight double quote"),
        (CurlyCloseDouble, "a curly closing double quote; write a straight double quote"),
        (Ellipsis, "an ellipsis character; write three full stops"),
        (NoBreakSpace, "a non-breaking space; write an ordinary space"),
    ];

    /// <summary>
    /// Whether a file's characters are this repository's to choose. A file whose bytes are a record is not
    /// read; a dated record is.
    /// </summary>
    private static bool IsSwept(string name) =>
        !name.StartsWith("internals/evidence/", StringComparison.Ordinal)
        && !name.StartsWith("third-party/", StringComparison.Ordinal)
        && name is not ("LICENSE" or "THIRD-PARTY-NOTICES.txt")

        // Build output below a test project, which the walk reaches and the repository does not hold.
        && !name.Contains("/TestResults/", StringComparison.Ordinal);

    /// <summary>Every such character in one file, outside the places that have to hold one.</summary>
    /// <remarks>
    /// It works on the text alone, so the controls need no file with such a character in the tree.
    /// </remarks>
    private static List<string> TypedCharacterOffences(string name, string text)
    {
        var offences = new List<string>();
        var line = 1;

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '\n')
            {
                line++;
                continue;
            }

            var complaint = NotTyped.FirstOrDefault(entry => entry.Character == text[i]).Instead;

            if (complaint is null || IsAControl(name, text, i))
            {
                continue;
            }

            var from = Math.Max(0, i - 40);
            var excerpt = text[from..Math.Min(text.Length, i + 40)].Replace('\n', ' ');

            offences.Add($"{name}:{line.ToString(CultureInfo.InvariantCulture)}: {complaint} -- {excerpt}");
        }

        return offences;
    }

    /// <summary>Whether one occurrence is a place that has to hold the character.</summary>
    /// <remarks>
    /// <para>
    /// There are three. A character literal in a test or in a probe is a control or a measurement; in the
    /// product it would be output, and is refused. An <c>[Arguments]</c> example holds the rule for a
    /// heading's anchor. And a quotation is named in full.
    /// </para>
    /// <para>
    /// The first two have to stand in code, which <see cref="Harness.Commentary"/> decides: a comment that
    /// quotes one character has the same shape as a literal.
    /// </para>
    /// </remarks>
    private static bool IsAControl(string name, string text, int at)
    {
        foreach (var (file, phrase) in QuotedVerbatim)
        {
            if (name == file
                && text.AsSpan(Math.Max(0, at - phrase.Length), Math.Min(phrase.Length * 2, text.Length - Math.Max(0, at - phrase.Length)))
                    .Contains(phrase, StringComparison.Ordinal))
            {
                return true;
            }
        }

        if (!name.StartsWith("tests/", StringComparison.Ordinal) && !name.StartsWith("internals/probes/", StringComparison.Ordinal))
        {
            return false;
        }

        // Both shapes below are code, so a comment is refused first.
        if (Harness.Commentary.IsCommentary(text, Path.GetExtension(name), at))
        {
            return false;
        }

        if (at > 0 && at + 1 < text.Length && text[at - 1] is '\'' && text[at + 1] is '\'')
        {
            return true;
        }

        var start = text.LastIndexOf('\n', Math.Max(0, at - 1), StringComparison.Ordinal) + 1;

        return text.AsSpan(start, at - start).Contains("[Arguments(", StringComparison.Ordinal);
    }

    /// <summary>
    /// Text that stays as it was written, named one by one: a window title of Chrome's, which has an en
    /// dash, and a sentence about the character itself.
    /// </summary>
    private static (string File, string Phrase)[] QuotedVerbatim { get; } =
    [
        ("internals/kb/windows/detection.md", "Untitled " + EnDash + " Google Chrome for Testing"),
        ("tests/BrowserAI.Tests/ModelSurfaceTests.cs", "(2 bytes) and '" + EmDash + "' (3 bytes)"),
    ];

    /// <summary>
    /// Every batch under <c>internals/evidence</c> is a row in that folder's own index, and every row is a
    /// batch that is there.
    /// </summary>
    /// <remarks>
    /// <para>
    /// No build reads that folder, so a batch that nobody listed is one that nobody finds.
    /// </para>
    /// <para>
    /// Only the first cell of a table row counts: the text above the table links to a batch too.
    /// </para>
    /// </remarks>
    [Test]
    public async Task EveryEvidenceBatchIsARowInItsIndexAndEveryRowIsABatch()
    {
        var evidence = new DirectoryInfo(Path.Combine(RepositoryLayout.Root.FullName, "internals", "evidence"));
        var index = await File.ReadAllTextAsync(Path.Combine(evidence.FullName, "README.md"));

        var present = evidence.EnumerateDirectories().Select(batch => batch.Name).ToArray();
        var listed = EvidenceBatchesIn(index);

        await Assert.That(string.Join(", ", present.Except(listed, StringComparer.Ordinal).Order(StringComparer.Ordinal)))
            .IsEmpty()
            .Because("a batch under internals/evidence/ that its index does not list is a record nobody will find -- add the row");

        await Assert.That(string.Join(", ", listed.Except(present, StringComparer.Ordinal).Order(StringComparer.Ordinal)))
            .IsEmpty()
            .Because("internals/evidence/README.md lists a batch directory that is not there");

        // Not vacuous: rows and batches were found.
        await Assert.That(listed.Count).IsGreaterThan(15);
        await Assert.That(present.Length).IsGreaterThan(15);

        // The controls are put together from parts, so that no line of this file is a Markdown link that
        // DocumentationLinkTests tries to follow.
        const string Opens = "](";

        var row = "| [`9999-01-01-synthetic`" + Opens + "9999-01-01-synthetic/README.md) | What it is | Cited by |";

        await Assert.That(EvidenceBatchesIn(row)).IsEquivalentTo(["9999-01-01-synthetic"]);

        // The same link in running text is not a row.
        var prose = "departure is called out in the batch's own README --\n"
            + "[`2026-08-26-post-course-correction`" + Opens + "2026-08-26-post-course-correction/README.md)\n"
            + "is the only one, and it is one byte, twice.";

        await Assert.That(EvidenceBatchesIn(prose)).IsEmpty();
    }

    /// <summary>The batch that each table row names, in the order of the rows.</summary>
    private static List<string> EvidenceBatchesIn(string index) =>
        [.. EvidenceIndexRow().Matches(index).Select(row => row.Groups["batch"].Value)];

    /// <summary>A row of the index: a table line whose first cell is a linked batch name.</summary>
    [GeneratedRegex(@"(?m)^\|\s*\[`(?<batch>[^`]+)`\]\(")]
    private static partial Regex EvidenceIndexRow();

    /// <summary>
    /// No comment carries what the script that wrote it left behind: a string concatenation, or a
    /// placeholder that was never filled.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The compiler takes such a comment as text. Comments are read and code is not, because a test puts
    /// words together from parts and a shell script calls printf. Code that is quoted inside a comment is
    /// left out too.
    /// </para>
    /// <para>
    /// Two shapes: a quote, a plus, a name, a plus and a quote; and a percent sign with a conversion letter
    /// behind it and no further letter, which keeps an environment variable such as <c>%LocalAppData%</c>
    /// out.
    /// </para>
    /// </remarks>
    [Test]
    public async Task NoCommentCarriesTheResidueOfTheScriptThatWroteIt()
    {
        var offences = new List<string>();
        var scanned = 0;

        foreach (var file in RepositoryLayout.AllFiles)
        {
            var name = Relative(file).Replace('\\', '/');

            if (!IsSwept(name) || !IsCode(Path.GetExtension(name)) || await IsBinaryAsync(file))
            {
                continue;
            }

            scanned++;
            offences.AddRange(ResidueIn(name, await File.ReadAllTextAsync(file.FullName)));
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // Each shape, in each comment syntax the tree writes.
        string[] planted =
        [
            "/// \"\"\" + W + \"\"\" <b>A PARAGRAPH'S LEAD.</b>",
            "// \" + marker + \" a lead",
            "/// ' + Lead.Sign + ' a lead",
            "/// %s <b>A PARAGRAPH'S LEAD.</b>",
            "// %(sign)s a lead",
            "/// the %d files it named",
        ];

        foreach (var line in planted)
        {
            await Assert.That(ResidueIn("tests/X.cs", line))
                .IsNotEmpty()
                .Because($"'{line}' is script residue and must be found");
        }

        await Assert.That(ResidueIn("build/X.ps1", "# %s a lead")).IsNotEmpty();
        await Assert.That(ResidueIn("build/X.sh", "# \" + W + \" a lead")).IsNotEmpty();
        await Assert.That(ResidueIn("internals/probes/a/rig.js", "// %r a lead")).IsNotEmpty();
        await Assert.That(ResidueIn("src/X/X.csproj", "<!-- %s a lead -->")).IsNotEmpty();

        // Shapes that come close and are not residue.
        string[] legitimate =
        [
            // Code quoted in a doc element.
            "/// <c>browserDirectoryPrefix.replace(/-/g, \"_\") + \"-\" + revision</c>, read",
            // The same in a backtick span.
            "// as `name.replace(/-/g, \"_\") + \"-\" + revision`, so that a browser whose",
            // A plus that is a character being named.
            "// difference is the test: base64's alphabet includes '+' and '/', which",
            // An environment variable.
            "/// <c>%LocalAppData%\\BrowserAI.app</c> for the install and",
        ];

        foreach (var line in legitimate)
        {
            await Assert.That(ResidueIn("tests/X.cs", line))
                .IsEmpty()
                .Because($"'{line}' is a legitimate comment the tree carries");
        }

        // An environment variable in bare prose.
        await Assert.That(ResidueIn("internals/probes/a/rig.js", "// Nothing here touches %LocalAppData%\\BrowserAI.app.")).IsEmpty();

        // A plus between two placeholders and not between two quotes.
        await Assert.That(ResidueIn("build/X.ps1", "# `<version core>+<sha>` is the shape the SDK produces, in both the `+` and")).IsEmpty();

        // Code is not read.
        await Assert.That(ResidueIn("build/X.sh", "forced=\"$(printf %s \"${forced:0:1}\" | tr 'A-Z' 'a-z')${forced:1}\"")).IsEmpty();
        await Assert.That(ResidueIn("tests/X.cs", "var needle = \"\"\" + W + \"\"\";")).IsEmpty();

        // Not vacuous.
        await Assert.That(scanned).IsGreaterThan(250);
    }

    /// <summary>Whether the lexer separates comments from code in a file of this kind.</summary>
    private static bool IsCode(string suffix) =>
        suffix is ".cs" or ".js" or ".mjs" or ".ps1" or ".psm1" or ".sh"
            or ".csproj" or ".props" or ".targets" or ".slnx" or ".xml" or ".manifest";

    /// <summary>Every piece of residue in one file's comments, with its line.</summary>
    private static List<string> ResidueIn(string name, string text)
    {
        var offences = new List<string>();

        foreach (var (start, end) in Harness.Commentary.SpansOf(text, Path.GetExtension(name)))
        {
            // Quoted code is blanked to the same length, so that an offset into what is left is still one into the
            // file.
            var comment = QuotedCode().Replace(text[start..end], quoted => new string(' ', quoted.Length));

            foreach (Match residue in Residue().Matches(comment))
            {
                var at = start + residue.Index;
                var line = 1 + text.AsSpan(0, at).Count('\n');
                var what = residue.Groups["joined"].Success
                    ? "a string concatenation, which is the source of the script that wrote this comment"
                    : "a printf placeholder the script that wrote this comment never filled";

                offences.Add($"{name}:{line.ToString(CultureInfo.InvariantCulture)}: {what} -- '{residue.Value}'");
            }
        }

        return offences;
    }

    /// <summary>Code quoted inside a comment: a doc element or a backtick span.</summary>
    [GeneratedRegex(@"(?s)<c>.*?</c>|<code>.*?</code>|`[^`\n]*`")]
    private static partial Regex QuotedCode();

    /// <summary>The two shapes that a script leaves in a comment it wrote.</summary>
    /// <remarks>
    /// The conversion stands in a group of its own, so that no closing bracket in the pattern has an
    /// opening parenthesis behind it, which <see cref="DocumentationLinkTests"/> reads as a Markdown link.
    /// </remarks>
    [GeneratedRegex(@"(?<joined>[""']\s*\+\s*[A-Za-z_][A-Za-z0-9_.]*(?:\([^()\n]*\))?\s*\+\s*[""'])|(?<placeholder>(?<![%\w])%(?:\([A-Za-z_]\w*\))?(?:[sdrif])(?![A-Za-z0-9%]))")]
    private static partial Regex Residue();
}
