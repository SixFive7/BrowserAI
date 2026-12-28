// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Eight rules from <c>AGENTS.md</c> that were held by habit alone -- two until
/// 2026-08-17, four until 2026-08-23, one until 2026-08-24 and one until
/// 2026-09-15.
/// </summary>
/// <remarks>
/// <para>
/// <b>"Prefer a mechanism over a habit. If a rule can be a failing test, a hook
/// or an analyzer, make it one."</b> Every rule below could be, and none was. The
/// SPDX rule was kept by 222 files out of 224 -- which is what a habit looks like
/// right up to the moment somebody adds the 225th.
/// </para>
/// <para>
/// <b>Three of the four added on 2026-08-23 were found the same way: by somebody
/// noticing, and not by a run.</b> Console windows flashing over whatever is
/// on screen, six suite runs to a release batch, from two launch sites out of ten
/// that had not set <c>CreateNoWindow</c>. A wall-clock bound on a call that
/// cannot block, which survived a hand sweep that deleted five of its siblings.
/// And a <c>STARTUPINFO</c> field the launcher had carried unread since it was
/// written, because the flag that makes Windows look at it was never set.
/// </para>
/// <para>
/// <b>The fourth is different and is the one to read the remarks on:</b>
/// <see cref="EveryRawHandleThatOutlivesItsExpressionIsRefCounted"/> is the
/// assertable part of a fix that could not be planted red, and it is a weaker
/// claim than the others make.
/// </para>
/// <para>
/// <b>The eighth, added 2026-09-15, is the only one a release gate found
/// and not a person.</b>
/// <see cref="EveryArmInAFileThatOverridesTheEnvironmentRunsBesideNothing"/> is
/// the rule a doc comment had already stated and stated wrongly -- it asked for
/// a shared <i>key</i>, which holds an arm apart from the arms carrying the same
/// key and from nothing else, while the readers of a process-wide environment
/// variable are every child every other arm starts. Three arms went red for a
/// download nobody could see the cause of, and the release stopped at item 8.
/// </para>
/// <para>
/// <b>The seventh, added 2026-08-24, is the one the other six rest on.</b>
/// <see cref="TheScannedCorpusIsExactlyWhatGitSaysTheRepositoryHolds"/> asserts
/// that the corpus every scan here reads is the set of files git considers part
/// of this repository. It was a sentence in a doc comment that had been false by
/// 520 files, and a rule applied to the wrong corpus is a rule nobody is
/// keeping.
/// </para>
/// </remarks>
internal sealed partial class HouseRuleTests
{
    [Test]
    public async Task EverySourceFileCarriesTheTwoLineSpdxHeader()
    {
        // "Source files carry the two-line SPDX header used at the top of this
        // file. Use the LicenseRef- form; the bare FSL-1.1-MIT identifier is
        // forbidden by the licence."
        var offenders = new List<string>();

        foreach (var file in Scope())
        {
            // The head only. A header is a header because it is at the top, and
            // matching anywhere would pass on a file that merely mentions SPDX
            // in prose -- which several files in this repository do.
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

        // Not vacuous. A scope that stopped resolving would leave the assertion
        // above green over nothing at all, which is the standing failure mode of
        // every test that reads the tree and not the code.
        await Assert.That(Scope().Count).IsGreaterThan(200);
    }

    [Test]
    public async Task NoTestInTheTreeIsSkipped()
    {
        // "No release with a skipped, quarantined or conditionally-ignored test.
        // A Skip in the tree at release time is a red build wearing a disguise."
        //
        // ⚠️ The needle is composed, not spelled, so this file does not
        // match its own scan -- the trap NeverByImageNameTests assembles its
        // needles to avoid, and one this session fell into twice before
        // learning. Comments are stripped as well, so that the sentence above
        // quoting the rule is not itself a violation of it.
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

        // What this does NOT cover, said and not implied: a test skipped at
        // run time because something it depends on failed. TUnit reports that as
        // "Skipped due to failed dependencies", and it is a consequence of a red
        // test and not a second defect -- the run summary already carries it,
        // and the failing dependency is what has to be fixed.
        await Assert.That(RepositoryLayout.SourceAndScriptFiles.Count(file => file.Extension is ".cs")).IsGreaterThan(100);
    }

    /// <summary>
    /// <b>Every process this tree starts is started without a console
    /// window</b>, asserted at each launch site and not counted per file.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Redirecting the streams is not what suppresses the window, and the
    /// difference was measured, not assumed</b> -- 2026-08-23, Windows 11
    /// 26200, .NET 10, from a parent with <b>no console of its own</b>, streams
    /// redirected on both arms:
    /// </para>
    /// <list type="table">
    /// <listheader><term>Launch</term><description>New visible top-level windows</description></listheader>
    /// <item><term><c>CreateNoWindow = true</c></term><description><b>0</b></description></item>
    /// <item><term><c>CreateNoWindow = false</c></term><description><b>2</b> -- <c>CASCADIA_HOSTING_WINDOW_CLASS</c> titled <c>pwsh.exe</c>, plus a <c>PseudoConsoleWindow</c></description></item>
    /// </list>
    /// <para>
    /// <b>The parent's own console decides whether the omission is visible,
    /// which is why this went unnoticed for so long.</b> Measured the same day:
    /// with a console-bearing parent, a child started without the flag
    /// <i>joins</i> that console -- its process list went from 3 to 4 -- and no
    /// window appears. With the flag, the child gets a private console nothing
    /// is attached to (process list 1). So a suite run from a terminal shows
    /// nothing, and the identical run from an agent harness, a scheduled task or
    /// any other windowless parent flashes a terminal per launch.
    /// <b>The console host on Windows 11 is Windows Terminal</b>, so a scan for
    /// the old <c>ConsoleWindowClass</c> finds nothing -- that was measured too,
    /// and it is why the figures above come from a diff of every visible
    /// top-level window and not from a class filter.
    /// </para>
    /// <para>
    /// <b>A tree-as-text scan and not an analyzer, because the rule is not
    /// expressible as a banned symbol.</b> <c>BannedApiAnalyzers</c> can forbid a
    /// type; it cannot say <i>this type is fine as long as one of its properties
    /// is set</i>, and a real Roslyn analyzer would mean a new project shipped to
    /// enforce one rule. <c>NeverByImageNameTests</c> is the precedent, and it
    /// buys the same thing here: no exception for test code.
    /// </para>
    /// <para>
    /// <b>What it cannot see, said and not implied.</b> (1) A factory
    /// returning a half-built <c>ProcessStartInfo</c> for its caller to finish is
    /// reported as a violation -- deliberately, because the flag must be set where
    /// the object is built or a reader cannot tell either. (2) The flag must be
    /// within <see cref="LaunchWindowLines"/> lines of the launch; further away
    /// is not credited, and that is the same judgement. (3) It reads text, so a
    /// launch through something it does not name -- a shell helper, a scheduled
    /// task, a script this repository does not hand-write -- is invisible to it.
    /// (4) JavaScript composed inside a C# string, which two containment arms
    /// hand to <c>node -e</c>, is read as a C# literal and not as a script.
    /// </para>
    /// <para>
    /// ⚠️ <b>Widened 2026-09-24 in three directions, Q278.</b> <i>Previously the
    /// scan read <c>.cs</c> files only and credited <c>CreateNoWindow</c> wherever
    /// it appeared.</i> (a) <b>A script's launches</b>: a <c>.js</c>, <c>.cjs</c> or
    /// <c>.mjs</c> call into <c>child_process</c> must pass <c>windowsHide:
    /// true</c>, Node's spelling of the same flag, and a <c>Start-Process</c> in a
    /// <c>.ps1</c> must pass <c>-WindowStyle Hidden</c> or <c>-NoNewWindow</c>. The
    /// first of those two is accepted because it was measured, not assumed: the
    /// gate drivers' own shape, <c>Start-Process pwsh -WindowStyle Hidden ...
    /// -RedirectStandardOutput</c>, left its console window invisible and started
    /// no Windows Terminal or OpenConsole process at all, 0 visible windows over 23
    /// seconds, measured 2026-09-24 and kept at
    /// <c>internals/evidence/2026-09-24-velopack-rows/logs/I1-hidden-pwsh.txt</c>. (b)
    /// <b>A Windows-subsystem binary is not credited with the flag</b>, because
    /// <c>CREATE_NO_WINDOW</c> governs a console and does nothing for a GUI child's
    /// window: a launch whose executable, or the ten lines above it, names
    /// <see cref="WindowsSubsystemBinaries"/> is an offence however the flag is set,
    /// and the way out is <see cref="PrivateDesktop.LaunchAsync"/>. It was credited at
    /// two sites until this day, and one of them put a task dialog on the
    /// maintainer's screen in every full run for nine days.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROL, synthetic on purpose. A scan whose needles
        // stopped matching reports the tree clean, and that is indistinguishable
        // from the tree BEING clean. This proves the predicate still catches the
        // exact omission the two real sites carried on 2026-08-23.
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

        // The other half of it: the same shape WITH the flag is not reported, so
        // the rule is about the flag and not about the type.
        var corrected = planted.Take(4).Append("            " + Flag + " = true,").Append("        };").ToArray();

        await Assert.That(Window(corrected, LaunchSites(corrected)[0].Line).Contains(Flag, StringComparison.Ordinal)).IsTrue();
        await Assert.That(ConsoleOffences(corrected, LaunchSites(corrected)[0].Line, LaunchSites(corrected)[0].What)).IsEmpty();

        // ⚠️ A WINDOWS-SUBSYSTEM BINARY IS NOT CREDITED WITH THE FLAG, in both
        // shapes the two real sites had: named on the launch line, and named in a
        // local a few lines above it.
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

        // ⚠️ THE SCRIPT HALVES, both directions each, over the same reader the
        // tree goes through -- so a comment that mentions a launch is not one.
        await Assert.That(ScriptLaunchOffences(["const c = spawn(node, [], { stdio: 'pipe' });"], ".mjs", out _).Count).IsEqualTo(1);
        await Assert.That(ScriptLaunchOffences(["const c = spawn(node, [], {", "  windowsHide: true,", "});"], ".mjs", out _)).IsEmpty();
        await Assert.That(ScriptLaunchOffences(["cp.execFileSync('pwsh', ['-c', 'x']);"], ".cjs", out _).Count).IsEqualTo(1);
        await Assert.That(ScriptLaunchOffences(CodeOnly("// spawn(node) is how it used to be done\n", ".js").Split('\n'), ".js", out _)).IsEmpty();

        await Assert.That(ScriptLaunchOffences(["Start-Process pwsh -ArgumentList '-NoProfile'"], ".ps1", out _).Count).IsEqualTo(1);
        await Assert.That(ScriptLaunchOffences(["Start-Process pwsh -WindowStyle Hidden -ArgumentList '-NoProfile'"], ".ps1", out _)).IsEmpty();
        await Assert.That(ScriptLaunchOffences(["Start-Process pwsh `", "    -NoNewWindow -Wait"], ".ps1", out _)).IsEmpty();
        await Assert.That(ScriptLaunchOffences(CodeOnly("<#\n.EXAMPLE\n    Start-Process pwsh -ArgumentList x\n#>\n", ".ps1").Split('\n'), ".ps1", out _)).IsEmpty();

        // Not vacuous over the tree either: ten launch sites as of 2026-08-23, and
        // the two spawns in build/upstream-snapshots.mjs since the script half.
        await Assert.That(sites).IsGreaterThanOrEqualTo(8);
        await Assert.That(scriptSites).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>
    /// The binaries this tree builds as Windows-subsystem executables, by the
    /// names a launch site spells them with.
    /// </summary>
    /// <remarks>
    /// <b>By name, so a launch through a variable holding another GUI binary is
    /// invisible</b> -- Velopack's own <c>Setup.exe</c> and <c>Update.exe</c>, run
    /// with <c>--silent</c>, are launched that way and are not asserted about here.
    /// </remarks>
    private static readonly string[] WindowsSubsystemBinaries = ["App" + "Executable", "App" + "FileName"];

    /// <summary>How far above a launch a Windows-subsystem binary may be named and still be read as its executable.</summary>
    private const int GuiLookbackLines = 10;

    /// <summary>The complaints about one <c>.cs</c> launch site.</summary>
    /// <param name="lines">The file, comment-only lines already removed.</param>
    /// <param name="line">The launch's own line.</param>
    /// <param name="what">What kind of launch it is.</param>
    /// <returns>Nothing, or one complaint.</returns>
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
    /// <param name="text">The file's text.</param>
    /// <param name="suffix">Its extension, with the dot.</param>
    /// <returns>The code, every comment character a space.</returns>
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

    /// <summary>A <c>child_process</c> call, bare or through the usual module aliases.</summary>
    [GeneratedRegex(@"(?:(?<![\w.$])|\b(?:cp|childProcess|child_process)\.)(?:spawnSync|spawn|execFileSync|execFile|execSync|exec|fork)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex NodeLaunch();

    /// <summary>Node's spelling of the flag.</summary>
    [GeneratedRegex(@"windowsHide\s*:\s*true", RegexOptions.CultureInvariant)]
    private static partial Regex NodeHide();

    /// <summary>A <c>Start-Process</c> invocation.</summary>
    [GeneratedRegex(@"\bStart-Process\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PowerShellLaunch();

    /// <summary>What keeps a <c>Start-Process</c> child's console off the screen.</summary>
    [GeneratedRegex(@"-WindowStyle\s+['""]?Hidden\b|-NoNewWindow\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PowerShellHide();

    /// <summary>The complaints about one script's launches.</summary>
    /// <param name="code">The script, comments blanked, split into lines.</param>
    /// <param name="suffix">Its extension, with the dot.</param>
    /// <param name="sites">How many launches were read.</param>
    /// <returns>One complaint per launch that is not hidden.</returns>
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

                // The invocation is the line and every line a trailing backtick
                // carries it onto.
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
    /// How far below a launch the flag may be set and still be credited.
    /// </summary>
    /// <remarks>
    /// The furthest real one in this tree is seven lines. Forty is generous
    /// enough that no honest site is reported and short enough that the flag
    /// stays where a reader of the launch can see it.
    /// </remarks>
    private const int LaunchWindowLines = 40;

    /// <summary>
    /// The managed property and the native creation flag share a name, so one
    /// needle covers both launch paths. Composed so this file does not match its
    /// own scan.
    /// </summary>
    private const string Flag = "CreateNo" + "Window";

    /// <summary>Every place in one file's lines that starts a process.</summary>
    /// <param name="lines">The file, comment-only lines already removed.</param>
    /// <returns>The line index of each launch, and what it is.</returns>
    private static List<(int Line, string What)> LaunchSites(string[] lines)
    {
        var managed = "Process" + "StartInfo";
        var native = "CreateProcess" + "W(";
        var found = new List<(int, string)>();

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];

            // ⚠️ THE TYPE NAME AND `new ` SEPARATELY, not the two joined.
            // `new ProcessStartInfo` as one string missed
            // `new System.Diagnostics.ProcessStartInfo` -- which is precisely
            // how one of the two sites this rule was written for was spelled,
            // so the first version of this scan reported one offender where
            // there were two. Requiring `new ` as well is what keeps the
            // mention on line 55 of FakeChildHarnessTests, and the type's name
            // in a `using`, from being read as a launch.
            if (line.Contains(managed, StringComparison.Ordinal)
                && line.Contains("new ", StringComparison.Ordinal))
            {
                found.Add((index, managed));
            }
            else if (line.Contains(native, StringComparison.Ordinal)
                && !line.Contains("partial", StringComparison.Ordinal)
                && !line.Contains("extern", StringComparison.Ordinal))
            {
                // The extern declaration is not a launch, and it is excluded by
                // what declares it and not by the file it sits in -- so a
                // second declaration is excluded for the same reason, and a
                // second CALL is not excluded at all.
                found.Add((index, native));
            }
        }

        return found;
    }

    /// <summary>
    /// <b>No ordinary test raises a real toast</b>, by either route to one, and
    /// both test projects read the file that bans the first.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Q278, added 2026-09-24.</b> A toast is drawn by the shell, so
    /// <see cref="WindowWatch"/> cannot attribute one to the run that raised it:
    /// the banner lands over whatever the person at the machine is doing and the
    /// run's own rows say nothing. The maintainer's rule, verbatim: <i>"make sure
    /// this focus stealing is not something that ends up in the testbed."</i>
    /// </para>
    /// <para>
    /// <b>Two routes and two mechanisms.</b> The WinRT projection is banned in
    /// <c>tests/BrowserAI.Tests/BannedSymbols.txt</c>, which both test projects
    /// read; neither resolves the projection today, so that half goes live the
    /// day one is referenced. The route that needs no projection -- the runtime
    /// class name handed to <c>RoGetActivationFactory</c>, which is how the
    /// NativeAOT prototype of 2026-09-24 raised one -- is what this reads the
    /// tests' code for. Comments are blanked first, so writing down why is not an
    /// offence.
    /// </para>
    /// <para>
    /// <b>The release-run exception is not here yet</b>: one suppressed toast read
    /// back from the notification history belongs to the toast work, and arrives
    /// with it as a named exception to this arm and not as a hole in it.
    /// <i>Added 2026-10-08 by addition: the toast work arrived without it, because
    /// the one-binary build's rule is that nothing a run starts shows a toast, a
    /// suppressed one included; <c>ToastInteropTests</c> composes a real toast
    /// object and reads every setting back without showing it.</i>
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // Both test projects read the ban. A project that did not would be the
        // one place a projection could be referenced without it going live.
        foreach (var project in new[] { "BrowserAI.Tests.csproj", "BrowserAI.TestProbe.csproj" })
        {
            var file = RepositoryLayout.ProjectFiles.Single(candidate => string.Equals(candidate.Name, project, StringComparison.OrdinalIgnoreCase));
            var text = await File.ReadAllTextAsync(file.FullName);

            await Assert.That(ReadsTheSuitesBans(text)).IsTrue().Because($"{project} must read tests/BrowserAI.Tests/BannedSymbols.txt");
        }

        // ⚠️ THE POSITIVE CONTROL, both directions, through the same reader: the
        // activation is named, and the same words in a comment are not.
        var activation = "var factory = Activate(\"Windows.UI.Notifications." + "ToastNotificationManager\");";

        await Assert.That(ToastActivations(CodeOnly(activation, ".cs")).Count).IsEqualTo(1);
        await Assert.That(ToastActivations(CodeOnly("// " + activation, ".cs"))).IsEmpty();
        await Assert.That(ReadsTheSuitesBans("<AdditionalFiles Include=\"..\\BrowserAI.Tests\\" + "BannedSymbols.txt\" />")).IsTrue();
        await Assert.That(ReadsTheSuitesBans("<AdditionalFiles Include=\"..\\..\\build\\" + "BannedSymbols.txt\" />")).IsFalse();

        // Not vacuous: the whole of the suite's code was read.
        await Assert.That(read).IsGreaterThan(100);
    }

    /// <summary>What names a real toast's activation, built from halves so this file carries none of it.</summary>
    private static readonly string[] ToastNeedles =
    [
        "Windows.UI.Notifications." + "ToastNotificationManager",
        "Windows.UI.Notifications." + "ToastNotifier",
        "CreateToast" + "Notifier",
    ];

    /// <summary>Every toast needle one file's code carries.</summary>
    /// <param name="code">The code, comments blanked.</param>
    /// <returns>The needles found.</returns>
    private static List<string> ToastActivations(string code) =>
        [.. ToastNeedles.Where(needle => code.Contains(needle, StringComparison.Ordinal))];

    /// <summary>Whether a project file reads the suite's own banned-symbols file.</summary>
    /// <param name="project">The project file's text.</param>
    /// <returns><see langword="true"/> when an additional file names it.</returns>
    private static bool ReadsTheSuitesBans(string project) =>
        SuitesBans().IsMatch(project);

    /// <summary>An additional file that is the suite's banned-symbols file and not the repository's.</summary>
    [GeneratedRegex(@"<AdditionalFiles\s+Include=""(?:\.\.\\BrowserAI\.Tests\\)?BannedSymbols\.txt""", RegexOptions.CultureInvariant)]
    private static partial Regex SuitesBans();

    /// <summary>The lines a launch's flag may be set in.</summary>
    /// <param name="lines">The file's lines.</param>
    /// <param name="start">The launch's own line.</param>
    /// <returns>Those lines, joined.</returns>
    private static string Window(string[] lines, int start) =>
        string.Join('\n', lines.Skip(start).Take(LaunchWindowLines));

    /// <summary>
    /// No assertion in the tree bounds a <b>measured</b> duration from above by
    /// a number it invented.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The rule is that every duration is a hang detector or it is a
    /// defect</b>, settled 2026-08-18 and written out in
    /// [Testing](../../internals/TESTING.md). A hang detector derives its
    /// bound from the vocabulary -- <c>TestDefaults</c>, or the product constant
    /// the call is actually governed by. A promptness claim reaches for a
    /// literal, because there is nothing for it to derive from. So the
    /// mechanisable half of the rule is exactly that: <b>an upper bound on a
    /// measured duration has to name something.</b>
    /// </para>
    /// <para>
    /// <b>Kept by hand, and by hand it did not hold.</b> The 2026-08-18 sweep
    /// deleted five of these; two survived it, and both were still there on
    /// 2026-08-23 -- one bounding a zero-timeout acquire by the product's own
    /// five-second gate, which then measured 5.2 s, and one bounding the same
    /// call in each of eight probe processes by a bare 1000. The second was
    /// found only because the first was fixed and somebody went looking.
    /// </para>
    /// <para>
    /// <b>What it deliberately does not catch, stated, not glossed:</b> a
    /// promptness claim wearing a named constant. <c>IsLessThan</c> against a
    /// small <c>TestDefaults</c> value is indistinguishable from a hang detector
    /// by text alone, and it is the reason the prose half of the rule still
    /// needs a reader. Lower bounds are not examined at all -- load can only make
    /// one pass -- and neither is the inverse shape a test uses to watch a call
    /// <i>fail</i> to return.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROL, synthetic because the tree is clean and a
        // clean tree is indistinguishable from a scan whose needles stopped
        // matching. This is the exact assertion removed from
        // SessionLockTests.TheSweepScopeIsTryAcquireAndSkipAtZeroTimeout on
        // 2026-08-23, rebuilt from pieces so that this file does not match its
        // own scan.
        var measured = "(double)report[\"" + ClockKey + "\"]!)";
        string[] planted = ["        await " + Assertion + measured + "." + Upper + "(1000);"];

        var caught = DurationBounds(planted);

        await Assert.That(caught.Count).IsEqualTo(1);
        await Assert.That(IsInvented(caught[0].Bound)).IsTrue();

        // The other half of it: the same assertion deriving its bound is not
        // reported, so the rule is about the number and not about the shape.
        string[] corrected = ["        await " + Assertion + measured + "." + Upper + "(LockScopes.PerDirectoryGate.TotalMilliseconds);"];

        await Assert.That(IsInvented(DurationBounds(corrected)[0].Bound)).IsFalse();

        // And a wrapped duration is not a way round it either.
        string[] wrapped = ["        await " + Assertion + measured + "." + Upper + "(TimeSpan.FromSeconds(5));"];

        await Assert.That(IsInvented(DurationBounds(wrapped)[0].Bound)).IsTrue();

        // Not vacuous over the tree: the two surviving bounds as of 2026-08-23,
        // both of which derive.
        await Assert.That(bounds).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>
    /// A raw handle value that outlives the expression that read it is held by a
    /// reference count for as long as it does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A <c>SafeHandle</c>'s protection ends at
    /// <c>DangerousGetHandle</c>.</b> What comes back is a number, and a number
    /// does not root anything, does not stop a concurrent <c>Dispose</c> and
    /// does not survive Windows recycling the value. Used inline, in one
    /// expression, that is fine and every site here does it. Stored -- written
    /// into native memory, or wrapped in a non-owning handle a thread pool will
    /// read later -- it is a use-after-close waiting for a race, and the two ways
    /// out are a reference count or a barrier.
    /// </para>
    /// <para>
    /// <b>This is the assertable part of a fix that could not be planted
    /// red</b>, and the exception is recorded where the rule is, in
    /// [the working instructions](../../AGENTS.md). It cannot
    /// prove the pair is correctly placed and it does not claim to: what it
    /// holds is that a file where a raw value escapes carries one at all, so the
    /// next escape written without one is a red build and not a review
    /// somebody has to happen to do.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROL. Both escape shapes this tree has, rebuilt
        // from pieces: the job handle written into the process attribute list,
        // and the process handle wrapped for a thread-pool wait.
        var intoNativeStorage = "                " + Storage + "IntPtr(jobStorage, job.Handle." + Raw + "());";
        var intoANonOwningHandle = "            signal.SafeWaitHandle = new SafeWaitHandle(handle." + Raw + "(), " + NonOwning + ");";

        await Assert.That(HandleEscapes([intoNativeStorage, intoANonOwningHandle]).Count).IsEqualTo(2);
        await Assert.That(Offends(string.Join('\n', [intoNativeStorage, intoANonOwningHandle]))).IsNotNull();

        // The same two shapes WITH the pair are not reported, so the rule is
        // about the reference count and not about the escape.
        string[] held =
        [
            "                job.Handle." + AddRef + "(ref counted);",
            intoNativeStorage,
            intoANonOwningHandle,
            "            _job." + ReleaseRef + "();",
        ];

        await Assert.That(Offends(string.Join('\n', held))).IsNull();

        // And an inline use is not an escape at all, which is what keeps the
        // five sites that pass the value straight into one call out of this.
        string[] inline = ["        if (!IsProcessInJob(process, Handle." + Raw + "(), out var result))"];

        await Assert.That(HandleEscapes(inline).Count).IsEqualTo(0);
        await Assert.That(Offends(string.Join('\n', inline))).IsNull();

        // Not vacuous over the tree: the two real escapes as of 2026-08-23.
        await Assert.That(escapes).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>
    /// <b>Every arm in a test file that overrides a process-wide environment
    /// variable carries <c>[NotInParallel]</c> with no key</b> -- which in TUnit
    /// means it runs beside nothing at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A key is the wrong instrument, and the reason is the reader.</b>
    /// <c>Environment.SetEnvironmentVariable(name, value)</c> is process scope,
    /// and every child any arm in the suite starts inherits the block -- so the
    /// readers of a scoped variable are not the other arms that scope it, they
    /// are <i>all of them</i>, and they hold no key, open no scope and cannot be
    /// enumerated. <b>Measured on the 2026-09-15 release gate, run 1:</b> the
    /// real-installer arm, correctly <c>[NotInParallel]</c> on the MCP client's
    /// group, held <c>BROWSERAI_ROOT</c> at an empty scratch data root for a few
    /// seconds; three arms in two other classes launched product children in that
    /// window, the children read the override, correctly reported first use of
    /// Chromium, began a <b>203.8 MB</b> provisioning download into the installer
    /// arm's scratch root and refused the call. Three red arms, none of them the
    /// one that opened the scope, and the release stopped.
    /// </para>
    /// <para>
    /// <b>The file is the unit, not the arm, and that is deliberate.</b> The
    /// scope is usually opened through a helper -- this repository's is a private
    /// factory method returning one -- so an arm-by-arm rule would have to resolve
    /// call graphs out of text, and the arm that forgets is by definition the one
    /// nobody classified. A file that constructs one is a file whose arms run
    /// alone. <c>[NotInParallel]</c> on the class satisfies it in one line and is
    /// what a new arm inherits.
    /// </para>
    /// <para>
    /// ⚠️ <b>This is the assertable half of a race no timing test can plant, and
    /// it is not a new exception to the rule that a behaviour change is watched
    /// red.</b> <b>The scan itself was planted red</b>, against this tree's own
    /// <c>RealInstallerTests</c> as it stood on 2026-09-15 -- the keyed attribute
    /// the race was measured through -- and against synthetic keyed, absent and
    /// keyless controls. <b>And once against a live reproduction</b>: a full
    /// suite run with the keyed attributes put back went red on all three of the
    /// original arms with the original message, on this scan naming the keyed
    /// arm, and on the installer arm's own data-root assertion naming sixteen
    /// foreign files -- five reds, three of them the race and two of them the
    /// halves of the fix seeing it. What cannot be planted is the <i>race</i>
    /// <b>on demand</b>: it needs one
    /// arm's few-second window to overlap another arm's browser launch, which is a
    /// scheduler outcome and not a call, and a test that provoked it by timing
    /// would be the promptness claim
    /// <see cref="NoAssertionBoundsAMeasuredDurationWithANumberItInvented"/>
    /// forbids. This sits where
    /// <see cref="EveryRawHandleThatOutlivesItsExpressionIsRefCounted"/> sits and
    /// makes the same weaker claim in the same words: it holds that the attribute
    /// is <i>there</i>, never that the sandbox is correct.
    /// </para>
    /// <para>
    /// <b>What it reads is the spelling, which is stricter than TUnit's semantics
    /// and is said, not implied.</b> The trimmed line must be exactly the
    /// keyless attribute; <c>[NotInParallel(Order = 1)]</c> carries no key either
    /// and would still be reported. An attribute written on the same line as the
    /// member, or a key composed at run time, is outside it -- the same line-based
    /// limit every scan in this file has.
    /// </para>
    /// <para>
    /// ⚠️ <b>The line-based limit bites on the CONSTRUCTION too, and that half was
    /// measured, not reasoned -- added 2026-09-22 by addition.</b>
    /// <see cref="OverridesTheEnvironment"/> needs the type name and the
    /// construction on <i>one</i> line. Adding the onboarding seed to
    /// <see cref="RegistrationTests"/>' factory wrapped it over two, and this
    /// scan immediately stopped seeing that file at all: the tree count fell
    /// <b>2 → 1</b> and the arm went red on its own non-vacuity floor, which is
    /// exactly what that floor exists for and is the only reason it was noticed.
    /// The factory was put back on one line; <b>the scan was not widened and the
    /// floor was not lowered</b>, because widening it is a behaviour change owed
    /// its own red test and lowering it would have hidden the blind spot instead
    /// of recording it. <b>So a two-line construction is still invisible here</b>,
    /// and the floor is what would catch the next one.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE CONTROLS, synthetic because the tree is clean and a clean tree
        // is indistinguishable from a scan whose needles stopped matching. The
        // construction is rebuilt from pieces so that this file does not put
        // itself in scope.
        var construction = "        using var sandbox = new " + Sandbox + "(name, value);";
        string[] armAndBody = ["    [Test]", "    public async Task AnArmThatScopesOne()", "    {", construction, "    }"];

        // Keyed: the exact shape the race was measured through, and it does not
        // satisfy the rule.
        string[] keyed = ["internal sealed class Synthetic", "{", "    [NotInParallel(Group)]", .. armAndBody, "}"];

        await Assert.That(OverridesTheEnvironment(string.Join('\n', keyed))).IsTrue();
        await Assert.That(Offences(string.Join('\n', keyed)).Count).IsEqualTo(1);

        // Absent: nothing at all.
        string[] absent = ["internal sealed class Synthetic", "{", .. armAndBody, "}"];

        await Assert.That(Offences(string.Join('\n', absent)).Count).IsEqualTo(1);

        // Keyless on the arm, and keyless on the class -- the form this repository
        // uses. Both satisfy it.
        string[] onTheArm = ["internal sealed class Synthetic", "{", "    " + Exclusive, .. armAndBody, "}"];
        string[] onTheClass = [Exclusive, "internal sealed class Synthetic", "{", .. armAndBody, "}"];

        await Assert.That(Offences(string.Join('\n', onTheArm))).IsEmpty();
        await Assert.That(Offences(string.Join('\n', onTheClass))).IsEmpty();

        // And the target-typed construction a factory method uses, which is the
        // shape a scan looking only for `new Sandbox(` would walk straight past.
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

        // The other half of it: a file that opens no scope is not examined at
        // all -- an ordinary arm carrying no attribute is the normal state of
        // every other test file here -- so this is a rule about the scope
        // and not about parallelism.
        string[] noScope = ["internal sealed class Synthetic", "{", "    [Test]", "    public async Task AnOrdinaryArm()", "    {", "    }", "}"];

        await Assert.That(OverridesTheEnvironment(string.Join('\n', noScope))).IsFalse();
        await Assert.That(Offences(string.Join('\n', noScope))).IsEmpty();

        // Not vacuous over the tree: the two files that construct one as of
        // 2026-09-15 -- the real-installer arm, and the registration arms.
        await Assert.That(files).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>The keyless attribute, which in TUnit runs an arm beside nothing at all.</summary>
    private const string Exclusive = "[NotInParallel]";

    /// <summary>The harness type, composed so this file does not match its own scan.</summary>
    private const string Sandbox = "Environment" + "Scope";

    /// <summary>The whole rule, for one file: nothing to say unless it opens a scope.</summary>
    /// <remarks>
    /// <b>The guard is inside the rule and not beside it</b>, so the controls
    /// below exercise what the scan applies and not a piece of it. Watched
    /// red on exactly that distinction: with the two halves separate, the
    /// no-scope control reported the ordinary unserialised arm that every other
    /// test file in this repository has.
    /// </remarks>
    /// <param name="code">The file's text, comment-only lines already blanked.</param>
    /// <returns>One description per uncovered arm; empty for a file with no scope in it.</returns>
    private static List<string> Offences(string code) =>
        OverridesTheEnvironment(code) ? Unserialised(code) : [];

    /// <summary>Whether a test file constructs a process-wide environment scope.</summary>
    /// <remarks>
    /// <b>Two shapes, because the second is the one in this tree.</b> A direct
    /// <c>new Sandbox(</c>, and a target-typed <c>new(</c> on a line that names
    /// the type -- which is how a factory method returning one is written, and
    /// which a scan looking only for the first would miss entirely.
    /// </remarks>
    /// <param name="code">The file's text, comment-only lines already blanked.</param>
    /// <returns><see langword="true"/> when the file constructs one.</returns>
    private static bool OverridesTheEnvironment(string code) =>
        code.Split('\n').Any(line =>
            line.Contains("new " + Sandbox + "(", StringComparison.Ordinal)
            || (line.Contains(Sandbox, StringComparison.Ordinal) && line.Contains("new(", StringComparison.Ordinal)));

    /// <summary>The arms in a file that are not held apart from the whole suite.</summary>
    /// <param name="code">The file's text, comment-only lines already blanked.</param>
    /// <returns>One description per uncovered arm; empty when the class carries it.</returns>
    private static List<string> Unserialised(string code)
    {
        var lines = code.Split('\n');
        var uncovered = new List<string>();

        // On the class: the attribute, then whatever else the type carries, then
        // the declaration. One line covers every arm below it.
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
    /// <param name="lines">The file's lines.</param>
    /// <param name="from">The line after the attribute.</param>
    /// <returns><see langword="true"/> when the next declaration is a type.</returns>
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

    /// <summary>The contiguous run of attribute lines one attribute sits in.</summary>
    /// <param name="lines">The file's lines.</param>
    /// <param name="at">A line holding an attribute.</param>
    /// <returns>The first and last line of the run.</returns>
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
    /// <b>Every scratch <c>CLAUDE_CONFIG_DIR</c> this suite hands the real client
    /// is seeded as already onboarded, before any <c>claude</c> runs.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The shape being guarded against.</b> Three sites point
    /// <c>CLAUDE_CONFIG_DIR</c> at a fresh, empty directory and then start the
    /// real <c>claude.exe</c>. To that client an empty configuration directory is
    /// a machine nobody has signed in on, and the flow it may run for one opens a
    /// browser window -- on the maintainer's own desktop, since that is where this
    /// suite runs. <b>It has not happened</b>, and the reason it has not is
    /// recorded, not assumed: every <c>hasCompletedOnboarding</c> read in
    /// the client this was established against sits on the REPL, login or nudge
    /// paths and none on the <c>mcp</c> subcommand path. That is a fact about one
    /// build of somebody else's binary, which is exactly the kind of fact this
    /// repository refuses to rest on.
    /// </para>
    /// <para>
    /// <b>What the marker is, and where it came from</b>, is on
    /// <see cref="OnboardedClientConfig"/> with the bundle's own source quoted:
    /// <c>hasCompletedOnboarding</c> in <c>$CLAUDE_CONFIG_DIR\.claude.json</c>,
    /// and the value written is the client's own <c>plugin eval</c> sandbox
    /// recipe and not something invented here.
    /// </para>
    /// <para>
    /// ⚠️ <b>This holds that the seeding is THERE, never that it works</b> --
    /// the same weaker claim, in the same words, as
    /// <see cref="EveryRawHandleThatOutlivesItsExpressionIsRefCounted"/> and
    /// <see cref="EveryArmInAFileThatOverridesTheEnvironmentRunsBesideNothing"/>.
    /// Proving it works means running the sign-in flow to see it suppressed,
    /// which is the event being guarded against, so it is <b>not</b> a third
    /// exception to the plant-it-red rule: <b>the scan itself was planted red</b>,
    /// against this tree's own three sites as they stood before the guard, and
    /// against synthetic seeded and unseeded controls.
    /// </para>
    /// <para>
    /// <b>Since 2026-12-26 the seeding is in one place, and so is the naming.</b>
    /// <see cref="ScratchHomes"/> makes the folders of every AI app the payload's
    /// RegisterAI knows and seeds Claude Code's, and no other file gives one of those
    /// variables a folder, so an arm can neither hand over an unseeded one nor hand
    /// over one app's folder and forget another's. Watched red against this tree
    /// before the last arm was moved onto it. <i>Previously a value assigned to the
    /// configuration-directory variable had to name the seeding on its own line,
    /// which three sites did, and Codex's home was nobody's rule.</i>
    /// </para>
    /// <para>
    /// <b>What it reads is the line</b>, which is the same limit every scan in
    /// this file has: a variable whose name reaches the block some other way is
    /// outside it, and what such a child reaches is the empty folder of
    /// <see cref="HomeCanaries"/>, which fails the run.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // Two arms of the clearance hand a script a folder where the client's settings are not,
        // and that script starts no client.
        await Assert.That(string.Join(Environment.NewLine, offenders.Where(offender => !offender.Contains("SuiteCoverageTests.", StringComparison.Ordinal)))).IsEmpty();

        // Not vacuous over the tree: the one place that seeds, and the two arms that are let through.
        await Assert.That(string.Join(", ", made)).IsEqualTo("ScratchHomes.cs");
        await Assert.That(offenders.Count).IsEqualTo(2);

        // THE CONTROLS, synthetic because a guarded tree is indistinguishable from a
        // scan whose needle stopped matching. The names are composed so that this file does
        // not put itself in scope.
        foreach (var name in HarnessVariables.KnownToday.Select(variable => "\"" + variable + "\"").Concat(["HarnessVariables." + nameof(HarnessVariables.CodexHome)]))
        {
            await Assert.That(NamesAnAppsFolder("            [" + name + "] = clientConfig.Path,").Count).IsEqualTo(1);
            await Assert.That(NamesAnAppsFolder("        using var scope = new(" + name + ", directory);").Count).IsEqualTo(1);
            await Assert.That(NamesAnAppsFolder("        Environment.SetEnvironmentVariable(" + name + ", directory);").Count).IsEqualTo(1);

            // A line that reads one hands nothing over.
            await Assert.That(NamesAnAppsFolder("        var read = homes.Environment[" + name + "];")).IsEmpty();
        }
    }

    /// <summary>The seeding of a scratch configuration directory, composed so that this file is not a place that does it.</summary>
    private const string Seam = nameof(OnboardedClientConfig) + "." + nameof(OnboardedClientConfig.SeedAsync);

    /// <summary>Lines that name the folder an AI app keeps its settings in, for a process.</summary>
    /// <remarks>
    /// <b>Three shapes</b>: an entry of a block, a constructor's argument, and a call that sets
    /// the variable. A line that reads one, or declares its name, gives no folder.
    /// </remarks>
    /// <param name="code">The file's text, comment-only lines already blanked.</param>
    /// <returns>One trimmed line per site.</returns>
    private static List<string> NamesAnAppsFolder(string code) =>
        [.. code.Split('\n')
            .Where(line => AppVariableNames.Any(name =>
                line.Contains("[" + name + "] =", StringComparison.Ordinal)
                || line.Contains("(" + name + ",", StringComparison.Ordinal)))
            .Select(line => line.Trim())];

    /// <summary>How a line of the suite can name one of the apps' variables: quoted, or by its constant.</summary>
    private static readonly string[] AppVariableNames =
    [
        .. HarnessVariables.KnownToday.Select(variable => "\"" + variable + "\""),
        "HarnessVariables." + nameof(HarnessVariables.ClaudeConfigDir),
        "HarnessVariables." + nameof(HarnessVariables.CodexHome),
        "HarnessVariables." + nameof(HarnessVariables.DeepSeekHome),
    ];

    /// <summary>The member an attribute block belongs to, for the failure message.</summary>
    /// <param name="lines">The file's lines.</param>
    /// <param name="last">The last line of the attribute block.</param>
    /// <returns>The declaration, trimmed, or the line number when there is none.</returns>
    private static string Member(string[] lines, int last) =>
        last + 1 < lines.Length && lines[last + 1].Trim().Length > 0
            ? lines[last + 1].Trim()
            : $"the arm declared at line {(last + 1).ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// <b>No index walk follows every entry on the machine and then throws away
    /// the ones outside its subtree</b> -- the filter belongs above the open, not
    /// below it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Following an entry is not free and the cost is not local.</b>
    /// <c>SessionIndex.Follow</c> ends at <c>SessionLock.ReadRecordAsync</c>, which
    /// opens the session's store read-only and waits <c>SQLITE_BUSY</c> and
    /// <c>SQLITE_IOERR</c> out inside <c>RenameWindow</c>'s budget -- so one
    /// session anywhere on the machine whose <c>browserai.data</c> is denied or
    /// whose holder is dying adds that budget to a walk scoped to a completely
    /// unrelated tree. A subtree caller that filters afterwards pays it for every
    /// session on the machine, to report the few that matched.
    /// <i>(Corrected 2026-08-26, previously "a strict parse of up to 250 log
    /// entries and all their arguments, opened through
    /// <c>RenameWindow.WaitOutAsync</c> ... whose <c>browserai.json</c> is denied or
    /// held" -- the record is a database, there is no cap on entries and no
    /// argument is stored at all. The cost is smaller and the position of the
    /// filter is the same rule.)</i>
    /// </para>
    /// <para>
    /// ⚠️ <b>This is a rule about the POSITION of the filter and not about the
    /// word.</b> <c>Follow()</c> stays exactly as it is and stays whole-machine:
    /// <c>SessionIndex.Sweep</c>, <c>SessionManager.LiveSessionsAsync</c> and
    /// <c>StraySweep</c> all need every entry, and the non-vacuity assertion
    /// below is what keeps a later change from quietly moving the two of them
    /// this scan can see onto the subtree read.
    /// </para>
    /// <para>
    /// <b>What it cannot see:</b> a filter applied to the walk's result somewhere
    /// other than inside the loop body -- a LINQ <c>Where</c> over
    /// <c>Follow()</c>, or a second pass over a list. It reads the loop that
    /// <c>.Follow()</c> opens and nothing else, which is the shape both offenders
    /// had.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROL, synthetic on purpose. A scan whose needles
        // stopped matching reports the tree clean, and that is indistinguishable
        // from the tree BEING clean. This is the exact shape both offenders
        // carried on 2026-08-24.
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

        // The other half of it: the same loop over the scoped read, with no
        // filter in the body, is not reported -- so the rule is the position of
        // the filter and not the presence of the word.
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

        // Not vacuous over the tree either: two loops of this shape as of
        // 2026-08-24, re-measured, not estimated -- `SessionManager`'s
        // reinstall census and `StraySweep`'s -- and both must stay
        // whole-machine. `SessionIndex.Sweep` is a third whole-machine reader and
        // is deliberately not one of these two: it calls `Follow()` on itself and
        // reads the result into a local, which is a shape this scan does not see
        // and says so above.
        await Assert.That(walks).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>
    /// <b>The subtree prefix is derived in exactly one place</b> -- case-fold,
    /// then a separator -- and that place is <c>CanonicalPath</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>W8, and the reason it needs a scan and not a note.</b>
    /// <c>SessionIndex.IsUnder</c>'s own remark says <i>"Do not re-derive it ...
    /// Two spellings of this predicate is the class of defect this repository
    /// keeps re-finding"</i> -- and <c>SessionManager.BeneathAsync</c> was re-deriving
    /// the prefix three lines below a call into that very member, and had been
    /// since before the remark was written. It was benign because its input
    /// happened to be canonical already; what makes it worth a mechanism is that
    /// nothing said so and nothing would have noticed when it stopped being
    /// true.
    /// </para>
    /// <para>
    /// <b>The shape, and it is the shape both offenders had:</b> a case-fold
    /// whose result is extended by a directory separator within the next few
    /// lines. The predicate that <i>consumes</i> a prefix is deliberately not
    /// caught -- <c>IsUnder</c> composes <c>Key + separator</c> with no fold of
    /// its own, because <see cref="BrowserAI.Sessions.SessionPath.Key"/> is
    /// already folded -- so this is a rule about deriving the prefix and not
    /// about the characters.
    /// </para>
    /// <para>
    /// <b>What it cannot see:</b> a derivation split across more than the window
    /// below, or one that folds through a helper and not through
    /// <c>ToUpperInvariant</c>. Both would be new shapes and not the one
    /// that was there.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROL, synthetic on purpose and copied from the
        // offender as it stood on 2026-08-26. A scan whose needle stopped
        // matching reports the tree clean, which is indistinguishable from the
        // tree BEING clean.
        string[] planted =
        [
            "        var prefix = root." + Fold + ";",
            "        prefix = prefix.EndsWith(Path.DirectorySeparatorChar) ? prefix : prefix + Path.DirectorySeparatorChar;",
        ];

        await Assert.That(PrefixDerivations(planted).Count).IsEqualTo(1);

        // The other half: the corrected shape, and the consumer that is allowed
        // to compose a separator because it folds nothing.
        string[] corrected =
        [
            "        var prefix = " + Home[..^3] + ".PrefixOf(root);",
            "        return (candidate.Key + Path.DirectorySeparatorChar).StartsWith(prefix, StringComparison.Ordinal);",
        ];

        await Assert.That(PrefixDerivations(corrected)).IsEmpty();

        // Not vacuous over the tree: the fold itself is still there to be found,
        // in the identity chain and in the provisioning gate's own digest.
        await Assert.That(folds).IsGreaterThanOrEqualTo(3);
    }

    /// <summary>
    /// <b>The three whole-machine index readers still take the whole-machine
    /// read</b>, by name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Added 2026-08-24, because <c>SessionIndex.Follow</c>'s own remark
    /// said this was already asserted and it was not.</b> That remark named three
    /// callers -- <c>Sweep</c>, <c>SessionManager.LiveSessionsAsync</c> and
    /// <c>StraySweep</c> -- and cited
    /// <see cref="NoIndexWalkFiltersBySubtreeAfterFollowingTheEntry"/> for it.
    /// That scan names none of them: it holds that no <c>foreach</c> over the
    /// whole-machine read filters by subtree inside its body, and that at least
    /// two such loops exist. Two of the three were therefore held only by a
    /// <c>&gt;= 2</c> lower bound on a loop <i>shape</i>, and the third -- <c>Sweep</c>,
    /// which reads the result into a local -- by nothing at all, as that scan's own
    /// comment concedes.
    /// </para>
    /// <para>
    /// <b>Each is machine-wide by design and the reason differs per caller</b>:
    /// <c>SessionIndex.Sweep</c> would otherwise leave entries un-swept forever;
    /// <c>SessionManager.LiveSessionsAsync</c> answers about a browsers root that is
    /// machine-wide; <c>StraySweep.AttributeByProfileLockAsync</c>'s whole reach is the
    /// point of it. Moving any of them onto the subtree read is a behaviour change
    /// that has to be made deliberately, which is what a named assertion costs and
    /// a lower bound does not.
    /// </para>
    /// <para>
    /// <b>It reads the member's brace-matched body</b>, so the call may sit in a
    /// loop header, in a local, or in an expression -- the shape is not the rule,
    /// the whole-machine read is. The positive control is synthetic and runs in
    /// both directions, because every member in the tree satisfies this today and
    /// a scan that can only come back clean is indistinguishable from one that
    /// cannot read.
    /// </para>
    /// <para>
    /// <i>Corrected 2026-10-11 (previously the three declarations and the two reads
    /// without the <c>Async</c> suffix)</i>, when the maintainer's decision 54 made each
    /// of them asynchronous: the scan went red on that day's tree naming all three as
    /// not declared, which is the renamed-member finding its last control holds.
    /// </para>
    /// <para>
    /// <b>Watched red twice, against the real regression and not against the
    /// control.</b> With <c>SessionManager.LiveSessionsAsync</c> moved onto the subtree
    /// read this failed naming the file and the member, and the older scan failed
    /// too -- with <i>Expected to be greater than or equal to 2 but received 1</i>,
    /// which names nothing. With <c>SessionIndex.Sweep</c> moved instead, this was
    /// the <b>only</b> red of the nine in this class: that caller reads the result
    /// into a local, which is a shape the loop scan cannot see. That is the gap
    /// this test closes, stated as what was measured.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROL, BOTH DIRECTIONS. The first is the shape a
        // later change would leave behind; the second is what the tree has now.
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

        // ⚠️ AND THE SECOND SPELLING, BOTH DIRECTIONS. Since 2026-08-26 a caller
        // may take the whole-machine read at a stated depth -- the sweep does, so
        // that it opens no session's store -- and scope is what this gate is
        // about. `Walk(under: null, ...)` is the same scope and passes;
        // `Walk(prefix, ...)` is the regression at any depth and does not.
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

        // And a member that is not there at all is a finding and not a pass,
        // because a renamed member would otherwise be silently unchecked.
        await Assert.That(NotTakingTheWholeMachineRead(kept, "synthetic.cs", "private List<string> Renamed()").Count).IsEqualTo(1);
    }

    /// <summary>
    /// Whether one named member still reads the whole machine, as findings.
    /// </summary>
    /// <param name="lines">The file, comment-only lines already removed.</param>
    /// <param name="file">What to call it in a finding.</param>
    /// <param name="member">The declaration the body is matched from.</param>
    /// <returns>Nothing when it does; one finding when it does not.</returns>
    private static List<string> NotTakingTheWholeMachineRead(string[] lines, string file, string member)
    {
        var declared = Array.FindIndex(lines, line => line.Contains(member, StringComparison.Ordinal));

        if (declared < 0)
        {
            return [$"{file}: '{member}' is not declared there, so nothing holds it to the whole-machine read"];
        }

        var body = Body(lines, declared);

        // ⚠️ TWO SPELLINGS OF ONE READ, and the second arrived 2026-08-26 with
        // the sweep going probe-first. What this gate means is that the reader's
        // SCOPE is the whole machine; what it used to test was the single
        // spelling that then existed. `Walk(under: null, ...)` is the same scope at
        // a shallower depth -- the sweep opens no session's store -- and reading
        // depth as scope would have made the honest fix indistinguishable from
        // the regression this exists to catch.
        return body.Contains(Walk + "()", StringComparison.Ordinal) || body.Contains(WholeMachine, StringComparison.Ordinal)
            ? []
            : [$"{file}: '{member}' calls neither {Walk}() nor {WholeMachine}...), so a whole-machine reader has been scoped to a subtree"];
    }

    /// <summary>
    /// The predicate that decides a session is under a subtree, composed so this
    /// file does not match its own scan.
    /// </summary>
    private const string Subtree = "IsUnder" + "(";

    /// <summary>The whole-machine read, composed for the same reason.</summary>
    /// <remarks>
    /// <i>Corrected 2026-10-11 (previously the read without the <c>Async</c> suffix)</i>,
    /// when the maintainer's decision 54 made the index's reads asynchronous: the walk
    /// scan read no loop on that day's tree, <i>"Expected to be greater than or equal to
    /// 2 but received 0"</i>.
    /// </remarks>
    private const string Walk = "Fol" + "lowAsync";

    /// <summary>
    /// The whole-machine read spelled as the walk itself, which is what a caller
    /// that also chooses a depth writes.
    /// </summary>
    /// <remarks>
    /// <b>The <c>under: null</c> is the load-bearing half and the depth is not.</b>
    /// Scope is what this gate is about: <c>Walk(prefix, ...)</c> is the regression,
    /// whatever depth follows it.
    /// </remarks>
    private const string WholeMachine = "Wal" + "kAsync(under: null";

    /// <summary>The case-fold half of a prefix derivation.</summary>
    private const string Fold = "ToUpper" + "Invariant()";

    /// <summary>The one file a prefix derivation may live in.</summary>
    private const string Home = "Canonical" + "Path.cs";

    /// <summary>
    /// How many lines past a case-fold the separator may appear before this
    /// stops reading the two as one derivation.
    /// </summary>
    /// <remarks>
    /// <b>Two, because that is what the shape needs and one more than it uses.</b>
    /// Both offenders wrote the fold and the separator on consecutive lines; a
    /// window wide enough to span a whole method would report the identity
    /// chain, which folds a path for a hash and never for a prefix.
    /// </remarks>
    private const int PrefixWindow = 2;

    /// <summary>Every prefix derivation in one file's lines.</summary>
    /// <param name="lines">The file, comment-only lines already removed.</param>
    /// <returns>The line index of each derivation.</returns>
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

    /// <summary>Every loop in one file's lines that walks the whole index.</summary>
    /// <param name="lines">The file, comment-only lines already removed.</param>
    /// <returns>The line index of each walk, and the text of its body.</returns>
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

    /// <summary>One loop body, brace-matched from the header down.</summary>
    /// <param name="lines">The file, comment-only lines already removed.</param>
    /// <param name="header">The line the <c>foreach</c> is on.</param>
    /// <returns>Every line of the body, joined.</returns>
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
    /// Every <c>STARTUPINFO</c> field this tree assigns is paired with the flag
    /// that makes <c>CreateProcessW</c> read it, and every flag it sets is paired
    /// with a field.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A <c>STARTUPINFO</c> field with no flag beside it is not a setting --
    /// it is dead memory that reads like one</b>, and there is no diagnostic
    /// anywhere: the struct takes the value, the call ignores it, and the source
    /// says what somebody meant and not what happens. That is how
    /// <c>ShowWindow</c> sat in <c>JobLauncher</c>'s struct unread from the day
    /// it was written until 2026-08-23, with <c>CREATE_NO_WINDOW</c> beside it
    /// looking like the thing that covered it -- which it is not, because
    /// <c>CREATE_NO_WINDOW</c> is about a console child and says nothing about a
    /// GUI child's first window.
    /// </para>
    /// <para>
    /// <b>Both directions, because each catches a different mistake.</b> A field
    /// without its flag is a setting that silently does nothing. A flag without
    /// its field is a promise to Windows that the struct carries a value, so the
    /// zero left there by <c>default</c> is used as if it had been chosen -- and
    /// for <c>STARTF_USESHOWWINDOW</c> that zero is <c>SW_HIDE</c>.
    /// </para>
    /// <para>
    /// <b>The precedent is
    /// <c>ProcessLogTests.EveryTimedWaitForExitIsFollowedByABareOne</c></b>: a
    /// pairing no analyzer and no banned symbol can require, because each half is
    /// perfectly legal on its own. <i>That scan was deleted 2026-10-11, when every
    /// <c>WaitForExit</c> overload was banned and nothing was left to pair.</i>
    /// </para>
    /// <para>
    /// <b>What it cannot see, stated, not glossed:</b> a struct built any
    /// way other than <c>= default(StartupInfo...)</c>. It finds the local from its
    /// declaration and reads the assignments through that name, so an object
    /// initialiser or a <c>new()</c> would be invisible -- which is what the
    /// non-vacuity assertion at the end is for, and why it counts declarations
    /// and not only offences.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROL, and its first case is the real defect: the
        // struct carrying ShowWindow with only STARTF_USESTDHANDLES in its flags,
        // which is what this tree shipped until 2026-08-23. Composed from pieces
        // so that this file does not match its own scan.
        var declared = $"            var startupInfo = default({Struct}Ex);";
        var showWindow = $"            startupInfo.{Struct}.ShowWindow = ShowNoActivate;";
        var handles = $"            startupInfo.{Struct}.StdInput = pipes.ChildStandardInput;";
        const string Constants = "    private const uint UseStd = 0x00000100;\n    private const uint UseShow = 0x00000001;\n    private const uint UseSize = 0x00000002;";

        var dead = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = UseStd;\n{handles}\n{showWindow}";

        await Assert.That(StartupInfoSites(dead).Count).IsEqualTo(1);
        await Assert.That(Unpaired(StartupInfoSites(dead)[0])).IsNotEmpty();

        // The same struct with the flag added is not reported, so the rule is
        // about the pairing and not about the field.
        var paired = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = UseStd | UseShow;\n{handles}\n{showWindow}";

        await Assert.That(Unpaired(StartupInfoSites(paired)[0])).IsEmpty();

        // ⚠️ AND THE CONVERSE, which is the half a one-directional version would
        // miss: a flag promising Windows a value the struct never carries, so
        // the zero from `default` is honoured as though somebody chose it.
        var promised = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = UseStd | UseSize;\n{handles}";

        await Assert.That(Unpaired(StartupInfoSites(promised)[0])).IsNotEmpty();

        // A flag this scan cannot resolve to a number is an offence and not a
        // silent zero -- an unreadable flags expression must not read as clean.
        var opaque = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = SomethingElse;\n{handles}";

        await Assert.That(Unpaired(StartupInfoSites(opaque)[0])).IsNotEmpty();

        // ⚠️ A FIELD THE TABLE DOES NOT NAME IS AN OFFENCE. Title is read with no
        // flag for a console child and means something else under two STARTF_
        // bits, so it has to be named in the table before anything may assign it.
        var unnamed = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = UseStd;\n{handles}\n            startupInfo.{Struct}.Title = title;";

        await Assert.That(Unpaired(StartupInfoSites(unnamed)[0])).IsNotEmpty();

        // And the one field with no flag at all, named, is assigned freely.
        var desktop = $"{Constants}\n{declared}\n            startupInfo.{Struct}.Flags = UseStd;\n{handles}\n            startupInfo.{Struct}.Desktop = name;";

        await Assert.That(Unpaired(StartupInfoSites(desktop)[0])).IsEmpty();

        // Not vacuous over the tree: the product's launcher and the breakaway
        // probe, as of 2026-08-23. The probe assigns no gated field and sets no
        // flags, which is the compliant shape and not an exemption.
        await Assert.That(sites).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>How many lines of a fluent assertion carry its bound.</summary>
    private const int AssertionWindowLines = 4;

    /// <summary>
    /// Composed so this file does not match its own scan -- every needle below is
    /// built at run time and appears nowhere in the source as one string.
    /// </summary>
    private const string Assertion = "Assert" + ".That(";

    private const string Upper = "IsLess" + "Than";

    private const string ClockKey = "elapsed" + "Milliseconds";

    private const string Raw = "Dangerous" + "GetHandle";

    private const string AddRef = "Dangerous" + "AddRef";

    private const string ReleaseRef = "Dangerous" + "Release";

    private const string NonOwning = "owns" + "Handle: false";

    private const string Storage = "Marshal" + ".Write";

    /// <summary>The words that mean a value was measured off a clock.</summary>
    private static readonly string[] ClockWords = ["Elap" + "sed", ClockKey, "Stop" + "watch"];

    /// <summary>
    /// Every upper bound an assertion in one file's lines puts on a measured
    /// duration.
    /// </summary>
    /// <remarks>
    /// A window and not a line, because a fluent assertion wraps and its
    /// bound is routinely two lines below its subject. A window that mentions no
    /// clock is skipped entirely, which is what keeps every ordinary comparison
    /// in the suite out of this.
    /// </remarks>
    /// <param name="lines">The file, comment-only lines already removed.</param>
    /// <returns>The line index of each assertion, and the bound it used.</returns>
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
    /// <param name="bound">The bound expression, as written.</param>
    /// <returns><see langword="true"/> if nothing named it.</returns>
    private static bool IsInvented(string bound) =>
        BareNumber().IsMatch(bound) || WrappedNumber().IsMatch(bound);

    /// <summary>
    /// Every place in one file's lines where a raw handle value is stored and
    /// not consumed.
    /// </summary>
    /// <param name="lines">The file, comment-only lines already removed.</param>
    /// <returns>The escaping lines, trimmed.</returns>
    private static List<string> HandleEscapes(string[] lines) =>
    [
        .. lines
            .Where(line => line.Contains(Raw, StringComparison.Ordinal)
                && (line.Contains(Storage, StringComparison.Ordinal) || line.Contains(NonOwning, StringComparison.Ordinal)))
            .Select(line => line.Trim()),
    ];

    /// <summary>The struct's own name, composed so this file does not match its own scan.</summary>
    private const string Struct = "Startup" + "Info";

    /// <summary>How long any scan regex may run before it is a defect in the scan.</summary>
    private static readonly TimeSpan ScanPatience = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The <c>STARTUPINFO</c> fields Windows reads only when a companion flag
    /// says to, with the bit that says so.
    /// </summary>
    /// <remarks>
    /// <b>The bit, not the spelling.</b> The flags expression is resolved through
    /// the file's own <c>const</c> declarations down to a number, so renaming a
    /// constant cannot quietly satisfy this and writing <c>0x101</c> by hand
    /// cannot quietly dodge it.
    /// </remarks>
    private static readonly (uint Bit, string Flag, string[] Fields)[] GatedFields =
    [
        (0x00000001, "STARTF_USESHOWWINDOW", ["ShowWindow"]),
        (0x00000002, "STARTF_USESIZE", ["XSize", "YSize"]),
        (0x00000004, "STARTF_USEPOSITION", ["X", "Y"]),
        (0x00000008, "STARTF_USECOUNTCHARS", ["XCountChars", "YCountChars"]),
        (0x00000010, "STARTF_USEFILLATTRIBUTE", ["FillAttribute"]),
        (0x00000100, "STARTF_USESTDHANDLES", ["StdInput", "StdOutput", "StdError"]),

        // ⚠️ NO FLAG, AND THAT IS AN ENTRY AND NOT AN ABSENCE -- 2026-09-24. A field
        // this table does not name is refused, so a field Windows reads with no
        // flag at all has to be named here, with no bit, to be assigned anywhere.
        (NoFlag, "no flag: the size CreateProcessW reads first", ["Cb"]),

        // lpDesktop, which JobLauncher sets when the suite starts a child on a
        // PrivateDesktop -- Q279. CreateProcessW reads it whenever it is not NULL,
        // and NULL means the caller's own desktop. Watched red without this entry
        // on 2026-09-24, naming JobLauncher.cs and the field.
        (NoFlag, "no flag: read whenever it is not NULL", ["Desktop"]),
        (NoFlag, "no flag: read under EXTENDED_STARTUPINFO_PRESENT, which is a creation flag", ["AttributeList"]),
    ];

    /// <summary>The bit an entry carries when Windows reads its field with no flag.</summary>
    private const uint NoFlag = 0;

    /// <summary>Every <c>STARTUPINFO</c> a file builds, with what it assigned.</summary>
    /// <param name="code">One file's code.</param>
    /// <returns>The assigned field names and the flags expression, per struct.</returns>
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
    /// <param name="site">One <c>STARTUPINFO</c> and what was assigned to it.</param>
    /// <returns>One complaint per unpaired field or flag.</returns>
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

        // ⚠️ A FIELD THIS SCAN DOES NOT KNOW IS AN OFFENCE, AND NOT A SILENT PASS
        // -- 2026-09-24. Until then an assignment to a field outside the table was
        // ignored, so the one field with no flag at all could be set, or a new
        // gated one added, and the pairing rule would have said nothing about it.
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
    /// <b>The two literals the session guard is made of are the two literals it
    /// is written with</b> -- <c>Hold</c>'s <c>FileShare.Read</c>, and the probe's
    /// <c>FileAccess.ReadWrite</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Six properties rest on two arguments, and neither of them looks load-
    /// bearing at the call site.</b> <c>FileShare.Read</c> on the hold is what
    /// makes one writer per directory, admits every reader, and lets the OS
    /// release the claim on death; <c>FileAccess.ReadWrite</c> on the probe is
    /// what makes the probe detectable by that share mode at all. Widen the
    /// first to <c>ReadWrite</c> and two BrowserAIs drive one profile. Narrow
    /// the second to <c>Read</c> and every probe answers <i>free</i> about a
    /// session somebody is driving -- <b>and every test above still passes</b>,
    /// because both perturbations produce a file that opens.
    /// </para>
    /// <para>
    /// <b>Why a tree-as-text scan and not an assertion in
    /// <c>LockFileTests</c>.</b> The behavioural arms there drive the real
    /// kernel and are the primary check; what they cannot say is <i>this is the
    /// mechanism, do not negotiate it</i>. A banned symbol cannot either --
    /// <c>FileShare</c> is fine everywhere else in the tree, and what is
    /// forbidden is one value in one method. This is the same judgement
    /// <see cref="EveryProcessLaunchInTheTreeSuppressesTheConsoleWindow"/> makes
    /// about <c>CreateNoWindow</c>.
    /// </para>
    /// <para>
    /// <b>Q119, and it is the half a document cannot keep.</b> The six
    /// properties are written down in
    /// [ARCHITECTURE](../../internals/ARCHITECTURE.md#locking-ownership-and-the-sweep);
    /// this is what makes the two that live in an argument list survive an edit
    /// nobody reviews.
    /// </para>
    /// <para>
    /// <b>What it cannot see:</b> a third open of the same file added elsewhere,
    /// and whether the values are <i>correct</i> -- it holds that they are the
    /// ones this design chose, which is why the behavioural arms stay.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheSessionGuardsTwoLoadBearingLiteralsAreTheOnesItIsWrittenWith()
    {
        var guards = RepositoryLayout.ProductSourceFiles
            .Where(file => string.Equals(file.Name, GuardFile, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Named, not walked, so a rename or a move is a red build instead
        // of a scan that quietly reads nothing. That is the failure mode of
        // every rule keyed on a file name.
        await Assert.That(guards.Count).IsEqualTo(1);

        var code = await RepositoryLayout.ReadCodeAsync(guards[0]);

        await Assert.That(string.Join(Environment.NewLine, GuardOffences(code))).IsEmpty();

        // ⚠️ BOTH DIRECTIONS, off a synthetic pair and not off a rewrite of
        // the real file: the two opens are formatted differently -- one line and
        // five -- so a perturbation spelled against today's layout would go
        // looking for a string that a reflow had moved, and report the reflow as
        // the defect. What the shape supports is a control that carries the same
        // declarations with the same arguments, which is what this is.
        const string Correct = """
            public static LockFileHold Hold(string path) =>
                new(new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1), path);

            public static LockFileAnswer Probe(string path)
            {
                using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            }
            """;

        await Assert.That(GuardOffences(Correct)).IsEmpty();

        // The two perturbations an edit would plausibly make, each with the
        // sentence that makes it sound reasonable: share writes "so a second
        // handle can be taken", and probe read-only "so the look disturbs
        // nothing". Both leave a file that opens, and both are caught here.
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

        // And a file the scan cannot find the opens in is two offences and
        // not a pass, which is the vacuity every rule of this shape is prone
        // to.
        await Assert.That(GuardOffences("internal static class LockFile { }").Count).IsEqualTo(2);
    }

    /// <summary>The file the whole of directory ownership is written in.</summary>
    private const string GuardFile = "LockFile.cs";

    /// <summary>
    /// The two opens, and what each one must ask for.
    /// </summary>
    /// <remarks>
    /// Keyed on the declaration and not on a line number, and read out of
    /// the <c>new FileStream(</c> that follows it, so reformatting the argument
    /// list cannot satisfy this and moving the method cannot vacate it.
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

    /// <summary>The whole per-file judgement, so the control can drive both directions through it.</summary>
    /// <param name="code">The guard's code, comments already stripped.</param>
    /// <returns>One complaint per open that does not ask for what it must.</returns>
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
    /// ⚠️ <b>A plain <c>Contains</c> is satisfied by the one edit this rule
    /// exists to catch</b>: <c>FileShare.ReadWrite</c> carries
    /// <c>FileShare.Read</c> inside it, so the widened share mode would read as
    /// the narrow one. The member has to end where it ends.
    /// </remarks>
    /// <param name="arguments">The argument list.</param>
    /// <param name="member">The <c>Type.Member</c> spelling required.</param>
    /// <returns>Whether it is named as a whole token.</returns>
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

    /// <summary>The argument list of the first <c>new FileStream(</c> after a declaration.</summary>
    /// <param name="code">The file's code.</param>
    /// <param name="declaration">The declaration to start looking at.</param>
    /// <returns>The arguments, or <see langword="null"/> when there is no such open.</returns>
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

    /// <summary>Parses a hexadecimal or decimal literal as written in source.</summary>
    /// <param name="token">The literal.</param>
    /// <param name="value">The value.</param>
    /// <returns>Whether it parsed.</returns>
    private static bool TryNumber(string token, out uint value) =>
        token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(token.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)
            : uint.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    /// <summary>The whole per-file judgement, so the control can drive both directions through it.</summary>
    /// <param name="code">One file's code.</param>
    /// <returns>The escaping lines if it offends, otherwise <see langword="null"/>.</returns>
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

    /// <summary>
    /// Every file this repository hand-writes in a form that can carry a comment.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The code, the scripts, the prose and the build files. <b>What is outside
    /// it is outside for a reason, and the reasons are not interchangeable:</b>
    /// </para>
    /// <list type="bullet">
    /// <item>
    /// <b>JSON has no comment syntax at all</b> -- thirteen tracked files, four of
    /// them lock files nobody writes by hand. <c>drift-check.json</c>,
    /// <c>upstream-review.json</c> and <c>tool-verdicts.json</c> carry a
    /// <c>_license</c> key instead, which is the closest the format allows.
    /// <i>Corrected 2026-08-26 (previously "twelve"), when
    /// <c>tool-verdicts.json</c> arrived.</i>
    /// </item>
    /// <item>
    /// <b><c>upstream-snapshots/</c> is foreign bytes</b>, exempted from
    /// normalisation by <c>.gitattributes</c> and compared byte-for-byte against
    /// what the build regenerates. A header would make the gate permanently red
    /// on a difference that is not one.
    /// </item>
    /// <item>
    /// <b><c>LICENSE</c> is the licence</b>, and <c>THIRD-PARTY-NOTICES.txt</c>
    /// carries other people's terms. Stamping this project's identifier on
    /// either would be a claim about somebody else's text.
    /// </item>
    /// </list>
    /// <para>
    /// <c>.gitignore</c>, <c>.gitattributes</c> and <c>BrowserAI.slnx</c> could
    /// carry one and do not. That is a gap and not a decision, and it is left
    /// open here instead of closed quietly, because widening the scope is a
    /// change to what the rule means and belongs to whoever owns the rule.
    /// </para>
    /// </remarks>
    /// <returns>The files, deduplicated, in path order.</returns>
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

    /// <summary>
    /// No update call in this tree is made with an unbounded cancellation token.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b><c>CancellationToken.None</c> on one of these is a call with no
    /// bound at all.</b> <c>VelopackUpdateClient</c> builds its
    /// <c>UpdateManager</c> from a bare URL, so Velopack's own
    /// <c>SimpleWebSource</c> supplies the default <c>HttpClient</c> timeout --
    /// <b>thirty minutes</b>. The server's update lane wrapped the identical calls in
    /// <c>UpdateService.CrashTripwire</c> from the day it was written; the
    /// configuration app called them on the UI thread with
    /// <c>.GetAwaiter().GetResult()</c> and <c>CancellationToken.None</c>, which
    /// is a frozen window -- no repaint, no cursor, no close button -- for as long
    /// as the feed takes to answer. <i>Added 2026-09-16.</i>
    /// </para>
    /// <para>
    /// <b>A tree-as-text scan, because the defect is an ARGUMENT again.</b> No
    /// analyzer can say <i>this parameter may not be this particular static
    /// property</i>, and no test can hold a slow feed still. What is assertable
    /// is that every caller names a token of its own.
    /// </para>
    /// <para>
    /// <b>What it cannot see:</b> whether the token is bounded by anything
    /// sensible. That half is
    /// <see cref="BrowserAI.Tests.BackgroundUpdatesTests.ACheckThatNeverAnswersEndsAtItsBudgetAndTheNextCheckRuns"/>,
    /// which holds the background's check to its budget on the clock it moves.
    /// <i>Corrected 2026-10-10 (previously
    /// <c>PageServiceTests.AFolderFeedWithNoReleaseListIsNotUpToDateAndAHungCheckCanBeGivenUp</c>,
    /// which held the page's check to the server's own tripwire): the page's own check
    /// is deleted under the maintainer's "9 a", and the background makes these calls.
    /// Corrected 2026-10-03 (previously
    /// <c>ConfigurationAppTests.WorkTheDialogWaitsForIsBoundedByTheServersOwnDeadline</c>,
    /// which held the window's budget against the same constant): the window and its
    /// background work are deleted, and the browser tab makes these calls.</i>
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROL, synthetic, in both directions -- the exact
        // shape the configuration app carried until 2026-09-16, and the shape
        // that replaced it.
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

    /// <summary>Update calls handed <c>CancellationToken.None</c>.</summary>
    /// <param name="lines">The file, as lines.</param>
    /// <returns>The one-based line number and the line, trimmed.</returns>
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
    /// <b>No text file in the tree carries a C0 control byte</b> -- nothing below
    /// <c>0x20</c> but tab, line feed and carriage return.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Added 2026-09-16, after three of them were found in one byte
    /// search.</b> Two were a regex word boundary -- <c>backslash-b</c>, typed
    /// into a file through something that expanded the escape and wrote the
    /// character it means: <c>0x08</c>, backspace. In
    /// <see cref="BrowserIdleTimerTests.TheShippedClockIsTheRealOneAndNothingInTheProductReplacesIt"/>
    /// that turned a scan over every product source file into one that <b>can
    /// never match anything</b> -- the pattern asked for a literal backspace
    /// before <c>Clock</c>, so the arm asserting that no shipped file assigns the
    /// clock seam was passing over a result set nothing could ever enter. The
    /// third was a path in <c>internals/HAZARDS.md</c> prose, where the browsers root
    /// rendered as <c>BrowserAI</c> followed by <c>rowsers</c>.
    /// </para>
    /// <para>
    /// <b>The failure mode is why this is a scan and not a habit: the byte is
    /// invisible.</b> It renders as nothing in every editor, in every diff and in
    /// every review on GitHub. A reader sees the escape they meant to type where
    /// the file holds one character that is not it, which is not a mistake
    /// anybody catches by looking -- and a regex that cannot match is a green test
    /// either way.
    /// </para>
    /// <para>
    /// <b>What counts as text.</b> A file of one of
    /// <see cref="RepositoryLayout.IsLinkBearing"/>'s kinds is always read, NUL
    /// included in what is forbidden -- those are the kinds this repository writes
    /// its prose and its code in, and a NUL in one of them is the same defect
    /// wearing a different byte. Anything else is binary if it holds a NUL in its
    /// first 8,000 bytes, which is git's own heuristic, and is skipped. Both
    /// counts are asserted so that a corpus quietly re-classifying itself as
    /// binary cannot empty this scan.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected 2026-09-24 (previously "and is skipped: today that is
    /// exactly one file, <c>assets\BrowserAI.ico</c>", with the control written as
    /// <c>skipped</c> under a flat 20).</b> The skipped set is every image record
    /// under <c>internals/evidence/</c> and <c>internals/design/</c>, and it passed twenty
    /// the day five research batches were persisted. <b>The control is a
    /// PROPORTION now</b>, which is what it always meant: what it exists to catch
    /// is a classifier that called everything binary, and that shows up as a
    /// ratio and never as a count the corpus can outgrow. Watched red in that
    /// exact shape, with <c>IsBinary</c> forced to <c>true</c>: <c>scanned</c>
    /// goes to zero, and the count control above fires first and names it.
    /// </para>
    /// <para>
    /// <b>Planted red before it was trusted, twice:</b> against the three real
    /// offenders, which it named at <c>internals/HAZARDS.md</c> line 145,
    /// <c>BrowserIdleTimerTests.cs</c> line 978 and <c>SessionToolTests.cs</c>
    /// line 95; and against the synthetic control below, which is written to disk
    /// and not passed as a string so that the reading half is exercised too.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task NoTextFileInTheTreeCarriesAControlByte()
    {
        // The positive control first, so an emptiness that comes from a scan
        // reading nothing is caught before the emptiness is believed. Both
        // directions: the file with the byte is named, the file without it is
        // not, and the message says which byte and where.
        //
        // The escapes are C#'s, so THIS file stays clean: the compiler makes the
        // byte at run time and the scan below reads this file too.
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

        // Not vacuous, in both halves. A prune that reached too far, or a
        // classifier that called everything binary, would satisfy the emptiness
        // above perfectly.
        await Assert.That(scanned).IsGreaterThan(250);
        await Assert.That(skipped * 10).IsLessThan(scanned)
            .Because($"{skipped.ToString(CultureInfo.InvariantCulture)} of "
                + $"{(scanned + skipped).ToString(CultureInfo.InvariantCulture)} files read as binary. "
                + "A tenth is the bound because the thing this catches is a classifier that called "
                + "everything binary, not a repository that holds images");
    }

    /// <summary>
    /// <b>Every hook script is plain ASCII and starts with no byte order mark.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>.claude\settings.json</c> starts the hooks with <c>powershell.exe</c>,
    /// which is Windows PowerShell 5.x. That one reads a script without a byte order
    /// mark as the machine's ANSI code page, so a byte above 0x7F in the text a hook
    /// prints reaches the model as something else, or not at all, while the hook still
    /// exits 0. In a file that is ASCII there is no such byte, and then the mark
    /// changes nothing.
    /// </para>
    /// <para>
    /// <b>Added 2026-12-25, when the mark went.</b> Until that day both headers asked
    /// for a mark and for an ASCII body, and nothing read either. Watched red against
    /// the two files as they stood with their marks, and against the synthetic control.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

    /// <summary>What of a file is not ASCII, the first of it, or nothing.</summary>
    /// <param name="file">The file to read.</param>
    /// <returns>One line naming the byte and where it is, or <see langword="null"/>.</returns>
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

    /// <summary>
    /// Whether a file is binary, and so is not this rule's to read.
    /// </summary>
    /// <remarks>
    /// <b>Git's own heuristic -- a NUL in the first 8,000 bytes -- and only for the
    /// kinds this repository does not write prose in.</b> Deciding it by
    /// extension instead would need a list that goes stale the day a new kind of
    /// asset is committed, and a stale list here fails in the direction that
    /// costs most: a false red on a file nobody typed.
    /// </remarks>
    /// <param name="file">The file.</param>
    /// <returns>Whether to skip it.</returns>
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

    /// <summary>
    /// Every C0 control byte in a file, with where it is and what it probably
    /// was.
    /// </summary>
    /// <remarks>
    /// <b>The message names the escape, because that is the fix.</b> A reader
    /// told only "0x08 at line 978" has to work out what a backspace is doing in
    /// a regex; one who is told it is what a word-boundary escape becomes when
    /// something expands it has the answer already.
    /// </remarks>
    /// <param name="file">The file to read.</param>
    /// <returns>One line per offending byte.</returns>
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

    /// <summary>
    /// <b>What the suite scans is exactly what git says this repository holds</b>
    /// -- no file the walk invented, and none it lost.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>This is the rule every other tree-as-text rule rests on, and it was
    /// a sentence in a remark until 2026-08-24.</b>
    /// <see cref="RepositoryLayout.LinkBearingFiles"/> claimed in its own doc
    /// comment to yield "the same 215 files as <c>git ls-files</c>", verified
    /// once by hand on 2026-08-17. It was <b>false by 520 files</b> while
    /// nothing noticed: the walk prunes <c>.git</c>, <c>.vs</c>, <c>.work</c>,
    /// <c>payload</c>, <c>bin</c>, <c>obj</c> and <c>node_modules</c> and does
    /// <b>not</b> prune <c>.claude</c>, so when agent worktrees appeared under
    /// <c>.claude\worktrees\</c> every scan built on that list read a second
    /// checkout as repository content -- the fragment scan counted <b>2,378</b>
    /// against a real <b>797</b>, and three gate arms went red for a reason no
    /// message named.
    /// </para>
    /// <para>
    /// <b>The fix was to assert the invariant, not to change the corpus.</b>
    /// Pruning <c>.claude</c> was considered and rejected at the maintainer's
    /// decision: <c>.claude\settings.json</c> and <c>.claude\hooks\</c> are
    /// committed, so a prune would silently drop them out of the SPDX check and
    /// the link check to fix a cause that retired with the worktrees. This arm
    /// costs nothing, catches the next stray directory whatever it is called,
    /// and takes no exception list of its own.
    /// </para>
    /// <para>
    /// <b>Both directions, and the two are different defects.</b> A path the
    /// walk has and git does not is ignored-but-present -- a worktree, a cache, a
    /// build output nobody added to the prune list -- and it <i>inflates</i>
    /// every scan. A path git has and the walk does not is a prune that reaches
    /// too far, which is how <c>src\BrowserAI\Artifacts\</c> lost five product
    /// source files to the root's <c>artifacts\</c> rule on case-insensitive
    /// Windows: it <i>hides</i> files, silently, from the SPDX header check and
    /// the link check alike.
    /// </para>
    /// <para>
    /// <b>Skips loudly without git, and that is the whole answer to the export
    /// objection.</b> The suite must run where there is no repository; git here
    /// is an oracle and not a source of truth, so its absence is
    /// <see cref="SuiteCapability.Git"/> reading ABSENT in the coverage block and
    /// this arm reporting <i>skipped</i> -- never <i>passed</i>. A release run
    /// fails instead, because a release whose corpus was never checked has every
    /// tree scan resting on an unverified list.
    /// </para>
    /// <para>
    /// <b>Planted red on 2026-08-24 before it was trusted</b>, with an ignored
    /// directory under <c>.claude\</c> holding one Markdown file: the walk found
    /// it, git did not, and this arm named it. Removing the plant returned the
    /// run to green.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheScannedCorpusIsExactlyWhatGitSaysTheRepositoryHolds()
    {
        await SuiteEnvironment.RequireGitAsync();

        // Through RepositoryLayout.IsLinkBearing on both sides, so the two lists
        // cannot be filtered by two different opinions about what a scanned file
        // is -- and so a new extension joining the walk joins the oracle in the
        // same edit.
        var oracle = (await GitOracle.RepositoryFilesAsync())
            .Where(RepositoryLayout.IsLinkBearing)
            .Select(path => Path.GetFullPath(Path.Combine(RepositoryLayout.Root.FullName, path)))
            // A path in the index whose file is not on disk -- staged, then
            // deleted -- is not something a walk of the disk could ever yield,
            // and it is a different question from this one.
            .Where(File.Exists)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var walked = RepositoryLayout.LinkBearingFiles
            .Select(file => file.FullName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // OrdinalIgnoreCase on both sides. Git records the spelling that was
        // committed and the walk reads the spelling on disk, and on a
        // case-insensitive filesystem a disagreement between those two is a
        // real but entirely different defect -- reporting it here would say
        // "this file is missing AND extra", which is the least useful true
        // sentence available.
        var invented = walked.Except(oracle, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => $"{Path.GetRelativePath(RepositoryLayout.Root.FullName, path)}: the walk scans it and git does not consider it part of the repository, so every tree-as-text rule is being applied to a file that is not ours")
            .ToList();

        var lost = oracle.Except(walked, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => $"{Path.GetRelativePath(RepositoryLayout.Root.FullName, path)}: git considers it part of the repository and the walk prunes it away, so every tree-as-text rule is silently blind to it")
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, invented.Concat(lost))).IsEmpty();

        // Not vacuous: two empty sets agree perfectly, and a git that answered
        // nothing at all would satisfy the comparison above exactly as a healthy
        // one does. This is the same shape of hole the record count in
        // SaturationTests had, asserted here before it can open.
        await Assert.That(walked.Count).IsGreaterThan(200);
        await Assert.That(oracle.Count).IsEqualTo(walked.Count);
    }

    /// <summary>
    /// <b>No running BrowserAI process reads a <c>BROWSERAI_</c> variable</b>: the
    /// installer's hooks read the installer's environment once, and every other start
    /// is handed its settings as arguments.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The one-binary design's settings rule, built 2026-10-08 as step 5 of the
    /// build the maintainer approved that day.</b> Its reason is measured: the
    /// task-started host wrote to the default data root although the installer had
    /// <c>BROWSERAI_ROOT</c> set to scratch, because a process the Task Scheduler starts
    /// never sees its starter's environment (the one-binary measurement, risk 1, in
    /// <c>internals/design/one-binary/README.md</c>). So the install and update hooks read
    /// the installer's environment in one place, <see cref="TheHooksOneRead"/>, and
    /// write what they find into the task's action and every registration as
    /// <c>--data-root</c> and <c>--update-source</c>; nothing else may read one, and
    /// nothing but the hooks may call that read.
    /// </para>
    /// <para>
    /// <b>The names are found, not listed</b>: every <c>const string</c> under
    /// <c>src</c> whose value is a <c>BROWSERAI_</c> literal, and every constant that
    /// aliases one, so a variable added tomorrow is covered the day it is declared.
    /// <b>Watched red 2026-10-08 against the tree as it stood</b>, where it named
    /// <c>LocalAppDataPaths.Overridden</c>, which every start called for its data root,
    /// and <c>UpdateConfiguration.Resolve</c>.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROLS. A scan whose names were never found, or whose
        // pattern stopped matching, reports the tree clean, and that reads exactly
        // like a tree that is.
        await Assert.That(names).Contains("RootVariable").Because("the data root's variable is a constant of LocalAppDataPaths");
        await Assert.That(names).Contains("FeedVariable").Because("the update source's variable is a constant of UpdateConfiguration");
        await Assert.That(names).Contains("AppRootVariable").Because("Program aliases the data root's variable, and an alias is a name too");
        await Assert.That(BrowserAiVariableReads("var root = Environment.GetEnvironmentVariable(LocalAppDataPaths.RootVariable);", names)).IsNotEmpty();
        await Assert.That(BrowserAiVariableReads("var feed = Environment.GetEnvironmentVariable(\n    \"BROWSERAI_" + "UPDATE_FEED\");", names)).IsNotEmpty();
        await Assert.That(BrowserAiVariableReads("var path = Environment.GetEnvironmentVariable(\"PATH\");", names)).IsEmpty();
    }

    /// <summary>The one file the hooks read the installer's environment in.</summary>
    private static readonly string TheHooksOneRead = Path.Combine("src", "BrowserAI.Core", "Registration", "InstallerSettings.cs");

    /// <summary>The one file that may call that read: the hooks' own entry.</summary>
    private static readonly string TheHooksEntry = Path.Combine("src", "BrowserAI.Core", "Registration", "HookRegistration.cs");

    /// <summary>
    /// Every constant under <c>src</c> that names a <c>BROWSERAI_</c> variable, and
    /// every constant that aliases one of those.
    /// </summary>
    /// <returns>The constants' names.</returns>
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

        // An alias of an alias is found on the next pass, until a pass finds nothing new.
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

    /// <summary>Every read of the environment in a piece of code that names one of these variables.</summary>
    /// <param name="code">The code, comments blanked.</param>
    /// <param name="names">The constants that name a <c>BROWSERAI_</c> variable.</param>
    /// <returns>Each such read, as written.</returns>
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

    /// <summary>
    /// <b>Nothing in this tree asks a volume how much room it has.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's decision, 2026-09-17, in his words:</b> <i>"Remove
    /// the free space check. Checking for free space is out of scope and makes
    /// our project more complicated. I do not want to check for that at all."</i>
    /// <c>SessionManager.RequiredFreeBytes</c>, the <c>init</c> refusal it drove
    /// and <c>SessionErrors.InsufficientDisk</c> went with it, and so did the
    /// <c>FreeBytesOn</c> seam that made the refusal reachable from a test.
    /// </para>
    /// <para>
    /// <b>A scan and not a behaviour arm, because the behaviour is now an
    /// absence and an absence has no seam.</b> A volume with no room is not
    /// something a test can arrange -- that is why the refusal was injected
    /// through <c>SessionEnvironment.FreeBytesOn</c> in the first place -- so once
    /// the product stops asking, there is no condition left to provoke. What can
    /// be held is that nobody asks the question again: the check was cheap to
    /// write, reads as prudence, and is exactly the shape that comes back.
    /// </para>
    /// <para>
    /// <b>The whole tree, not just <c>src\</c>.</b> A guard re-introduced in the
    /// suite's own harness would be the same decision taken somewhere a product
    /// scan cannot see, and the rule is that the question is out of scope and
    /// not that one project must not ask it.
    /// <c>DriveInfo.GetDrives</c> is deliberately NOT a needle -- enumerating
    /// mounted volumes is how <c>SessionIndexTests</c> finds a letter nothing is
    /// mounted on, and it says nothing about free space.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-09-17 against the tree as it stood</b>, where it named
    /// <c>src\BrowserAI\Sessions\SessionEnvironment.cs</c> and
    /// <c>tests\BrowserAI.Tests\Harness\RigSessionEnvironment.cs</c>.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROL. A scan whose needles stopped matching reports
        // the tree clean, and that reads identically to the tree BEING clean.
        // Each of the three is a real spelling the deleted code used or could
        // have used: the managed property, its whole-volume sibling, and the
        // Win32 entry point underneath both.
        await Assert.That(FreeSpaceNeedles("var free = new DriveInfo(root).Available" + "FreeSpace;")).IsNotEmpty();
        await Assert.That(FreeSpaceNeedles("var whole = drive.Total" + "FreeSpace;")).IsNotEmpty();
        await Assert.That(FreeSpaceNeedles("[LibraryImport] static partial bool GetDiskFree" + "SpaceExW(...);")).IsNotEmpty();

        // And the other direction, so the rule is about free space and not
        // about the type: enumerating the mounted volumes stays legal, and one
        // real caller does it.
        await Assert.That(FreeSpaceNeedles("var mounted = DriveInfo.GetDrives();")).IsEmpty();
        await Assert.That(RepositoryLayout.SourceAndScriptFiles.Count).IsGreaterThan(100);
    }

    /// <summary>
    /// Every way this tree could ask a volume how much room it has.
    /// </summary>
    /// <remarks>
    /// Composed from halves so that this file does not match its own scan, which
    /// is the same arrangement <see cref="Flag"/> uses one rule above.
    /// </remarks>
    private static readonly string[] FreeSpaceSpellings =
    [
        "Available" + "FreeSpace",
        "Total" + "FreeSpace",
        "GetDiskFree" + "Space",
        "Required" + "FreeBytes",
        "Free" + "BytesOn",
    ];

    /// <param name="code">A file's text, comment-only lines already blanked.</param>
    /// <returns>The free-space spellings it carries, in the order they are declared.</returns>
    private static List<string> FreeSpaceNeedles(string code) =>
        [.. FreeSpaceSpellings.Where(needle => code.Contains(needle, StringComparison.Ordinal))];

    /// <summary>
    /// No maintained prose carries a phrase a person here does not write.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The wording half of a repository directive, and the maintainer asked
    /// for it in as many words:</b> <i>"I want rules so we don't have to do this
    /// ever again."</i> The sweep that preceded it moved <b>4,880</b> occurrences
    /// of one comparison frame across five parallel shards, plus 103 changelog
    /// details that repeated their own headline. This is what stops the next one
    /// arriving.
    /// </para>
    /// <para>
    /// <b>What it reads is COMMENTARY, never code.</b> A <c>.cs</c>, <c>.ps1</c>,
    /// <c>.sh</c> or <c>.js</c> file is lexed for its comments; a project file
    /// for its XML comments; everything else is prose and is read whole. The
    /// lexer is a lexer and not a pattern, because a URL inside a string literal
    /// begins with two slashes: reading those as a comment pulled string content
    /// into the corpus and desynchronised every quotation after it, which is how
    /// this arm's first measurement reported 114 offences that were not there.
    /// </para>
    /// <para>
    /// <b>It reads two corpora, because a rule that read one covered half the
    /// tree.</b> The first is commentary, which is what a maintainer reads. The
    /// second is string literals over <see cref="IsProductVoice"/>, which is what
    /// a user, a model and a compiler read: the instructions string, every tool
    /// and parameter description, every refusal, every log message, the
    /// banned-symbol reasons, and what the release scripts and the hook say when
    /// they stop. <i>Corrected 2026-09-23 (previously "A CONSEQUENCE STATED HERE
    /// SO NOBODY HAS TO FIND IT: the product's own words to a user are OUTSIDE
    /// this scan ... That is the brief this arm was written to, and it is a gap
    /// somebody may want closed"), when the maintainer closed it.</i>
    /// </para>
    /// <para>
    /// <b>The exclusions, each a kind.</b> Text inside straight double quotes is
    /// somebody else's words, and a <c>previously</c> clause is this repository
    /// quoting itself; an inline code span, a doc-comment code element and a
    /// fenced block are code; a blockquote is a quotation; <c>internals/evidence</c>,
    /// <c>third-party</c>, <c>LICENSE</c> and the notices are verbatim captures.
    /// <b>Paragraphs are joined before any of that is applied</b>, because prose
    /// here wraps at 76 columns and a quotation that wraps is still a quotation.
    /// </para>
    /// <para>
    /// <b>Two phrases the maintainer proposed were dropped, and the reason is
    /// that this tree uses them for their plain meaning.</b> The verb for opening
    /// a lock, in a product built around locking, appears sixteen times in that
    /// sense; and the plural noun for the character <c>_</c> appears nine times,
    /// in a repository whose slug rule turns on it. Neither can be told from its
    /// marketing sense by any rule, so neither is in the list. <b>Two more are
    /// narrowed to the discourse marker</b>, the form with the comma, because
    /// <i>a comment that said</i> and <i>a user can additionally enumerate</i>
    /// are both ordinary English.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-09-23</b> against a doctored document, one control per
    /// class, and both directions on every exclusion. <b>The tells are built from
    /// halves</b> so that this file carries none of them to its own scan.
    /// </para>
    /// <para>
    /// <b>And the second corpus was planted red the same day, once per shape it
    /// reads</b>, by doctoring a real sentence in each: a refusal in
    /// <c>SessionErrors</c>, the profile-directory refusal in
    /// <c>InstallRootScope</c>, a <c>Write-Error</c> in <c>New-Release.ps1</c>, a
    /// banner in <c>invoke-release-gate.sh</c>, an <c>&lt;Error Text&gt;</c> in
    /// <c>Sqlite.targets</c>, a thrown message in <c>upstream-snapshots.mjs</c>
    /// and the hook's here-string. <b>Seven of seven were named, and the eighth
    /// plant proved the two corpora do not overlap</b>: a doctored line in
    /// <c>build/BannedSymbols.txt</c> was caught by the pass ABOVE, because a
    /// file with no code in it is all prose to the first reader and is its own
    /// single literal to the second. <b>The <c>.mjs</c> shape was the one that
    /// stayed green</b> until the lexer learned that a script's single quotes and
    /// backticks are strings, which is the silent half of this: a reader that
    /// returns too little stays synchronised and reports a clean tree.
    /// </para>
    /// <para>
    /// ⚠️ <b>A third class since 2026-10-10: the words of the build's own workflow</b>,
    /// <see cref="BuildWorkflow"/>, in both corpora and outside the dated records. A
    /// sweep that day reworded about six hundred of them across 109 files, keeping every
    /// fact, date, number, name of code and quotation. <b>Planted red against the tree
    /// itself</b>: run while ten files still carried them in eleven remarks, it named
    /// all sixteen words there, and seven more that the sweep had missed because a line
    /// break fell inside them. It also flagged one compound of the allowed kind whose two
    /// words sat on two comment lines, which is why a compound may span a comment's line
    /// marker. It went green once the rest were reworded.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ AND A SECOND CORPUS: THE PRODUCT'S OWN VOICE, WHICH IS ITS STRING
        // LITERALS AND NOT ITS COMMENTS. The pass above reads commentary and
        // skips every literal, which left every sentence a user, a model and a
        // maintainer actually read outside the rule -- the instructions string,
        // every tool and parameter description, every refusal, every log
        // message, the banned-symbol reasons, and what the release scripts and
        // the hook say when they stop. Those are read here, through the same
        // lexer inverted.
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

        // The second reader, in both directions: a literal is read where a
        // comment is not, and the other way round.
        await Assert.That(Voiced("X.cs", $"var s = \"a refusal {Frame} a hang\";")).IsNotEmpty();
        await Assert.That(Voiced("X.cs", $"// a comment {Frame} nothing")).IsEmpty();
        await Assert.That(Voiced("X.ps1", $"Write-Error \"it stopped {Frame} carried on\"")).IsNotEmpty();
        await Assert.That(Voiced("X.ps1", $"# a comment {Frame} nothing")).IsEmpty();
        await Assert.That(Voiced("X.targets", $"<Error Text=\"it is absent {Frame} stale\" />")).IsNotEmpty();
        await Assert.That(Voiced("X.targets", $"<!-- a comment {Frame} nothing -->")).IsEmpty();
        await Assert.That(Voiced("X.txt", $"Symbol; error; use the other one {Frame} this")).IsNotEmpty();

        // ⚠️ ONE POSITIVE CONTROL PER CLASS. A reader that stopped finding them
        // would report the tree clean, which is what a clean tree looks like.
        await Assert.That(TellOffences("internals/TESTING.md", $"the suite is a gate {Frame} a suggestion")).IsNotEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"{Lead} the order, because it matters")).IsNotEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"{Marker}, the gate is still the gate")).IsNotEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"the run is {Stock} instantaneous")).IsNotEmpty();

        // And the shapes that are not tells.
        await Assert.That(TellOffences("internals/TESTING.md", "the suite is a gate, not a suggestion")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", "a comment that said the peer wakes a blocked read")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", "a second user can additionally enumerate the root")).IsEmpty();

        // The exclusions, in both directions, over the same reader.
        await Assert.That(TellOffences("internals/TESTING.md", $"the note said \"{Frame}\" and meant it")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"a wrapped quotation \"one half\nand {Frame} the other\" ends here")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"a code span `{Frame}` is a name")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"> a blockquote {Frame} a sentence")).IsEmpty();
        await Assert.That(TellOffences("internals/TESTING.md", $"```\n{Frame}\n```")).IsEmpty();
        await Assert.That(TellOffences("X.cs", $"/// a doc element <c>{Frame}</c> names it")).IsEmpty();

        // Code files are read for their COMMENTS, and a URL in a literal is not one.
        await Assert.That(TellOffences("X.cs", $"// a comment {Frame} nothing")).IsNotEmpty();
        await Assert.That(TellOffences("X.cs", $"var s = \"a literal {Frame} nothing\";")).IsEmpty();
        await Assert.That(TellOffences("X.cs", "var u = \"https://example.invalid/x\"; // fine")).IsEmpty();
        await Assert.That(TellOffences("X.ps1", $"# a comment {Frame} nothing")).IsNotEmpty();
        await Assert.That(TellOffences("X.ps1", $"$x = 'a literal {Frame} nothing'")).IsEmpty();
        await Assert.That(TellOffences("X.csproj", $"<!-- a comment {Frame} nothing -->")).IsNotEmpty();
        await Assert.That(TellOffences("X.csproj", $"<Thing Text=\"an attribute {Frame} nothing\" />")).IsEmpty();

        // The two named allowances, and the same sentence in a file that is not
        // the one named.
        await Assert.That(TellOffences("internals/kb/mcp/sdk.md", QuotedLive[0].Phrase)).IsEmpty();
        await Assert.That(TellOffences("internals/kb/mcp/protocol.md", QuotedLive[0].Phrase)).IsNotEmpty();

        // The one name that is upstream's own: let through as that literal in that file, and
        // refused in any other sentence there, in any other file, and in a comment.
        var (named, literalOfIt, word) = UpstreamNames[0];

        await Assert.That(Voiced(named, $"const string Turned = \"{literalOfIt}\";")).IsEmpty();
        await Assert.That(Voiced(named, $"var s = \"the {word} of browsers\";")).IsNotEmpty();
        await Assert.That(Voiced("src/BrowserAI/Sessions/SessionErrors.cs", $"const string Turned = \"{literalOfIt}\";")).IsNotEmpty();
        await Assert.That(TellOffences(named, $"// the {word} of browsers")).IsNotEmpty();

        // ⚠️ THE BUILD'S OWN WORKFLOW, one control per shape and each built from
        // halves, in commentary and in a literal the product says.
        await Assert.That(TellOffences("internals/HAZARDS.md", $"found by {WorkUnit} SESS on the day")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"the {WorkUnit}'s own run went red")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"read by {Reviewer} T1 on 2026-10-09")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"settled by the {Coordinator} on 2026-10-08")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"measured inside a {Delegate}'s shell")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"a conversation's {DelegateJoined}s share it")).IsNotEmpty();
        await Assert.That(TellOffences("X.cs", $"// found by {WorkUnit} FINAL")).IsNotEmpty();
        await Assert.That(Voiced("X.cs", $"var s = \"found by {WorkUnit} FINAL\";")).IsNotEmpty();

        // And the shapes that are this tree's own terms or ordinary English.
        await Assert.That(TellOffences("internals/HAZARDS.md", $"the update {WorkUnit} defers, the server's {WorkUnit} too, and the delta {WorkUnit} works")).IsEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"the update\n{WorkUnit} wrapped, and the pre-release {WorkUnit} spends")).IsEmpty();
        await Assert.That(TellOffences("X.cs", $"/// it opened the update\n/// {WorkUnit} as well")).IsEmpty();
        await Assert.That(TellOffences("X.cs", $"/// found by the {Reviewer}\n/// T1 reading the code")).IsNotEmpty();
        await Assert.That(TellOffences("X.cs", $"/// settled by the root\n/// session that day")).IsNotEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"a {Reviewer} method reads the record and the {Reviewer} returns")).IsEmpty();
        await Assert.That(TellOffences("internals/HAZARDS.md", $"the maintainer said \"under option d ({WorkUnit} c)\" and meant it")).IsEmpty();

        // A dated record keeps the words it had on its day, and the index beside
        // it is maintained prose like any other.
        await Assert.That(TellOffences("internals/ledger/2026-09-15-release-session.md", $"found by {WorkUnit} SESS")).IsEmpty();
        await Assert.That(TellOffences("internals/reviews/2026-08-18-adversarial-processes.md", $"found by {WorkUnit} SESS")).IsEmpty();
        await Assert.That(TellOffences("internals/ledger/README.md", $"found by {WorkUnit} SESS")).IsNotEmpty();
        await Assert.That(TellOffences("internals/reviews/README.md", $"found by {WorkUnit} SESS")).IsNotEmpty();

        // The second corpus's file list, in both directions: the product speaks
        // and the suite does not.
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

        // Not vacuous over the tree, in either corpus.
        await Assert.That(scanned).IsGreaterThan(300);
        await Assert.That(voices).IsGreaterThan(80);
    }

    /// <summary>
    /// Whether a file's string literals are the product's own voice.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The whole of <c>src/</c>, and outside it by name.</b> Every <c>.cs</c>
    /// under <c>src/</c>, because the instructions string, the tool and parameter
    /// descriptions, every refusal and every log message are spread across it and
    /// a hand-kept list of them would go stale on the first new log event. Its
    /// project files too, because all three carry an <c>&lt;Error Text&gt;</c>
    /// that a build stops on. Then the build and the hook, which also stop in
    /// front of a person, and the two banned-symbol files, whose third field is a
    /// sentence a compiler prints.
    /// </para>
    /// <para>
    /// ⚠️ <b>THE SUITE'S OWN MESSAGES ARE NOT IN IT.</b> A test explaining a
    /// missing capability to whoever is running it is not the product speaking.
    /// The harness carries the frame in about twenty places and they are
    /// deliberately left; widening this predicate is what would take them, and
    /// that is a decision for the maintainer, not a tidy-up.
    /// </para>
    /// <para>
    /// ⚠️ <b>AND NEITHER ARE THE THREE JSON RECORDS.</b>
    /// <c>upstream-review.json</c>, <c>drift-check.json</c> and
    /// <c>tool-verdicts.json</c> carry a reviewer's reasoning and a dated check's
    /// own notes. They are a record of what somebody concluded, not text the
    /// product says, and rewriting one would edit the account. They are excluded
    /// here by carrying no extension this predicate admits.
    /// </para>
    /// </remarks>
    /// <param name="name">The repository-relative path, with forward slashes.</param>
    /// <returns>Whether its literals are this rule's business.</returns>
    private static bool IsProductVoice(string name) =>
        (name.StartsWith("src/", StringComparison.Ordinal)
            && Path.GetExtension(name) is ".cs" or ".csproj" or ".props" or ".targets")
        || name is "src/BrowserAI/BannedSymbols.txt"
            or "build/BannedSymbols.txt"
            or ".claude/hooks/upstream-review-gate.ps1"
        || (name.StartsWith("build/", StringComparison.Ordinal)
            && !name.StartsWith("build/payload/", StringComparison.Ordinal)
            && Path.GetExtension(name) is ".ps1" or ".psm1" or ".sh" or ".mjs" or ".targets");

    /// <summary>Every tell in one file's string literals.</summary>
    /// <param name="name">The repository-relative path, with forward slashes.</param>
    /// <param name="text">Its text.</param>
    /// <returns>One line per offence.</returns>
    private static List<string> Voiced(string name, string text) =>
        [.. Harness.Commentary.LiteralsOf(text, Path.GetExtension(name))
            .SelectMany(literal => TellsIn(name, literal))];

    /// <summary>The comparison frame, in halves so this file does not carry it.</summary>
    private const string Frame = "rather" + " than";

    /// <summary>The imperative lead-in, in halves.</summary>
    private const string Lead = "Note" + " the";

    /// <summary>A discourse marker, in halves.</summary>
    private const string Marker = "That" + " said";

    /// <summary>One stock intensifier, in halves.</summary>
    private const string Stock = "essent" + "ially";

    /// <summary>What Playwright adds to the name of a device turned on its side, in halves.</summary>
    private const string OnItsSide = "land" + "scape";

    /// <summary>The noun a part of a parallel build was called by, in halves.</summary>
    private const string WorkUnit = "la" + "ne";

    /// <summary>The noun a numbered reviewer was called by, in halves.</summary>
    private const string Reviewer = "hel" + "per";

    /// <summary>The session that coordinated a parallel build, in halves.</summary>
    private const string Coordinator = "root" + " session";

    /// <summary>An agent another agent started, hyphenated, in halves.</summary>
    private const string Delegate = "sub" + "-agent";

    /// <summary>The same, in one word, in halves.</summary>
    private const string DelegateJoined = "sub" + "agent";

    /// <summary>
    /// Every phrase this repository does not write, each built from halves.
    /// </summary>
    /// <remarks>
    /// <b>Most of them were already absent when the list was written</b>, which
    /// is deliberate: a rule that starts green costs nothing to keep and fires
    /// the first time somebody reaches for one. The four that were present were
    /// swept in the same change.
    /// </remarks>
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

    /// <summary>
    /// Phrases that are tells only as a discourse marker, so only the form with
    /// the comma is refused.
    /// </summary>
    private static string[] Markers { get; } = ["that" + " said", "addition" + "ally"];

    /// <summary>
    /// Sentences a dated correction quotes verbatim, which cannot move without
    /// making the quotation false.
    /// </summary>
    /// <remarks>
    /// <b>Two, and they are named so that they stay two.</b> The first is quoted
    /// again 281 lines below itself in the same article; the second is quoted by
    /// a correction directly beneath it. A third would be a new decision.
    /// </remarks>
    private static (string File, string Phrase)[] QuotedLive { get; } =
    [
        ("internals/kb/mcp/sdk.md", "an error " + Frame + " a hang"),
        ("tests/BrowserAI.Tests/BrowserIdleTimerTests.cs", "by construction " + Frame + " by timing"),
    ];

    /// <summary>
    /// Words that are an upstream's own name for a thing, each in the one literal that
    /// carries it.
    /// </summary>
    /// <remarks>
    /// <b>One, and it is named so that it stays one.</b> Playwright calls a phone or a
    /// tablet that is turned on its side by the upright one's name and this word, and
    /// BrowserAI hands that name over unchanged, so the product cannot say it another way.
    /// The literal has to be this one whole: the word in any other sentence, in that file
    /// too, is refused. Added 2026-12-28; until then the constant was written in two halves,
    /// which hid it from the scan in place of answering it. A second would be a new decision.
    /// </remarks>
    private static (string File, string Literal, string Word)[] UpstreamNames { get; } =
    [
        ("src/BrowserAI/Runtime/DeviceCatalogue.cs", " " + OnItsSide, OnItsSide),
    ];

    /// <summary>Every tell in one file's commentary.</summary>
    /// <param name="name">The repository-relative path, with forward slashes.</param>
    /// <param name="text">Its text.</param>
    /// <returns>One line per offence.</returns>
    private static List<string> TellOffences(string name, string text) =>
        TellsIn(name, Readable(name, text));

    /// <summary>Every tell in a body that has already been reduced to what a person reads.</summary>
    /// <param name="name">The repository-relative path, with forward slashes.</param>
    /// <param name="body">The readable text, a comment or a literal.</param>
    /// <returns>One line per offence.</returns>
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

        // ⚠️ THE WORDS OF THE BUILD'S OWN WORKFLOW, added 2026-10-10: a record says
        // what happened and when, never which part of a parallel build did it. A
        // dated record keeps the words it had on its day.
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
    /// <param name="name">The file.</param>
    /// <param name="body">Its readable text.</param>
    /// <param name="offence">The offence line.</param>
    /// <returns>Whether it may stay.</returns>
    private static bool IsAllowed(string name, string body, string offence) =>
        QuotedLive.Any(allowed =>
            name == allowed.File
            && body.Contains(allowed.Phrase, StringComparison.OrdinalIgnoreCase)
            && offence.Contains(Frame, StringComparison.OrdinalIgnoreCase))
        || UpstreamNames.Any(named =>
            name == named.File
            && string.Equals(body, named.Literal, StringComparison.Ordinal)
            && offence.Contains(named.Word, StringComparison.Ordinal));

    /// <summary>Where a phrase occurs, optionally only on word boundaries.</summary>
    /// <param name="body">The text.</param>
    /// <param name="phrase">What to look for.</param>
    /// <param name="word">Whether letters may not touch either end.</param>
    /// <returns>Each index.</returns>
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

    /// <summary>Forty characters either side, on one line.</summary>
    /// <param name="body">The text.</param>
    /// <param name="at">Where the offence is.</param>
    /// <returns>The excerpt.</returns>
    private static string Excerpt(string body, int at) =>
        body[Math.Max(0, at - 40)..Math.Min(body.Length, at + 40)].Replace('\n', ' ');

    /// <summary>
    /// The prose a file carries, with code, quotations and captures removed.
    /// </summary>
    /// <param name="name">The repository-relative path, with forward slashes.</param>
    /// <param name="text">Its text.</param>
    /// <returns>What a reader of this repository actually wrote.</returns>
    private static string Readable(string name, string text)
    {
        var suffix = Path.GetExtension(name);
        var body = Harness.Commentary.Of(text, suffix);

        if (IsProse(suffix))
        {
            body = FencedBlock().Replace(body, string.Empty);
            body = string.Join('\n', body.Split('\n').Where(line => !line.TrimStart().StartsWith('>', StringComparison.Ordinal)));
        }

        // Paragraphs wrap at 76 columns here, so a quotation is read whole.
        body = WrappedLine().Replace(body, " ");
        body = CodeSpan().Replace(body, " `` ");
        body = DocElement().Replace(body, " <c/> ");
        body = Quoted().Replace(body, " \"\" ");

        return body;
    }

    /// <summary>Whether a file is read whole because it is prose.</summary>
    /// <param name="suffix">Its extension.</param>
    /// <returns>Whether it is prose.</returns>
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

    /// <summary>An imperative lead-in that adds nothing the sentence does not say.</summary>
    [GeneratedRegex(@"(?<![A-Za-z])Note (that|also|how|the)\b")]
    private static partial Regex ImperativeNote();

    /// <summary>
    /// A word of the build's own workflow: the name a part of a parallel build went by, a
    /// numbered reviewer, the session that coordinated them, or an agent one of them
    /// started.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's directive of 2026-09-23, verbatim, applied to the records on
    /// 2026-10-10:</b> <i>"Ensure there is no trace of AI both in wording and character
    /// use."</i> A hazard row that says which part of a build found it tells a reader
    /// nothing the date and the commit do not, and it is the trace.
    /// </para>
    /// <para>
    /// <b>The first noun is also this tree's own word for a path an update or a release
    /// takes</b>, so it is allowed in exactly those compounds: <c>update lane</c>, a
    /// <c>server's lane</c>, the <c>delta lane</c>, the <c>pre-release lane</c>, a
    /// <c>replay lane</c> and a kb heading's <c>whole lane</c>, a line break between the
    /// two words included. A reviewer's number is a capital after the noun, so an
    /// ordinary helper method stays ordinary English.
    /// </para>
    /// </remarks>
    [GeneratedRegex(@"(?i:(?<!\b(?:update|server's|delta|pre-release|replay|whole)[\s/#*>-]+)\blanes?\b)|\b[Hh]elpers? [A-Z][0-9]*\b|\b[Hh]elpers?[\s/#*>]+[A-Z][0-9]+\b|(?i:\broot[\s/#*>]+session\b)|(?i:\bsub-?agents?\b)")]
    private static partial Regex BuildWorkflow();

    /// <summary>Whether a file is a dated record whose words are the record.</summary>
    /// <remarks>
    /// A ledger snapshot and a review's body: each says what it said on its day, as
    /// <c>AppendOnlyRecordTests</c> holds for the reviews. Each directory's own index is
    /// maintained prose.
    /// </remarks>
    /// <param name="name">The repository-relative path, with forward slashes.</param>
    /// <returns>Whether the workflow's words may stand in it.</returns>
    private static bool IsDatedRecord(string name) =>
        (name.StartsWith("internals/ledger/", StringComparison.Ordinal)
            || name.StartsWith("internals/reviews/", StringComparison.Ordinal))
        && !name.EndsWith("/README.md", StringComparison.Ordinal);

    /// <summary>
    /// No text file in the tree carries a character a person does not type.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The character half of a repository directive.</b> The maintainer,
    /// 2026-09-23, verbatim: <i>"Ensure there is no trace of AI both in wording
    /// and character use."</i> The wording half needs a reader and says so in
    /// <c>AGENTS.md</c>; this is the half a build can hold. Five classes: an em
    /// dash, an en dash, an ellipsis character, a curly quote of either kind and
    /// a non-breaking space.
    /// </para>
    /// <para>
    /// <b>It grew out of a dash-only scan on the same day</b>, after the first
    /// sweep left 722 characters of the other three standing and the maintainer
    /// answered that both halves were in scope. The sweep that answered it moved
    /// <b>12,518</b> characters across <b>435</b> file-passes, and it reached the
    /// sealed records under an explicit grant, quoted where the seal rule lives.
    /// </para>
    /// <para>
    /// <b>The heading rule is the trap and is why this is a mechanism,
    /// not a habit.</b> <see cref="MarkdownAnchor"/> DROPS an em dash and KEEPS
    /// a hyphen, so <c>A</c>, a spaced em dash and <c>B</c> anchor as
    /// <c>a--b</c> while the swept <c>A -- B</c> anchors as <c>a---b</c>. The two
    /// sweeps moved <b>398</b> anchors between them. <i>(Written without the
    /// character, because this file is inside the scan it describes.)</i>
    /// </para>
    /// <para>
    /// <b>The exclusions are verbatim captures whose bytes ARE the record, and
    /// nothing else.</b> <c>internals/evidence/</c> is what a measurement was cut
    /// from, with a digest beside it; <c>third-party/</c> is somebody else's
    /// source; <c>LICENSE</c> and <c>THIRD-PARTY-NOTICES.txt</c> are terms nobody
    /// here may re-spell. <b>A dated record is NOT excluded any more</b> --
    /// <c>internals/reviews/</c>, <c>internals/ledger/</c> and every released
    /// <c>CHANGELOG</c> section are swept, under the grant, and
    /// <see cref="AppendOnlyRecordTests"/> carries it.
    /// </para>
    /// <para>
    /// <b>And five occurrences survive because they exist to contain a
    /// character.</b> Four character literals and one worked example: the list
    /// <c>ChangelogTests.NotTyped</c> refuses in a release body, a probe that
    /// measured what an em dash costs in bytes, a quoted <i>previously</i> clause
    /// in <c>ModelSurfaceTests</c> about that same cost, and the
    /// <c>[Arguments]</c> example in <c>DocumentationLinkTests</c> that pins the
    /// heading rule above. The sixth is a quotation: Chrome titles its windows
    /// with an en dash and <c>internals/kb/windows/detection.md</c> is reporting two
    /// windows it saw. <b>They are named so that they stay named.</b>
    /// </para>
    /// <para>
    /// ⚠️ <b>One thing the sweep cannot do the same way everywhere, learned by
    /// breaking the build:</b> an XML comment may not contain a double hyphen, so
    /// an em dash in a <c>.csproj</c> comment becomes a comma or a single hyphen.
    /// MSBuild refuses the project otherwise, which is a red no test reaches
    /// because nothing compiles.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-09-23</b> against a doctored document.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROL, one per class. A reader that stopped finding
        // them would report the tree clean, which is what a clean tree looks
        // like. The characters are built from their code points, because this
        // file is inside the scan.
        foreach (var character in new[] { EmDash, EnDash, CurlyOpenSingle, CurlyCloseSingle, CurlyOpenDouble, CurlyCloseDouble, Ellipsis, NoBreakSpace })
        {
            await Assert.That(TypedCharacterOffences("internals/TESTING.md", $"a sentence {character} with one in it"))
                .IsNotEmpty()
                .Because($"U+{((int)character).ToString("X4", CultureInfo.InvariantCulture)} is one of the five classes and must be found");
        }

        await Assert.That(TypedCharacterOffences("internals/TESTING.md", "a sentence -- with two hyphens, \"straight quotes\", an apostrophe's and three full stops...")).IsEmpty();

        // The exclusions, which are the CORPUS predicate and not the reader:
        // a verbatim capture is never read at all, which is a different thing
        // from being read and forgiven.
        await Assert.That(IsSwept("internals/evidence/2026-09-23-release-manifest/README.md")).IsFalse();
        await Assert.That(IsSwept("third-party/sqlite/sqlite3.c")).IsFalse();
        await Assert.That(IsSwept("LICENSE")).IsFalse();
        await Assert.That(IsSwept("THIRD-PARTY-NOTICES.txt")).IsFalse();

        // And a dated record is in scope now, which is the change of 2026-09-23.
        await Assert.That(IsSwept("internals/ledger/2026-09-22-release-session.md")).IsTrue();
        await Assert.That(IsSwept("internals/reviews/2026-08-18-adversarial-locking.md")).IsTrue();
        await Assert.That(IsSwept("CHANGELOG.md")).IsTrue();
        await Assert.That(IsSwept("internals/probes/2026-09-14-firstrun/observe.ps1")).IsTrue();

        // The controls that exist to contain a character, in both directions.
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"var c = '{EmDash}';")).IsEmpty();
        await Assert.That(TypedCharacterOffences("internals/probes/a/rig.js", $"const EMDASH = '{EmDash}';")).IsEmpty();
        await Assert.That(TypedCharacterOffences("src/X.cs", $"var c = '{EmDash}';")).IsNotEmpty();

        // ⚠️ AND THE SAME SHAPE INSIDE A COMMENT IS NOT A LITERAL, which is the
        // hole closed on 2026-09-23. All three of these read as a character
        // literal to a reader that looks only at the two adjacent characters.
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"// an elision written '{Ellipsis}' in a comment")).IsNotEmpty();
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"/// a doc comment saying '{EmDash}' is a dash")).IsNotEmpty();
        await Assert.That(TypedCharacterOffences("internals/probes/a/rig.ps1", $"# a shell comment saying '{EnDash}' here")).IsNotEmpty();
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"[Arguments(\"A {EmDash} B\", \"a--b\")] // in code")).IsEmpty();
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"// [Arguments(\"A {EmDash} B\")] commented out")).IsNotEmpty();
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"[Arguments(\"A {EmDash} B\", \"a--b\")]")).IsEmpty();
        await Assert.That(TypedCharacterOffences("tests/X.cs", $"// a comment {EmDash} with one")).IsNotEmpty();
        await Assert.That(TypedCharacterOffences("internals/kb/windows/detection.md", $"titled *Untitled {EnDash} Google Chrome for Testing*, four")).IsEmpty();
        await Assert.That(TypedCharacterOffences("internals/kb/windows/processes.md", $"titled *Untitled {EnDash} Google Chrome for Testing*, four")).IsNotEmpty();

        // Not vacuous over the tree.
        await Assert.That(scanned).IsGreaterThan(300);
    }

    /// <summary>The characters, built from their code points.</summary>
    /// <remarks>
    /// <b>Built, not typed, because this file is inside the scan below.</b>
    /// A rule that states itself with the character it forbids is the shape that
    /// went red twice on the day this was written, and the Write path this
    /// repository is edited through turns a <c>\uXXXX</c> escape into the real
    /// character, so an escape is not a way out either.
    /// </remarks>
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

    /// <summary>What each class is, and what to write instead.</summary>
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

    /// <summary>Whether a file's characters are this repository's to choose.</summary>
    /// <remarks>
    /// The excluded set is verbatim captures whose bytes ARE the record, and
    /// nothing else. A dated record is not one of them: it is swept, under the
    /// grant quoted on <see cref="AppendOnlyRecordTests"/>.
    /// </remarks>
    /// <param name="name">The repository-relative path, with forward slashes.</param>
    /// <returns>Whether the scan reads it.</returns>
    private static bool IsSwept(string name) =>
        !name.StartsWith("internals/evidence/", StringComparison.Ordinal)
        && !name.StartsWith("third-party/", StringComparison.Ordinal)
        && name is not ("LICENSE" or "THIRD-PARTY-NOTICES.txt")

        // Build output the walk reaches but the repository does not hold. The
        // layout prunes TestResults at the ROOT and not below it, and a test
        // host writes one under every test project.
        && !name.Contains("/TestResults/", StringComparison.Ordinal);

    /// <summary>
    /// Every character a person does not type in one file, outside the controls.
    /// </summary>
    /// <remarks>
    /// A pure function over the text, so every exclusion can be exercised in both
    /// directions without writing one of these characters into the tree to see it
    /// caught.
    /// </remarks>
    /// <param name="name">The repository-relative path, with forward slashes.</param>
    /// <param name="text">Its text.</param>
    /// <returns>One line per offence.</returns>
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

    /// <summary>
    /// Whether one occurrence is a control that exists to contain the character.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Three shapes.</b> A character literal in a TEST or in a PROBE RIG is a
    /// control -- the first is what a release body is refused for, the second
    /// measured what the character costs in bytes; in the PRODUCT a literal is
    /// output and is swept. An <c>[Arguments]</c> worked example pins the slug
    /// rule. And a quotation is named in full, because a rule with an unnamed
    /// exception has no exception, it has a hole.
    /// </para>
    /// <para>
    /// ⚠️ <b>THE FIRST TWO ARE CODE SHAPES AND ARE NOW REQUIRED TO BE IN CODE,
    /// asked of <see cref="Harness.Commentary"/> and not of the two adjacent
    /// characters.</b> <i>Corrected 2026-09-23 (previously the character-literal
    /// test read <c>text[at - 1]</c> and <c>text[at + 1]</c> and nothing else).</i>
    /// A comment that happens to quote <c>'x'</c> has that same shape, so an
    /// ordinary sentence was admitted as a C# character literal: it hid three
    /// elisions written with a real ellipsis, in <c>ErrorCatalogueTests</c>,
    /// <c>ProvisioningTests</c> and <c>SessionListTests</c>, and the scan reported
    /// the tree clean for as long as they stood. The lexer is the same one the
    /// prose scan reads with, so there is one answer to <i>is this a comment</i>
    /// and not two.
    /// </para>
    /// </remarks>
    /// <param name="name">The repository-relative path, with forward slashes.</param>
    /// <param name="text">The file's text.</param>
    /// <param name="at">Where the character is.</param>
    /// <returns>Whether it may stay.</returns>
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

        // ⚠️ BOTH SHAPES BELOW ARE CODE, SO BOTH REQUIRE THIS TO BE CODE, and
        // that is asked of the same lexer the prose scan uses, not of the
        // two neighbouring characters. Corrected 2026-09-23: the char-literal
        // test used to read text[at - 1] and text[at + 1] and nothing else, so an
        // ordinary COMMENT saying 'x' was admitted as a C# character literal. It
        // hid three occurrences -- an elision written as a real ellipsis in
        // ErrorCatalogueTests, ProvisioningTests and SessionListTests -- and the
        // scan reported the tree clean for as long as they stood.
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
    /// Text quoted from somewhere else, which stays as its author wrote it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two, and they are named so that they stay two.</b> Chrome titles its
    /// windows with an en dash, and the kb entry is reporting two windows it saw.
    /// Re-spelling the title would make the observation say something that was
    /// not on the screen.
    /// </para>
    /// <para>
    /// <b>The second arrived 2026-09-23 with the fix above, and it is the same
    /// occurrence, admitted for a better reason.</b> <c>ModelSurfaceTests</c>
    /// carries a dated <i>previously</i> clause quoting a comment that was about
    /// what an em dash COSTS IN BYTES, so the character is the subject of the
    /// sentence and re-spelling it would make the quotation false. It used to be
    /// admitted by the character-literal branch, because the quotation puts the
    /// dash between two apostrophes -- which is an accident of punctuation and not
    /// a reason. It is named here instead.
    /// </para>
    /// </remarks>
    private static (string File, string Phrase)[] QuotedVerbatim { get; } =
    [
        ("internals/kb/windows/detection.md", "Untitled " + EnDash + " Google Chrome for Testing"),
        ("tests/BrowserAI.Tests/ModelSurfaceTests.cs", "(2 bytes) and '" + EmDash + "' (3 bytes)"),
    ];

    /// <summary>
    /// Every batch under <c>internals/evidence/</c> is a row in that directory's own
    /// index, and every row is a batch that is there.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>An index is the only way into this subtree, so a batch nobody listed
    /// is a record nobody will find.</b> Nothing builds
    /// <c>internals/evidence/</c> and nothing in the suite reads it, which is exactly
    /// why it needs a scan: a directory that is never opened by a build cannot
    /// go wrong loudly. The table in
    /// <c>internals/evidence/README.md</c> is what a kb entry, a hazard row or a
    /// review points a reader at.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-09-23 against the tree as it stood, and it named
    /// three batches nobody had listed</b> -- <c>2026-09-21-provisioning-1246</c>,
    /// <c>2026-09-21-webmcp</c> and <c>2026-09-23-release-body</c>, the oldest of
    /// them two days old. Each had its own <c>README.md</c> and each was cited
    /// from somewhere else in the tree; the one thing missing was the row that
    /// makes the collection enumerable. That is the shape this arm exists for,
    /// and it is the shape a person reading the same table twice does not see.
    /// </para>
    /// <para>
    /// <b>Only the FIRST cell of a row counts, and that is the discriminator.</b>
    /// The same batch is linked from running prose in the paragraph above the
    /// table, and a scan that counted every link to a <c>README.md</c> would
    /// read that as a row and report a table it has not checked. The pattern is
    /// anchored on a line opening with a table pipe, and the control below
    /// hands it the prose form and requires nothing back.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE POSITIVE CONTROL. A pattern that stopped matching would find no
        // rows, agree with an empty disk and pass -- which is the same shape as
        // both sides being right.
        await Assert.That(listed.Count).IsGreaterThan(15);
        await Assert.That(present.Length).IsGreaterThan(15);

        // ⚠️ BOTH CONTROLS ARE BUILT FROM HALVES, so that no line in this file is
        // a Markdown link DocumentationLinkTests then tries to resolve against
        // this directory -- which is exactly what it reported when they were
        // written whole. Same arrangement that file keeps for its own controls.
        const string Opens = "](";

        var row = "| [`9999-01-01-synthetic`" + Opens + "9999-01-01-synthetic/README.md) | What it is | Cited by |";

        await Assert.That(EvidenceBatchesIn(row)).IsEquivalentTo(["9999-01-01-synthetic"]);

        // And the other direction: the same link in running prose is not a row,
        // which is a thing the index really does carry.
        var prose = "departure is called out in the batch's own README --\n"
            + "[`2026-08-26-post-course-correction`" + Opens + "2026-08-26-post-course-correction/README.md)\n"
            + "is the only one, and it is one byte, twice.";

        await Assert.That(EvidenceBatchesIn(prose)).IsEmpty();
    }

    /// <summary>The batch each table row names, in the order the rows are written.</summary>
    /// <param name="index">The text of <c>internals/evidence/README.md</c>.</param>
    /// <returns>One name per row.</returns>
    private static List<string> EvidenceBatchesIn(string index) =>
        [.. EvidenceIndexRow().Matches(index).Select(row => row.Groups["batch"].Value)];

    /// <summary>A row of the evidence index: a table line whose first cell is a linked batch name.</summary>
    [GeneratedRegex(@"(?m)^\|\s*\[`(?<batch>[^`]+)`\]\(")]
    private static partial Regex EvidenceIndexRow();

    /// <summary>
    /// No comment carries what the script that wrote it left behind: a string
    /// concatenation, or a printf placeholder, standing where a character was
    /// meant to be.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-09-24, after eight of them were found by a reader and none by
    /// a run.</b> Five XML doc paragraphs opened with a triple quote, a plus, the
    /// one-letter name of a patch script's variable, a plus and another triple
    /// quote; three more comments opened with a bare printf placeholder. Each sat
    /// where its siblings in the same commit open with the warning sign, and one
    /// of the five replaced a paragraph that had opened with it, so the script
    /// meant to write that sign and wrote its own source text. The compiler takes
    /// a doc comment as text, and every other scan here passed all eight, because
    /// none of them is a phrase or a character this tree refuses.
    /// </para>
    /// <para>
    /// <b>It reads commentary in code files, and never code.</b>
    /// <see cref="Harness.Commentary"/>, the lexer the prose scan reads with,
    /// tells a comment from a literal, so a test composing a needle from halves, a
    /// shell script calling printf and a format string in the product are all
    /// outside it. Inside a comment, a <c>c</c> or <c>code</c> element and a
    /// backtick span are code quoted in prose and are blanked first, so a comment
    /// may still show the concatenation it is explaining.
    /// </para>
    /// <para>
    /// <b>Two shapes.</b> A quote, a plus, a name, a plus and a quote: a string
    /// closed, something appended and a string reopened, which no sentence does.
    /// And a percent sign followed by one of the printf conversions a script
    /// reaches for, bare or with a parenthesised name, and then by neither a
    /// letter, a digit nor another percent sign -- which is what keeps an
    /// environment variable such as <c>%LocalAppData%</c>, written in comments
    /// across this tree, out of it.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-09-24 against the tree as it stood</b>, before the
    /// eight were restored: it named all eight, both shapes, at their lines, and
    /// one of them was a comment the reader had not listed.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ EACH SHAPE, PLANTED, in each comment syntax the tree writes. A
        // pattern that stopped matching would report the tree clean, which is
        // what a clean tree looks like.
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

        // ⚠️ AND THE LEGITIMATE USES THE TREE CARRIES, verbatim, each from the
        // file named beside it. Every one of them sits next to one of the two
        // shapes, and none of them may be read as residue.
        string[] legitimate =
        [
            // BrowsersManifest.cs: code quoted in a doc element.
            "/// <c>browserDirectoryPrefix.replace(/-/g, \"_\") + \"-\" + revision</c>, read",
            // RevisionPruneTests.cs: the same code, quoted in a backtick span.
            "// as `name.replace(/-/g, \"_\") + \"-\" + revision`, so that a browser whose",
            // LosslessPassthroughTests.cs: a plus that is a character being named.
            "// difference is the test: base64's alphabet includes '+' and '/', which",
            // IAppPaths.cs and a dozen more: an environment variable.
            "/// <c>%LocalAppData%\\BrowserAI.app</c> for the install and",
        ];

        foreach (var line in legitimate)
        {
            await Assert.That(ResidueIn("tests/X.cs", line))
                .IsEmpty()
                .Because($"'{line}' is a legitimate comment the tree carries");
        }

        // internals/probes: an environment variable in bare prose, with no doc element round it.
        await Assert.That(ResidueIn("internals/probes/a/rig.js", "// Nothing here touches %LocalAppData%\\BrowserAI.app.")).IsEmpty();

        // New-Release.ps1: a plus between two placeholders, not between two quotes.
        await Assert.That(ResidueIn("build/X.ps1", "# `<version core>+<sha>` is the shape the SDK produces, in both the `+` and")).IsEmpty();

        // ⚠️ CODE IS NOT COMMENTARY. The gate drivers call printf in code, and a
        // test composes its needles from halves in code; neither is read.
        await Assert.That(ResidueIn("build/X.sh", "forced=\"$(printf %s \"${forced:0:1}\" | tr 'A-Z' 'a-z')${forced:1}\"")).IsEmpty();
        await Assert.That(ResidueIn("tests/X.cs", "var needle = \"\"\" + W + \"\"\";")).IsEmpty();

        // Not vacuous over the tree.
        await Assert.That(scanned).IsGreaterThan(250);
    }

    /// <summary>Whether a file's comments are this rule's to read.</summary>
    /// <param name="suffix">Its extension, with the dot.</param>
    /// <returns>Whether the lexer separates comments from code in it.</returns>
    private static bool IsCode(string suffix) =>
        suffix is ".cs" or ".js" or ".mjs" or ".ps1" or ".psm1" or ".sh"
            or ".csproj" or ".props" or ".targets" or ".slnx" or ".xml" or ".manifest";

    /// <summary>Every piece of script residue in one file's comments, with its line.</summary>
    /// <param name="name">The repository-relative path, with forward slashes.</param>
    /// <param name="text">Its text.</param>
    /// <returns>One line per offence.</returns>
    private static List<string> ResidueIn(string name, string text)
    {
        var offences = new List<string>();

        foreach (var (start, end) in Harness.Commentary.SpansOf(text, Path.GetExtension(name)))
        {
            // Quoted code is blanked to spaces of the same length, so an offset
            // into what is left is still an offset into the file.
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

    /// <summary>The two shapes a script leaves in a comment it wrote.</summary>
    /// <remarks>
    /// The conversion is wrapped in a group of its own so that no closing
    /// bracket in this pattern is followed by an opening parenthesis, which
    /// <see cref="DocumentationLinkTests"/> reads as a Markdown link.
    /// </remarks>
    [GeneratedRegex(@"(?<joined>[""']\s*\+\s*[A-Za-z_][A-Za-z0-9_.]*(?:\([^()\n]*\))?\s*\+\s*[""'])|(?<placeholder>(?<![%\w])%(?:\([A-Za-z_]\w*\))?(?:[sdrif])(?![A-Za-z0-9%]))")]
    private static partial Regex Residue();
}
