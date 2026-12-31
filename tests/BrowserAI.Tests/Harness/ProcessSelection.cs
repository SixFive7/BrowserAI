// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Finds code that selects a process by its image name. It reads the filter and not the
/// call: <c>Get-Process -Id $pid</c> passes and <c>Get-Process chrome</c> does not.
/// <c>NeverByImageNameTests</c> holds a control in both directions for every shape.
/// </summary>
/// <remarks>
/// The needles are put together at run time, because this file is part of what the scan
/// reads. It reads one line at a time, so the comparison rule applies to every file that
/// enumerates processes, wherever in it the comparison stands. A name built from variables
/// or passed in as a parameter is not seen; the banned-symbol analyzer covers the C# calls.
/// </remarks>
internal static class ProcessSelection
{
    /// <summary>One forbidden shape, and why it selects by name.</summary>
    internal readonly record struct Offence(string Spelling, string Why);

    private const string GetProcess = "Get-" + "Process";
    private const string StopProcess = "Stop-" + "Process";
    private const string KillCommand = "task" + "kill";
    private const string ByName = "GetProcessesBy" + "Name";
    private const string ToolhelpField = "szExe" + "File";
    private const string WmiClass = "Win32_" + "Process";

    /// <summary>How long a regex here may run before it is at fault. It counts the time that its thread stands still too.</summary>
    private static TimeSpan ScanPatience => TestDefaults.InProcessHang;

    /// <summary>
    /// A name compared with an operator that is always a comparison. <c>=</c> is not here:
    /// <c>name = $p.Name</c> in PowerShell only reports a name, which is allowed. PowerShell writes each of its own also with
    /// an <c>i</c> or a <c>c</c> in front, for whether capitals count.
    /// </summary>
    private static readonly Regex ComparedName = new(
        @"(?<![A-Za-z])(Process|Image)?Name\s*(-[ic]?(eq|ne|like|notlike|match|notmatch|in|contains)|==|===|!=)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ScanPatience);

    /// <summary>
    /// The same with the name on the right: <c>'x' -eq $_.ProcessName</c>, and a list that is asked whether it
    /// <c>-contains</c> one. The name has to be a property of something, because a word that ends in "name" stands there often.
    /// </summary>
    private static readonly Regex ComparedWithName = new(
        @"(-[ic]?(eq|ne|like|notlike|match|notmatch|contains|notcontains)|==|===|!=)\s*\(*\s*(\[\w+\]\s*)?\$?[\w:]+(\??\.\w+(\(\))?)*\??\.(Process|Image)?Name\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ScanPatience);

    /// <summary>A name compared inside a query string, where <c>=</c> is a comparison.</summary>
    private static readonly Regex FilteredName = new(
        @"(?<![A-Za-z])(Process|Image)?Name\s*(=|-[ic]?(eq|like|match)|\bLIKE\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ScanPatience);

    /// <summary>
    /// Where a query string begins. <c>WHERE</c> is not a marker, because it also matches
    /// <c>Where-Object</c> and LINQ's <c>.Where(</c>; WQL is known by its <c>FROM</c>.
    /// </summary>
    private static readonly Regex QueryMarker = new(
        @"-Filter\b|-Query\b|FROM\s+Win32_",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ScanPatience);

    /// <summary>A <c>-Name</c> parameter, or PowerShell's alias for it.</summary>
    private static readonly Regex NameParameter = new(
        @"-(Process)?Name\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ScanPatience);

    /// <summary>
    /// Whether the file enumerates processes at all, so that <c>$_.Name -eq</c> over a
    /// directory listing is no offence.
    /// </summary>
    public static bool EnumeratesProcesses(string code)
    {
        ArgumentNullException.ThrowIfNull(code);

        return code.Contains(WmiClass, StringComparison.OrdinalIgnoreCase)
            || code.Contains(GetProcess, StringComparison.OrdinalIgnoreCase)
            || code.Contains(StopProcess, StringComparison.OrdinalIgnoreCase)
            || code.Contains(KillCommand, StringComparison.OrdinalIgnoreCase)
            || code.Contains("Diagnostics." + "Process", StringComparison.OrdinalIgnoreCase)
            || code.Contains("Process." + "GetProcesses", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Every way the code selects a process by its image name. Comment lines are already blanked.</summary>
    public static IReadOnlyList<Offence> OffencesIn(string code)
    {
        ArgumentNullException.ThrowIfNull(code);

        var offences = new List<Offence>();
        var processFile = EnumeratesProcesses(code);

        foreach (var line in code.Split('\n'))
        {
            if (line.Contains(ByName, StringComparison.OrdinalIgnoreCase))
            {
                offences.Add(new Offence(ByName, "enumerates every process on the machine whose image carries a given name"));
            }

            if (line.Contains(ToolhelpField, StringComparison.OrdinalIgnoreCase))
            {
                // Reading the field is the offence: a toolhelp walk learns a name in no other way.
                offences.Add(new Offence(ToolhelpField, "the PROCESSENTRY32 member that carries an image name, and the only way a toolhelp walk can match on one"));
            }

            // taskkill: /IM is by name, /PID is by pid.
            if (line.Contains(KillCommand, StringComparison.OrdinalIgnoreCase))
            {
                if (line.Contains("/im", StringComparison.OrdinalIgnoreCase))
                {
                    offences.Add(new Offence($"{KillCommand} /IM", "kills every process with a given image name, and cannot tell our browser from the user's"));
                }
                else if (!line.Contains("/pid", StringComparison.OrdinalIgnoreCase))
                {
                    // Neither switch is on this line, so what it ends cannot be read. Refused.
                    offences.Add(new Offence(KillCommand, "neither /IM nor /PID is spelled on this line, so what it selects cannot be read"));
                }
            }

            AddCmdletOffences(offences, line, GetProcess, positionalIsAName: true);

            // The positional parameter of Stop-Process is -Id, so only -Name selects by name.
            AddCmdletOffences(offences, line, StopProcess, positionalIsAName: false);

            var marker = QueryMarker.Match(line);

            if (processFile && marker.Success && FilteredName.IsMatch(line[marker.Index..]))
            {
                offences.Add(new Offence($"{WmiClass} ... Name=", "a query filtered on Name picks processes by image name, which is the same rule wearing a different API"));
            }

            if (processFile && (ComparedName.IsMatch(line) || ComparedWithName.IsMatch(line)))
            {
                offences.Add(new Offence("Name" + " -eq", "comparing a process's Name selects it by image name, however the list it came from was built"));
            }
        }

        return offences;
    }

    /// <summary>Reads one cmdlet's arguments on one line.</summary>
    private static void AddCmdletOffences(List<Offence> offences, string line, string cmdlet, bool positionalIsAName)
    {
        var at = line.IndexOf(cmdlet, StringComparison.OrdinalIgnoreCase);

        if (at < 0)
        {
            return;
        }

        var rest = line[(at + cmdlet.Length)..];

        if (NameParameter.IsMatch(rest))
        {
            offences.Add(new Offence($"{cmdlet} -Name", "selects processes by image name rather than by the pid the caller already holds"));
            return;
        }

        if (!positionalIsAName)
        {
            return;
        }

        var argument = rest.TrimStart();

        // No positional argument: it lists everything, and a later filter is read above.
        if (argument.Length is 0 || "|)};,>&".Contains(argument[0], StringComparison.Ordinal))
        {
            return;
        }

        // A switch, already read above.
        if (argument[0] is '-')
        {
            return;
        }

        offences.Add(new Offence($"{cmdlet} <name>", "the first positional parameter is the image name, so this picks processes out of the machine by what they are called"));
    }
}
