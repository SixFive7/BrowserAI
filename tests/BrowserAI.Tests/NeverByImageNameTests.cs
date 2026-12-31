// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// No file selects a process by its image name, and the analyzer that refuses the call covers every
/// project.
/// </summary>
/// <remarks>
/// <para>
/// Ending processes by name would end the user's own browsers.
/// </para>
/// <para>
/// <c>Microsoft.CodeAnalysis.BannedApiAnalyzers</c> catches the call at its site and is blind to a
/// string: a command line in a script, a WMI query that filters on <c>Name</c>, a toolhelp walk that
/// compares <c>szExeFile</c>. The scan below reads the tree for those.
/// </para>
/// <para>
/// Reading a process's name to report it is allowed. Matching, counting and ending by name are not.
/// </para>
/// </remarks>
internal sealed partial class NeverByImageNameTests
{
    /// <summary>
    /// How the payload script picks a browser out of Playwright's <c>browsers.json</c>. It names no process, and that script
    /// finds the processes it asks about by their path.
    /// </summary>
    private const string BrowserOfPlaywrightsList = "$browsers | Where-Object { $_.name -c";

    /// <summary>Where that list comes from. With another source the same words can pick processes by their name.</summary>
    private const string PlaywrightsList = "$browsers = (Get-Content -LiteralPath $browsersJson -Raw | ConvertFrom-Json).browsers";

