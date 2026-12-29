// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Runtime;

namespace BrowserAI.App.Page;

/// <summary>
/// What the last background's listener had: its port and the name its addresses began with, where they
/// are known, and the last tab number it handed out, or zero.
/// </summary>
internal readonly record struct PageListenerRecall(int? Port, int Tab, string? Name = null);

/// <summary>Where the page's listener keeps its port, its name and its last tab number across restarts of the background.</summary>
/// <remarks>
/// The port, because a browser remembers <i>Always allow</i> for opening BrowserAI per address with its
/// port. The name (<see cref="PageGate.Name"/>), because an address in a tab or in the history has it. The
/// tab number, because a newer tab replaces an older one: numbered from one again, a new tab would be
/// replaced by one that was open before the restart.
/// </remarks>
internal interface IPageListenerMemory
{
    Task<PageListenerRecall> ReadAsync();

    Task WriteAsync(int port, int tab, string name);
}

/// <summary>A memory that lasts as long as the process, for a page with no data root to write to.</summary>
internal sealed class PageListenerMemoryInProcess : IPageListenerMemory
{
    private readonly Lock _gate = new();
    private PageListenerRecall _recall = new(null, 0);

    /// <inheritdoc />
    public Task<PageListenerRecall> ReadAsync()
    {
        lock (_gate)
        {
            return Task.FromResult(_recall);
        }
    }

    /// <inheritdoc />
    public Task WriteAsync(int port, int tab, string name)
    {
        lock (_gate)
        {
            _recall = new PageListenerRecall(port, tab, name);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// The memory as three lines in a file under the data root. The install root will not do, because an
/// update replaces it and the address has to outlive that restart. A file that does not hold what it
/// should counts as nothing remembered.
/// </summary>
internal sealed class PageListenerMemoryFile(string path) : IPageListenerMemory
{
    public const string FileName = "page-listener.txt";

    public static PageListenerMemoryFile In(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        return new PageListenerMemoryFile(Path.Combine(dataRoot, FileName));
    }

    public string Where => path;

    /// <inheritdoc />
    public async Task<PageListenerRecall> ReadAsync()
    {
        string text;

        try
        {
            text = await File.ReadAllTextAsync(path).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return new PageListenerRecall(null, 0);
        }

        int? port = null;
        string? name = null;
        var tab = 0;

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', 2);

            if (parts is ["name", var kept] && PageGate.IsName(kept))
            {
                name = kept;
                continue;
            }

            if (parts.Length is not 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                continue;
            }

            switch (parts[0])
            {
                case "port" when number is > 0 and <= 65535:
                    port = number;
                    break;

                case "tab":
                    tab = number;
                    break;
            }
        }

        return new PageListenerRecall(port, tab, name);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Written beside the file and moved over it, so that a reader never meets half of it. One background
    /// serves a data root at a time, so nobody else uses the temporary name.
    /// </remarks>
    public async Task WriteAsync(int port, int tab, string name)
    {
        var temporary = path + ".partial";

        await File.WriteAllTextAsync(temporary, string.Create(CultureInfo.InvariantCulture, $"port {port}\ntab {tab}\nname {name}\n")).ConfigureAwait(false);
        await FileSystemThread.ReplaceFileAsync(temporary, path).ConfigureAwait(false);
    }
}
