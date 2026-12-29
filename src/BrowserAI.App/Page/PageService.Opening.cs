// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;
using Microsoft.AspNetCore.Http;

namespace BrowserAI.App.Page;

/// <summary>The folders that the page opens.</summary>
internal sealed partial class PageService
{
    /// <summary>Opens one of BrowserAI's own folders for a button on the page, and makes it first when it is not there.</summary>
    private async Task<bool> OpenOwnFolderAsync(HttpContext context, string? directory)
    {
        if (directory is { Length: > 0 })
        {
            await MakeSureOfAsync(directory).ConfigureAwait(false);
        }

        return await OpenFolderAsync(context, directory).ConfigureAwait(false);
    }

    /// <summary>
    /// Opens a folder for a button on the page, and answers with a sentence when it did not open, because the
    /// person who clicked sees nothing else. <see langword="null"/> is a name that the page never gave, and is
    /// refused.
    /// </summary>
    private async Task<bool> OpenFolderAsync(HttpContext context, string? directory)
    {
        if (directory is not { Length: > 0 })
        {
            return false;
        }

        if (await _host.OpenFolderAsync(directory).ConfigureAwait(false))
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
        }
        else
        {
            await WriteAsync(context, "text/plain; charset=utf-8", $"Windows did not open the folder {directory}. Check whether it is still there.").ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// Makes a folder of BrowserAI's that is not there. One that is there is not handed to the file-system
    /// thread, which can be busy for longer than the ten seconds after which a folder link gives up.
    /// </summary>
    private static async Task MakeSureOfAsync(string directory)
    {
        if (!Directory.Exists(directory))
        {
            _ = await FileSystemThread.CreateDirectoryAsync(directory).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The folder of a session by the page's name for it, or <see langword="null"/>. A session that is not open
    /// now is found through the last measurement.
    /// </summary>
    private string? SessionFolderOf(string? id)
    {
        lock (_gate)
        {
            return id is null ? null : _snapshot.SessionById(id)?.Directory ?? _folders?.ById(id)?.Directory;
        }
    }

    /// <summary>
    /// Answers a folder link: whether it carries the token of the listener that is up now, and which folder it
    /// opens. A path is never taken from a link, so a link that another page drew opens nothing without the
    /// token, and only BrowserAI's own folders with it.
    /// </summary>
    public async Task<LinkAnswer> LinkAsync(LinkAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        PageGate? gate;

        lock (_gate)
        {
            gate = _current?.Listener.Gate;
        }

        if (gate is null || !gate.IsToken(ask.Token))
        {
            return new LinkAnswer.Refused(
                "This link does not carry the key of the page BrowserAI serves now, so it opens nothing: it comes from a tab of a BrowserAI that has stopped since, or from another page.");
        }

        if (ask.Verb is LinkVerb.OpenFolder)
        {
            if (FolderOf(ask.Folder) is not { Length: > 0 } directory)
            {
                return new LinkAnswer.Refused("This link names no folder of BrowserAI's, so it opens nothing.");
            }

            await MakeSureOfAsync(directory).ConfigureAwait(false);
            return new LinkAnswer.Open(directory);
        }

        return SessionFolderOf(ask.Session) is { } folder
            ? new LinkAnswer.Open(folder)
            : new LinkAnswer.Refused("This link names no session BrowserAI knows of now, so it opens nothing.");
    }

    private string? FolderOf(string? folder) => folder switch
    {
        "install" => _facts.InstallRoot,
        "data" => _facts.DataRoot,
        "logs" => _facts.LogDirectory,
        _ => null,
    };
}
