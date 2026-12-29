// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Relay;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The tool-list records that this test host's relays leave under the shared data root, and
/// their removal at the end of the session.
/// </summary>
/// <remarks>
/// A relay keeps the tool list its client got, in a file named for the client's pid and
/// creation time. For a relay that the suite starts, that client is the test host. The
/// installed BrowserAI keeps the user's own records in the same folder, so each session
/// records its test host, and the gate's snapshot script looks only for records of those.
/// </remarks>
internal static class SuiteToolLists
{
    /// <summary>
    /// The variable that makes a child test host plant a record, and that names the file where it
    /// writes which one it planted and which ones it removed at its end.
    /// </summary>
    private const string PlantVariable = "BROWSERAI_TOOL_LIST_PLANT";

    /// <summary>What stands before each removed file's name in that file.</summary>
    public const string RemovedPrefix = "removed ";

    /// <summary>What a child test host is started with to plant a record.</summary>
    /// <param name="account">The file where it writes what it planted and what it removed.</param>
    /// <remarks>
    /// The record stands where the snapshot of a gate looks, which stops the gate. So only a test that no
    /// quick check runs may ask for it: that one may run beside a gate, and a full run is part of one.
    /// </remarks>
    public static (string Name, string? Value) AskingForARecord(string account)
    {
        SuiteRings.Hold([SuiteRings.Installed], "a tool-list record where a gate looks for them");

        return (PlantVariable, account);
    }

    /// <summary>This test host, as its relays see their client.</summary>
    public static ProcessStamp ThisTestHost { get; } = new(Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess());

    /// <summary>
    /// Where each session records its test host, one file each. It is in this checkout's
    /// <c>.work</c>, where the snapshot script reads it, and outside the scratch root, which the
    /// sweep deletes.
    /// </summary>
    public static string TestHostsDirectory { get; } = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", "test-hosts");

    /// <summary>The folder of the records under the default data root.</summary>
    public static string SharedFolder { get; } = Path.Combine(LocalAppDataPaths.Default, ToolListRecordFile.DirectoryName);

    /// <summary>What the names of a test host's records begin with. Its own file is named the same.</summary>
    public static string KeyOf(ProcessStamp host) =>
        string.Create(CultureInfo.InvariantCulture, $"{host.ProcessId}-{host.CreatedFileTime}");

    /// <summary>The client a record's file name names, or <see langword="null"/>.</summary>
    public static ProcessStamp? ClientOf(string path) => ToolListRecordFile.ClientOf(Path.GetFileName(path));

    /// <summary>Whether a process is known to have gone. One that cannot be read counts as running.</summary>
    public static bool HasGone(ProcessStamp process)
    {
        try
        {
            return !ProcessLiveness.IsAlive(process.ProcessId, process.CreatedFileTime);
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>Writes a record for a client, as a relay leaves one, and returns its path.</summary>
    public static async Task<string> PlantAsync(string dataRoot, ProcessStamp client, string commandLine)
    {
        var record = ToolListRecordFile.PathFor(dataRoot, client, commandLine);

        _ = Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        await File.WriteAllBytesAsync(
            record,
            ToolListRecordFile.Serialised(new ListedToolList(new string('0', 64), "9.9.9-suite-tool-lists", DateTimeOffset.UtcNow)));

        return record;
    }

    /// <summary>
    /// Records this test host, from a session hook, so before any test starts a relay. It removes
    /// the files of test hosts that have gone and left no records. When a test asked for it, it
    /// also plants a record.
    /// </summary>
    public static async Task RecordThisTestHostAsync()
    {
        _ = Directory.CreateDirectory(TestHostsDirectory);

        var records = NamesIn(SharedFolder);

        foreach (var key in NamesIn(TestHostsDirectory))
        {
            if (HostOf(key) is { } host
                && host != ThisTestHost
                && HasGone(host)
                && !records.Exists(name => name.StartsWith(key + "-", StringComparison.Ordinal)))
            {
                try
                {
                    File.Delete(Path.Combine(TestHostsDirectory, key));
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    // It names nothing any more, so the next session can remove it.
                }
            }
        }

        await File.WriteAllTextAsync(
            Path.Combine(TestHostsDirectory, KeyOf(ThisTestHost)),
            string.Create(CultureInfo.InvariantCulture, $"test host {ThisTestHost.ProcessId}, created {ThisTestHost.CreatedFileTime}, session started {DateTimeOffset.UtcNow:O}\n"));

        if (Environment.GetEnvironmentVariable(PlantVariable) is { Length: > 0 } plant)
        {
            var record = await PlantAsync(LocalAppDataPaths.Default, ThisTestHost, "the suite's planted record " + Guid.NewGuid().ToString("N"));

            // On a line of its own: the session's end adds a line for each record it removes.
            await File.WriteAllTextAsync(plant, record + Environment.NewLine);
        }
    }

    /// <summary>
    /// Removes this test host's records from the shared data root and returns the names of those
    /// it could not remove. It writes down what it removed, because any relay also removes the
    /// records of clients that have gone, and a test could not tell the two apart.
    /// </summary>
    public static async Task<IReadOnlyList<string>> RemoveThisTestHostsRecordsAsync()
    {
        var (removed, left) = RemoveTheRecordsOf(LocalAppDataPaths.Default, ThisTestHost);

        if (Environment.GetEnvironmentVariable(PlantVariable) is { Length: > 0 } plant)
        {
            await File.AppendAllLinesAsync(plant, removed.Select(static name => RemovedPrefix + name));
        }

        return left;
    }

    /// <summary>
    /// Removes one client's records under a data root, with any half-written file beside them. It
    /// never throws: what it could not remove is in the answer.
    /// </summary>
    public static (IReadOnlyList<string> Removed, IReadOnlyList<string> Left) RemoveTheRecordsOf(string dataRoot, ProcessStamp client)
    {
        var folder = Path.Combine(dataRoot, ToolListRecordFile.DirectoryName);
        var removed = new List<string>();
        var left = new List<string>();

        foreach (var name in NamesIn(folder).Where(file => ToolListRecordFile.ClientOf(file) == client))
        {
            try
            {
                File.Delete(Path.Combine(folder, name));
                removed.Add(name);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                left.Add(name);
            }
        }

        return (removed, left);
    }

    /// <summary>The names of a folder's files, or none when it cannot be listed.</summary>
    private static List<string> NamesIn(string folder)
    {
        try
        {
            return [.. Directory.GetFiles(folder).Select(static path => Path.GetFileName(path))];
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The test host a file is named for, or <see langword="null"/>.</summary>
    private static ProcessStamp? HostOf(string key)
    {
        var parts = key.Split('-');

        return parts.Length is 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var created)
                ? new ProcessStamp(pid, created)
                : null;
    }
}
