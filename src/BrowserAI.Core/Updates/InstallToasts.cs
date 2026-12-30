// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Updates;

/// <summary>
/// What a session's open learned about the install, as the background is told it. Each session's
/// browser server is asked for its tool list and held to the list compiled into the binary. A
/// difference refuses the session as a broken install, and through here the person hears of it too.
/// </summary>
internal interface IInstallHealth
{
    /// <summary>A session's browser server listed different tools: the install is broken.</summary>
    /// <param name="difference">The first difference, as the refusal words it.</param>
    /// <returns>The notice, which never faults.</returns>
    Task BrokenAsync(string difference);

    /// <summary>A session's browser server listed the tools this binary was built with. Never faults.</summary>
    Task IntactAsync();
}

/// <summary>
/// The broken install's toast. A tag and a group of its own, because an update toast removes the
/// other update toasts first and would take this one with it.
/// </summary>
internal static class InstallToastContent
{
    /// <summary>The group the broken install's toast carries.</summary>
    public const string Group = "install";

    /// <summary>The broken install's toast's tag.</summary>
    public const string Tag = "install-broken";

    /// <summary>The toast that says BrowserAI needs reinstalling, as XML.</summary>
    public static string Broken() =>
        UpdateToastContent.Toast(
            UpdateToastContent.Arguments(ToastAction.StatusPage, null),
            [
                "BrowserAI needs reinstalling",
                // No word here on how to reinstall: an install that takes its updates from a folder is not
                // reinstalled from the release. The page the button opens says it for both.
                "Part of this install does not match the rest, so no browser session opens. Reinstall BrowserAI the way you installed it; your sessions and their files are kept.",
            ],
            null,
            ("How to reinstall", UpdateToastContent.Arguments(ToastAction.StatusPage, null)),
            ("Dismiss", UpdateToastContent.Arguments(ToastAction.Dismiss, null)));
}

/// <summary>
/// The broken install as the person meets it: one toast per background run, and the difference the
/// page shows for as long as the condition stands.
/// </summary>
/// <remarks>
/// A later session whose browser server lists the right tools ends the condition, and the toast goes,
/// also one that an earlier run left in the Notification Centre.
/// Nothing here throws into its caller, which is a session's open.
/// </remarks>
internal sealed partial class BrokenInstallNotice : IInstallHealth, IDisposable
{
    private readonly Lock _gate = new();
    private readonly IToastSurface? _surface;
    private readonly ILogger _logger;
    private readonly IDisposable? _owned;

    private string? _difference;
    private bool _raised;

    /// <summary>Whether the toast may be there: from an earlier run until this one has removed it, or from this one.</summary>
    private bool _mayStand = true;

    /// <summary>The notice for one background run.</summary>
    /// <param name="surface">What shows the toast, or <see langword="null"/> in a process that runs under no application id and raises none.</param>
    /// <param name="logger">Where a toast Windows refuses is recorded.</param>
    /// <param name="owned">What this disposes with itself: the surface, when the background made it for this.</param>
    public BrokenInstallNotice(IToastSurface? surface, ILogger logger, IDisposable? owned = null)
    {
        ArgumentNullException.ThrowIfNull(logger);

        _surface = surface;
        _logger = logger;
        _owned = owned;
    }

    /// <summary>Called whenever the condition starts, changes or ends, so that the page can tell every open tab.</summary>
    public Action? Changed { get; set; }

    /// <summary>The first difference the latest refused session met, or <see langword="null"/> while the install is not known to be broken.</summary>
    public string? Difference
    {
        get
        {
            lock (_gate)
            {
                return _difference;
            }
        }
    }

    /// <inheritdoc />
    public async Task BrokenAsync(string difference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(difference);

        bool raise;

        lock (_gate)
        {
            _difference = difference;
            raise = !_raised;
            _raised = true;
            _mayStand |= raise;
        }

        if (raise && _surface is { } surface)
        {
            try
            {
                await surface.ShowAsync(InstallToastContent.Tag, InstallToastContent.Group, new ToastRequest(InstallToastContent.Broken(), null, SuppressPopup: false, ExpiresOnReboot: false), 0).ConfigureAwait(false);

                InstallToastsLog.Shown(_logger, difference);
            }
#pragma warning disable CA1031 // A toast Windows refused is a log record; the session's refusal goes out either way.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                InstallToastsLog.ShowThrew(_logger, failure);
            }

            // A healthy session can end the condition before Windows has the toast, and its removal then found none.
            if (Difference is null)
            {
                await RemoveAsync(surface).ConfigureAwait(false);
            }
        }

        Tell();
    }

    /// <inheritdoc />
    public async Task IntactAsync()
    {
        bool remove;
        bool ended;

        lock (_gate)
        {
            ended = _difference is not null;
            _difference = null;
            remove = _mayStand;
            _mayStand = false;
        }

        var removed = remove && _surface is { } surface ? RemoveAsync(surface) : Task.CompletedTask;

        // Without a condition of this run no session waits for Windows.
        if (ended)
        {
            await removed.ConfigureAwait(false);
            Tell();
        }
    }

    private async Task RemoveAsync(IToastSurface surface)
    {
        try
        {
            await surface.RemoveAsync(InstallToastContent.Tag, InstallToastContent.Group).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A toast that could not be removed is a log record.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            InstallToastsLog.RemoveThrew(_logger, failure);

            // It may still be there, so the next healthy session asks again.
            lock (_gate)
            {
                _mayStand = true;
            }
        }
    }

    /// <summary>Lets go of the surface when this owns it.</summary>
    public void Dispose() => _owned?.Dispose();

    private void Tell()
    {
        try
        {
            Changed?.Invoke();
        }
#pragma warning disable CA1031 // A page that could not be told is a log record; the condition is kept all the same.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            InstallToastsLog.TellThrew(_logger, failure);
        }
    }

    private static partial class InstallToastsLog
    {
        [LoggerMessage(EventId = 7201, Level = LogLevel.Warning, Message = "This install is broken ({Difference}), and the toast that says BrowserAI needs reinstalling was shown.")]
        public static partial void Shown(ILogger logger, string difference);

        [LoggerMessage(EventId = 7202, Level = LogLevel.Warning, Message = "Windows did not show the toast that says BrowserAI needs reinstalling.")]
        public static partial void ShowThrew(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7203, Level = LogLevel.Warning, Message = "Windows did not remove the toast that says BrowserAI needs reinstalling.")]
        public static partial void RemoveThrew(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7204, Level = LogLevel.Warning, Message = "BrowserAI's page could not be told that the install's state changed.")]
        public static partial void TellThrew(ILogger logger, Exception failure);
    }
}
