// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Xml.Linq;
using BrowserAI.Interop;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// File copies and XML reads with asynchronous I/O. <c>File.Copy</c> and
/// <c>XDocument.Load(string)</c> block a thread, and <c>build/BannedSymbols.txt</c> bans them.
/// </summary>
internal static class TestFiles
{
    /// <summary>The buffer of a copy.</summary>
    private const int CopyBufferBytes = 1024 * 1024;

    /// <summary>The buffer of a read, the framework's own default.</summary>
    private const int ReadBufferBytes = 4096;

    /// <summary>
    /// Copies a file as <c>File.Copy</c> does, with its last-write time and attributes. An
    /// alternate data stream is not copied.
    /// </summary>
    public static async Task CopyAsync(string source, string destination, bool overwrite = false)
    {
        await using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, CopyBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var to = new FileStream(destination, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferBytes, FileOptions.Asynchronous))
        {
            await from.CopyToAsync(to, CopyBufferBytes);
        }

        File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(source));
        File.SetAttributes(destination, File.GetAttributes(source));
    }

    /// <summary>Reads files, keyed by full path without regard to case.</summary>
    public static Task<IReadOnlyDictionary<string, string>> ReadAllTextAsync(IEnumerable<FileInfo> files) =>
        ReadAllTextAsync(files.Select(static file => file.FullName));

    /// <summary>Reads files, keyed by the path as given, without regard to case.</summary>
    public static async Task<IReadOnlyDictionary<string, string>> ReadAllTextAsync(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in paths)
        {
            texts[path] = await File.ReadAllTextAsync(path);
        }

        return texts;
    }

    /// <summary>
    /// Reads a file that another process may have open to write, or may delete meanwhile, as a log is.
    /// </summary>
    public static async Task<string> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, ReadBufferBytes, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);

        return await reader.ReadToEndAsync();
    }

    /// <summary>
    /// Opens a file that is there and shares it with nobody, once no other program has it open. A virus scanner can have
    /// a file open that was just written.
    /// </summary>
    /// <remarks>
    /// A file that this process has open is refused at once. Most tests run BrowserAI in their own process, and the
    /// garbage collector can close a handle that BrowserAI forgot while a test waits. Any other program is waited for
    /// until <see cref="TestDefaults.InProcessHang"/> is over, and then the failure names it.
    /// </remarks>
    /// <param name="path">The file.</param>
    /// <param name="access">What the caller asks for.</param>
    public static async Task<FileStream> OpenAloneAsync(string path, FileAccess access)
    {
        var waited = Stopwatch.StartNew();
        string? holder = null;

        while (true)
        {
            var (opened, refused) = TryOpenAlone(path, access);

            if (opened is not null)
            {
                SayWhoHeld(path, holder, waited.Elapsed);
                return opened;
            }

            holder ??= HoldersOf(path);

            if (waited.Elapsed > TestDefaults.InProcessHang)
            {
                throw new TimeoutException($"'{path}' could not be opened alone. {Patience.RanOut($"'{Path.GetFileName(path)}' held by {holder}", waited.Elapsed, TestDefaults.InProcessHang)}.", refused);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }
    }

    /// <summary>One try: the file, or why another program's hold refused it.</summary>
    private static (FileStream? Opened, Exception? Refused) TryOpenAlone(string path, FileAccess access)
    {
        try
        {
            return (new FileStream(path, FileMode.Open, access, FileShare.None, ReadBufferBytes, FileOptions.Asynchronous), null);
        }
        catch (IOException refused) when (RenameWindow.IsSharingViolation(refused) && FileUsers.Of(path).Contains(Environment.ProcessId))
        {
            throw new IOException($"'{path}' could not be opened alone, because this process has it open", refused);
        }
        catch (Exception refused) when (refused is UnauthorizedAccessException || (refused is IOException sharing && RenameWindow.IsSharingViolation(sharing)))
        {
            return (null, refused);
        }
    }

    /// <summary>Writes down that a file was held, when it was.</summary>
    private static void SayWhoHeld(string path, string? holder, TimeSpan waited)
    {
        if (holder is not null)
        {
            Patience.WaitedFor($"'{Path.GetFileName(path)}' held by {holder}", waited);
        }
    }

    /// <summary>
    /// The programs that have a file open, by their names and process ids, for a sentence about a wait. A name is only
    /// reported here.
    /// </summary>
    public static string HoldersOf(string path) =>
        string.Join(" and ", FileUsers.Of(path)
            .Select(static user => $"{Path.GetFileName(ProcessCommandLine.ImagePathOf(user)) ?? "a program without a name"} (pid {user.ToString(CultureInfo.InvariantCulture)})")
            .DefaultIfEmpty("somebody whom Windows does not name"));

    /// <summary>
    /// Removes a file, once every program that has it open lets it go. It never fails, so that it can stand in a
    /// <c>finally</c> without taking the place of what went wrong before it: a file that stays is only said.
    /// </summary>
    public static async Task RemoveAsync(string path)
    {
        var waited = Stopwatch.StartNew();
        string? holder = null;

        while (TryRemove(path) is { } refused)
        {
            holder ??= HoldersOf(path);

            if (waited.Elapsed > TestDefaults.InProcessHang)
            {
                Patience.Say($"'{path}' was left where it is, held by {holder}: {refused.Message}");
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }

        SayWhoHeld(path, holder, waited.Elapsed);
    }

    /// <summary>One try: nothing when the file is gone, or why it is not.</summary>
    private static Exception? TryRemove(string path)
    {
        try
        {
            File.Delete(path);
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return refused;
        }
    }

    /// <summary>
    /// Waits until no other program has a file open that was just written, for what a test or BrowserAI does with it next
    /// and tries once or for a limited time.
    /// </summary>
    /// <param name="path">The file.</param>
    public static async Task WaitUntilOthersLetGoAsync(string path)
    {
        await using var alone = await OpenAloneAsync(path, FileAccess.Read);
    }

    /// <summary>Loads XML files, keyed by full path without regard to case.</summary>
    public static async Task<IReadOnlyDictionary<string, XDocument>> LoadXmlAsync(IEnumerable<FileInfo> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        var documents = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            documents[file.FullName] = await LoadXmlAsync(file.FullName);
        }

        return documents;
    }

    /// <summary>Loads an XML document.</summary>
    public static async Task<XDocument> LoadXmlAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, ReadBufferBytes, FileOptions.Asynchronous);
        return await XDocument.LoadAsync(stream, LoadOptions.None, CancellationToken.None);
    }
}
