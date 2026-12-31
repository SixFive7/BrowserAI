// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Waits for the done marker of the <c>job-launcher</c> probe, and stops as soon as the launcher
/// itself is gone.
/// </summary>
/// <remarks>
/// <para>
/// When the child it drives does not report in time, the launcher throws and ends, and its job ends
/// everything else. A wait that only looks for the file would then run to its end and report its
/// own time as the bound that failed.
/// </para>
/// <para>
/// The message holds the text of the files the launcher left, because the scratch folder is deleted
/// when the test ends.
/// </para>
/// </remarks>
internal static class LauncherWait
{
    /// <summary>
    /// Waits for the marker, and throws when the launcher ends without writing it or takes too
    /// long.
    /// </summary>
    /// <param name="donePath">The marker, which the launcher writes last.</param>
    /// <param name="patience">How long to wait at most.</param>
    /// <param name="scratch">The folder whose files go into a failure message.</param>
    /// <param name="launcher">The launcher's pid.</param>
    /// <param name="launcherCreated">
    /// Its creation time, because Windows gives pids out again.
    /// </param>
    public static async Task ForDoneAsync(
        string donePath,
        TimeSpan patience,
        string scratch,
        int launcher,
        long launcherCreated)
    {
        var deadline = Stopwatch.StartNew();

        while (true)
        {
            if (File.Exists(donePath))
            {
                Patience.WaitedFor("the done marker of the launcher", deadline.Elapsed);
                return;
            }

            var alive = ProcessIdentity.IsAlive(launcher, launcherCreated);

            // Looked at again after the check that it is alive: a launcher that wrote the marker
            // and then exited has succeeded.
            if (!alive && File.Exists(donePath))
            {
                return;
            }

            if (!alive)
            {
                throw new TimeoutException(
                    $"The launcher (pid {launcher.ToString(System.Globalization.CultureInfo.InvariantCulture)}) exited after {deadline.Elapsed.TotalSeconds:F1} s without writing '{donePath}', so nothing was ever going to write it."
                    + Environment.NewLine + await EvidenceAsync(scratch));
            }

            if (deadline.Elapsed >= patience)
            {
                throw new TimeoutException(
                    $"The launcher never wrote '{donePath}' within {patience.TotalSeconds:F0} s, and it is still running."
                    + Environment.NewLine + await EvidenceAsync(scratch));
            }

            await Task.Delay(100).ConfigureAwait(false);
        }
    }

    /// <summary>The text of every file in the launcher's folder, for a failure message.</summary>
    /// <remarks>
    /// <para>
    /// The files' writers are usually still alive. A reader has to share writing, or Windows
    /// refuses to open a file that somebody has open for writing, which is why
    /// <c>File.ReadAllText</c> does not work here.
    /// </para>
    /// <para>
    /// The length comes from the open file. The one in the folder listing can be out of date while
    /// a writer has the file open.
    /// </para>
    /// </remarks>
    public static async Task<string> EvidenceAsync(string scratch)
    {
        var report = new StringBuilder($"--- what the launcher left in {scratch} ---");

        List<FileInfo> files;

        try
        {
            files =
            [
                .. new DirectoryInfo(scratch)
                    .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                    .OrderBy(file => file.Name, StringComparer.Ordinal),
            ];
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return report.Append(Environment.NewLine).Append("(unreadable: ").Append(failure.Message).Append(')').ToString();
        }

        if (files.Count is 0)
        {
            return report.Append(Environment.NewLine).Append("(the tree holds no files)").ToString();
        }

        foreach (var file in files)
        {
            long length;
            string text;

            try
            {
                await using var stream = new FileStream(
                    file.FullName,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);

                length = stream.Length;

                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

                text = await reader.ReadToEndAsync();
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Without a length, because nothing could measure it.
                _ = report.Append(Environment.NewLine)
                    .Append("--- ").Append(file.Name).Append(" ---")
                    .Append(Environment.NewLine)
                    .Append("(unreadable: ").Append(failure.Message).Append(')');

                continue;
            }

            _ = report.Append(Environment.NewLine)
                .Append("--- ").Append(file.Name).Append(" (").Append(length).Append(" bytes) ---")
                .Append(Environment.NewLine)

                // Cut, because a browser can write megabytes to stderr.
                .Append(text.Length <= 4000 ? text : text[..4000] + "...");
        }

        return report.ToString();
    }
}
