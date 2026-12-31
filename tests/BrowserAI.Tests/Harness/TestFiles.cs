// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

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
    /// garbage collector can close a handle that BrowserAI forgot while a test waits.
    /// </remarks>
    /// <param name="path">The file.</param>
    /// <param name="access">What the caller asks for.</param>
    public static Task<FileStream> OpenAloneAsync(string path, FileAccess access) => RenameWindow.WaitOutWhereNoOwnerIsPossibleAsync(() =>
    {
        try
        {
            return new FileStream(path, FileMode.Open, access, FileShare.None, ReadBufferBytes, FileOptions.Asynchronous);
        }
        catch (IOException refused) when (RenameWindow.IsSharingViolation(refused) && FileUsers.Of(path).Contains(Environment.ProcessId))
        {
            throw new IOException($"'{path}' could not be opened alone, because this process has it open", refused);
        }
    });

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
