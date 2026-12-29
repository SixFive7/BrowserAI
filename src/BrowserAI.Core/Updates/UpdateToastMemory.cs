// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;

namespace BrowserAI.Updates;

/// <summary>
/// What one BrowserAI process leaves for the next about the toasts: a click is served by the
/// activator's process, the background raises the ready toast, and the start after an update raises
/// the installed one.
/// </summary>
internal interface IUpdateToastMemory
{
    /// <summary>The version the person last chose to wait for, or <see langword="null"/>.</summary>
    Task<string?> WaitedForAsync();

    /// <summary>Records that the person chose to wait for a version.</summary>
    Task WaitedAsync(string version);

    /// <summary>
    /// Records what the clients of the relays an update is about to end need, one entry per relay, for
    /// the installed toast.
    /// </summary>
    Task EndedAsync(string version, IReadOnlyList<RelayReconnect> needs);

    /// <summary>What <see cref="EndedAsync"/> recorded for a version, or <see langword="null"/> when it recorded nothing for it.</summary>
    Task<IReadOnlyList<RelayReconnect>?> EndedForAsync(string version);

    /// <summary>Forgets the wait and what the ended relays needed: the update installed or failed.</summary>
    Task ForgetAsync();
}

/// <summary>
/// <see cref="IUpdateToastMemory"/> as two small files in the data root: the version the person chose
/// to wait for, and a version with one word per relay it ended.
/// </summary>
/// <param name="path">The wait's file.</param>
internal sealed class UpdateToastMemoryFile(string path) : IUpdateToastMemory
{
    /// <summary>The wait's file's name in the data root.</summary>
    public const string FileName = "update-toast-wait.txt";

    /// <summary>The name of the file that holds what the ended relays needed, beside the wait's.</summary>
    public const string EndedFileName = "update-toast-reconnects.txt";

    private string EndedPath => Path.Combine(Path.GetDirectoryName(path)!, EndedFileName);

    /// <summary>The memory of one data root.</summary>
    public static UpdateToastMemoryFile In(string dataRoot) => new(Path.Combine(dataRoot, FileName));

    /// <inheritdoc />
    public async Task<string?> WaitedForAsync() =>
        File.Exists(path) && (await File.ReadAllTextAsync(path).ConfigureAwait(false)).Trim() is { Length: > 0 } version ? version : null;

    /// <inheritdoc />
    public async Task WaitedAsync(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        _ = await FileSystemThread.CreateDirectoryAsync(Path.GetDirectoryName(path)!).ConfigureAwait(false);
        await File.WriteAllTextAsync(path, version).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task EndedAsync(string version, IReadOnlyList<RelayReconnect> needs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(needs);

        _ = await FileSystemThread.CreateDirectoryAsync(Path.GetDirectoryName(path)!).ConfigureAwait(false);
        await File.WriteAllTextAsync(EndedPath, version + "\n" + string.Join(',', needs.Select(WordOf))).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RelayReconnect>?> EndedForAsync(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        if (!File.Exists(EndedPath))
        {
            return null;
        }

        var lines = (await File.ReadAllTextAsync(EndedPath).ConfigureAwait(false)).Split('\n');

        if (!string.Equals(lines[0].Trim(), version, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return
        [
            .. (lines.Length > 1 ? lines[1] : string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(NeedOf)
                .OfType<RelayReconnect>(),
        ];
    }

    /// <inheritdoc />
    public Task ForgetAsync() => FileSystemThread.RunAsync(() =>
    {
        FileSystemThread.Here.DeleteFile(path);
        FileSystemThread.Here.DeleteFile(EndedPath);
    });

    private static string WordOf(RelayReconnect need) => need switch
    {
        RelayReconnect.McpReconnect => "mcp",
        RelayReconnect.NewConversation => "new-conversation",
        RelayReconnect.Unknown => "unknown",
        _ => "none",
    };

    private static RelayReconnect? NeedOf(string word) => word switch
    {
        "mcp" => RelayReconnect.McpReconnect,
        "new-conversation" => RelayReconnect.NewConversation,
        "unknown" => RelayReconnect.Unknown,
        "none" => RelayReconnect.None,
        _ => null,
    };
}