    /// <summary>What gives that list a value: an assignment, also one with a scope or that adds, and a loop over something else.</summary>
    [GeneratedRegex(@"\$(\w+:|\{)?browsers\}?\s*([-+*/%?]*=(?!=)|in\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GivesTheListAValue();

    [Test]
    public async Task NoSourceOrScriptFileNamesAProcessToActOnIt()
    {
        var offenders = new List<string>();
        var payload = new FileInfo(RepositoryLayout.Script("Build-Payload.ps1"));

        foreach (var file in RepositoryLayout.SourceAndScriptFiles)
        {
            var text = await RepositoryLayout.ReadCodeAsync(file);

            offenders.AddRange(
                ProcessSelection.OffencesIn(file.FullName.Equals(payload.FullName, StringComparison.OrdinalIgnoreCase) ? WithoutThePicksOfABrowser(text) : text)
                    .Select(offence => $"{Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName)}: '{offence.Spelling}' -- {offence.Why}"));
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // The payload script again, with processes in that list from the start or later on. Composed, as below.
        var script = await RepositoryLayout.ReadCodeAsync(payload);
        var processes = "$browsers = Get-" + "Process";

        foreach (var other in (string[])[script.Replace(PlaywrightsList, processes, StringComparison.Ordinal), script.Replace(PlaywrightsList, $"{PlaywrightsList}\n{processes}", StringComparison.Ordinal)])
        {
            await Assert.That(ProcessSelection.OffencesIn(WithoutThePicksOfABrowser(other)).Count).IsGreaterThan(0);
        }
    }

    /// <summary>The payload script without its picks of a browser, as long as their list comes from Playwright's file and from nowhere else.</summary>
    private static string WithoutThePicksOfABrowser(string script) =>
        script.Split('\n').Where(static line => GivesTheListAValue().IsMatch(line)).Select(static line => line.Trim()).ToList() is [PlaywrightsList]
            ? script.Replace(BrowserOfPlaywrightsList, string.Empty, StringComparison.Ordinal)
            : script;

    /// <summary>
    /// The scan reads the filter and not the API: every selection by name is caught and every selection by
    /// pid passes.
    /// </summary>
    /// <remarks>
    /// The controls hold both directions and the mixed case, because a pid beside a name is still a
    /// selection by name. Each is composed at run time, because this file is in the corpus the scan reads.
    /// </remarks>
    [Test]
    public async Task TheScanReadsTheFilterRatherThanTheApi()
    {
        var get = "Get-" + "Process";
        var stop = "Stop-" + "Process";
        var kill = "task" + "kill";
        var wmi = "Win32_" + "Process";
        var byName = "GetProcessesBy" + "Name";

        // Composed for the same reason: a literal column name in a control would be read by the scan.
        var nm = "Na" + "me";
        var field = "szExe" + "File";

        // Every shape that must be caught.
        string[] violations =
        [
            $"{get} -Name chrome",
            $"{get} -ProcessName chrome",
            $"{get} chrome",
            $"{get} 'chrome'",
            $"{get} $imageName",
            $"{stop} -Name chrome -Force",
            $"{kill} /IM chrome.exe /F",
            $"& {kill} /F /IM $image",
            $"var live = Process.{byName}(\"chrome\");",
            $"Get-CimInstance {wmi} -Filter \"{nm}='chrome.exe'\"",
            $"Get-CimInstance {wmi} -Filter \"{nm} LIKE 'chrome%'\"",
            $"Get-CimInstance {wmi} -Query \"SELECT * FROM {wmi} WHERE {nm} = 'chrome.exe'\"",
            $"$all | Where-Object {{ $_.{nm} -eq 'chrome.exe' }}   # in a file that runs {get}",
            $"if (entry.{field}[0] == 'c') {{ }}",

            // The name on the other side of the comparison.
            $"{get} | Where-Object {{ 'example' -eq $_.Process{nm} }}",
            $"$all | Where-Object {{ $names -contains $_.{nm} }}   # in a file that runs {get}",
            $"$all | Where-Object {{ 'chrome.exe' -eq ([string] $_.{nm}) }}   # in a file that runs {get}",
            $"var live = all.Where(p => \"chrome\" == p.Process{nm}); // beside {wmi}",

            // PowerShell's operators that say whether capitals count, on both sides.
            $"{get} | Where-Object {{ 'example' -ieq $_.Process{nm} }}",
            $"{get} | Where-Object {{ 'example' -ceq $_.Process{nm} }}",
            $"{get} | Where-Object {{ $_.Process{nm} -ieq 'example' }}",
            $"{get} | Where-Object {{ $_.Process{nm} -clike 'ex*' }}",
            $"{get} | Where-Object {{ $names -icontains $_.Process{nm} }}",

            // Neither switch is spelled, so what it selects cannot be read, and that is refused.
            $"{kill} $arguments",
        ];

        foreach (var violation in violations)
        {
            await Assert.That(ProcessSelection.OffencesIn(violation).Count)
                .IsGreaterThan(0)
                .Because($"'{violation}' selects a process by its image name and the scan must say so");
        }

        // Every pid form that must pass.
        string[] permitted =
        [
            $"{get} -Id $pid",
            $"{get} -Id $pid -ErrorAction SilentlyContinue",
            $"$pwshPath = ({get} -Id $PID).Path",
            $"{stop} -Id $pid -Force",
            $"{kill} /F /PID $pid",
            $"Get-CimInstance {wmi} -Filter \"ProcessId = $pid\"",
            $"Get-CimInstance {wmi} -Filter \"ParentProcessId = $pid\"",
            $"Get-CimInstance {wmi} -Filter \"ParentProcessId={{pid}}\"",

            // No filter at all: whatever it narrows on afterwards is read by the rules in its own right.
            $"$all = Get-CimInstance {wmi} -ErrorAction Stop",
            $"{get} | Where-Object {{ $_.Path -and $_.Path.StartsWith($ours) }}",
            $"$procs = {get}",

            // Reading a name to report it observes a process and does not select one.
            $"Get-CimInstance {wmi} | Select-Object ProcessId,ParentProcessId,Name,ExecutablePath",
            $"@{{ pid_ = $p.ProcessId; ppid = $p.ParentProcessId; name = $p.Name }}",

            // A comparison of something else beside a name that is only reported.
            $"{get} | Where-Object {{ $_.Id -eq $wanted }} | ForEach-Object {{ $_.Process{nm} }}",
            $"{get} | Where-Object {{ $_.Id -ieq $wanted }} | ForEach-Object {{ $_.Process{nm} }}",
            $"{get} | Where-Object {{ $wanted -ceq $_.Id }} | ForEach-Object {{ $_.Process{nm} }}",
            $"OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);",
        ];

        foreach (var allowed in permitted)
        {
            await Assert.That(string.Join(" | ", ProcessSelection.OffencesIn(allowed).Select(offence => offence.Spelling)))
                .IsEmpty()
                .Because($"'{allowed}' names a pid the caller already holds and the rule has never forbidden that");
        }

        // The mixed line: the name decides, and the pid beside it does not make that safe.
        string[] mixed =
        [
            $"Get-CimInstance {wmi} -Filter \"ParentProcessId = $pid AND {nm} = 'chrome.exe'\"",
            $"{get} -Id $pid -Name chrome",
            $"{kill} /PID $pid /IM chrome.exe",
        ];

        foreach (var line in mixed)
        {
            await Assert.That(ProcessSelection.OffencesIn(line).Count)
                .IsGreaterThan(0)
                .Because($"'{line}' still decides by image name, and a pid beside it does not make that safe");
        }

        // The same comparison over a directory listing is not a selection of processes.
        var listing = $"$files = Get-ChildItem -LiteralPath $root\n$match = $files | Where-Object {{ $_.{nm} -eq 'payload.json' }}";

        await Assert.That(ProcessSelection.EnumeratesProcesses(listing)).IsFalse();
        await Assert.That(ProcessSelection.OffencesIn(listing).Count).IsEqualTo(0);

        // In a file that enumerates processes it is caught. The gate is on the file and not on the line,
        // because a query can be built on one line and filtered on the next.
        var hunting = $"$all = Get-CimInstance {wmi}\n$match = $all | Where-Object {{ $_.{nm} -eq 'chrome.exe' }}";

        await Assert.That(ProcessSelection.EnumeratesProcesses(hunting)).IsTrue();
        await Assert.That(ProcessSelection.OffencesIn(hunting).Count).IsGreaterThan(0);
    }

    [Test]
    public async Task TheScanReadsMoreThanTheProductsOwnFiles()
    {
        // This fails if the enumeration in RepositoryLayout ever narrows, which would leave every assertion
        // above passing.
        var scanned = RepositoryLayout.SourceAndScriptFiles;

        await Assert.That(scanned.Count).IsGreaterThan(15);
        await Assert.That(scanned.Any(file => file.FullName.Contains($"{Path.DirectorySeparatorChar}src{Path.DirectorySeparatorChar}", StringComparison.Ordinal))).IsTrue();
        await Assert.That(scanned.Any(file => file.FullName.Contains($"{Path.DirectorySeparatorChar}tests{Path.DirectorySeparatorChar}", StringComparison.Ordinal))).IsTrue();
        await Assert.That(scanned.Any(file => file.FullName.Contains($"{Path.DirectorySeparatorChar}build{Path.DirectorySeparatorChar}", StringComparison.Ordinal))).IsTrue();
        await Assert.That(scanned.Any(file => file.Extension is ".ps1")).IsTrue();
    }

    [Test]
    public async Task EveryProjectIsCoveredByTheBannedApiAnalyzer()
    {
        // The analyzer and the shared list are declared in Directory.Build.props, so a project added later is
        // covered. Moved into one .csproj, the other projects would be unguarded with nothing else failing.
        var shared = RepositoryLayout.Script("BannedSymbols.txt");

        await Assert.That(File.Exists(shared)).IsTrue();
        // Composed, because this file is in the corpus the scan reads.
        await Assert.That(await File.ReadAllTextAsync(shared)).Contains("Process.GetProcessesBy" + "Name(System.String)");

        var props = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "Directory.Build.props"));

        await Assert.That(props).Contains("Microsoft.CodeAnalysis.BannedApiAnalyzers");
        await Assert.That(props).Contains(@"build\BannedSymbols.txt");

        // `Remove` on an AdditionalFiles item is the quiet way for a project to drop out.
        var texts = await TestFiles.ReadAllTextAsync(RepositoryLayout.ProjectFiles);

        var opted = RepositoryLayout.ProjectFiles
            .Where(file => texts[file.FullName].Contains("AdditionalFiles Remove", StringComparison.OrdinalIgnoreCase))
            .Select(file => file.Name);

        await Assert.That(string.Join(", ", opted)).IsEmpty();
    }
}
