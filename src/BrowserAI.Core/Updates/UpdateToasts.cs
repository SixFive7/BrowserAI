// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Updates;

/// <summary>What the failed toast names, which only the process that raises it knows.</summary>
/// <param name="RunningVersion">The version this process is, which a failed update leaves installed.</param>
/// <param name="VelopackLog">Where Velopack's log is.</param>
/// <param name="BrowserAiLog">Where BrowserAI's log is.</param>
internal sealed record UpdateToastFacts(string RunningVersion, string VelopackLog, string BrowserAiLog);

/// <summary>
/// The update toasts, raised through a <see cref="IToastSurface"/>, with the ready toast's countdown
/// written once a second.
/// </summary>
/// <remarks>
/// <para>
/// The countdown ends when Windows answers that the toast is gone, which is what a click or a
/// dismissal leaves, and when the update stops waiting. The ready toast is raised once per version in
/// a process's life. For a version the person already chose to wait for it goes straight into the
/// Notification Centre, with no banner.
/// </para>
/// <para>
/// A toast that Windows refuses is a log record and never an exception to the caller: the background
/// and the start after an update go on either way.
/// </para>
/// </remarks>
internal sealed partial class UpdateToasts : IUpdateToasts, IDisposable
{
    /// <summary>How often the countdown is written: once a second, the unit it counts in.</summary>
    public static TimeSpan Tick { get; } = UpdateBudgets.ToastTick;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IToastSurface _surface;
    private readonly IUpdateHoldsReader? _holds;
    private readonly IUpdateToastMemory _memory;
    private readonly UpdateToastFacts _facts;
    private readonly TimeProvider _clock;
    private readonly Func<TimeZoneInfo> _zone;
    private readonly ILogger _logger;

    private readonly IDisposable? _owned;

    private string? _raisedFor;

    /// <summary>
    /// How often another toast than the ready one was raised, so that a ready toast whose reading took
    /// longer does not take the place of a later one.
    /// </summary>
    private int _others;

    private ITimer? _countdown;

    /// <summary>1 while a second of the countdown is being written, so that seconds do not pile up while Windows does not answer.</summary>
    private int _writing;

    private CountdownTrack _track;
    private uint _sequence;
    private int _disposed;

    /// <summary>The toasts for one process.</summary>
    /// <param name="surface">What shows them.</param>
    /// <param name="holds">What holds the update, read for the ready toast; <see langword="null"/> in a process that raises only the installed and the failed one.</param>
    /// <param name="memory">What the processes leave each other.</param>
    /// <param name="facts">What the failed toast names.</param>
    /// <param name="clock">The clock the countdown runs on.</param>
    /// <param name="zone">Reads the time zone the install time is said in, asked each time the toast is written: a PC can move to another zone while the toast counts down.</param>
    /// <param name="logger">Where refusals are recorded.</param>
    /// <param name="owned">What this disposes with itself: the product's surface, which it made.</param>
    public UpdateToasts(
        IToastSurface surface,
        IUpdateHoldsReader? holds,
        IUpdateToastMemory memory,
        UpdateToastFacts facts,
        TimeProvider clock,
        Func<TimeZoneInfo> zone,
        ILogger logger,
        IDisposable? owned = null)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(logger);

        _surface = surface;
        _holds = holds;
        _memory = memory;
        _facts = facts;
        _clock = clock;
        _zone = zone;
        _logger = logger;
        _owned = owned;
    }

    /// <summary>Whether the ready toast's countdown is running.</summary>
    public bool Counting => Volatile.Read(ref _countdown) is not null;

    /// <inheritdoc />
    public async Task HeldAsync(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        if (_holds is null)
        {
            return;
        }

        int others;

        if (!await EnterAsync().ConfigureAwait(false))
        {
            return;
        }

        try
        {
            if (string.Equals(_raisedFor, version, StringComparison.Ordinal))
            {
                return;
            }

            others = _others;
        }
        finally
        {
            Leave();
        }

        // Read outside the gate: the background answers it under a lock of its own, and may call in here
        // while it holds that one.
        if (await ReadNamedAsync().ConfigureAwait(false) is not { } holds)
        {
            return;
        }

        if (!await EnterAsync().ConfigureAwait(false))
        {
            return;
        }

        try
        {
            // While it was read the update may have begun to install, or have failed. The toast that says so
            // stays.
            if (string.Equals(_raisedFor, version, StringComparison.Ordinal)
                || others != _others
                || holds.State is not UpdateHoldState.Held
                || !string.Equals(holds.Version, version, StringComparison.Ordinal))
            {
                return;
            }

            StopCounting();
            _raisedFor = version;

            var (values, track) = UpdateToastContent.ReadyData(holds, _clock.GetUtcNow(), _zone(), default);
            var waited = string.Equals(await RememberedAsync().ConfigureAwait(false), version, StringComparison.Ordinal);

            _track = track;
            _sequence = 1;

            if (!await RaiseAsync(
                UpdateToastContent.ReadyTag,
                new ToastRequest(UpdateToastContent.Ready(version, holds), values, SuppressPopup: waited, ExpiresOnReboot: true),
                _sequence).ConfigureAwait(false))
            {
                return;
            }

            Volatile.Write(ref _countdown, _clock.CreateTimer(_ => _ = CountAsync(), null, Tick, Tick));

            // A dispose that ran while this raised stopped no countdown, because there was none yet: it stops
            // this one.
            if (Volatile.Read(ref _disposed) is not 0)
            {
                StopCounting();
            }
        }
        finally
        {
            Leave();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// With no banner: the installed toast follows within seconds with one of its own. It is raised at all
    /// because the ready toast would otherwise stay on screen and count down, with buttons for a
    /// background that is ending.
    /// </remarks>
    public async Task InstallingAsync(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        if (!await EnterAsync().ConfigureAwait(false))
        {
            return;
        }

        try
        {
            StopCounting();
            _others++;
            _ = await RaiseAsync(UpdateToastContent.InstallingTag, new ToastRequest(UpdateToastContent.Installing(version), null, SuppressPopup: true, ExpiresOnReboot: true), 0).ConfigureAwait(false);
        }
        finally
        {
            Leave();
        }
    }

    /// <inheritdoc />
    public async Task InstalledAsync(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        if (!await EnterAsync().ConfigureAwait(false))
        {
            return;
        }

        try
        {
            StopCounting();
            _others++;
            var ended = await EndedForAsync(version).ConfigureAwait(false);
            await ForgetAsync().ConfigureAwait(false);
            _ = await RaiseAsync(UpdateToastContent.InstalledTag, new ToastRequest(UpdateToastContent.Installed(version, ended), null, SuppressPopup: false, ExpiresOnReboot: false), 0).ConfigureAwait(false);
        }
        finally
        {
            Leave();
        }
    }

    /// <inheritdoc />
    public async Task FailedAsync(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        if (!await EnterAsync().ConfigureAwait(false))
        {
            return;
        }

        try
        {
            StopCounting();
            _others++;
            await ForgetAsync().ConfigureAwait(false);
            _ = await RaiseAsync(
                UpdateToastContent.FailedTag,
                new ToastRequest(UpdateToastContent.Failed(version, _facts.RunningVersion, _facts.VelopackLog, _facts.BrowserAiLog), null, SuppressPopup: false, ExpiresOnReboot: false),
                0).ConfigureAwait(false);
        }
        finally
        {
            Leave();
        }
    }

    /// <inheritdoc />
    public async Task EndingAsync(string version, IReadOnlyList<RelayReconnect> needs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(needs);

        try
        {
            await _memory.EndedAsync(version, needs).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A record that cannot be written costs the installed toast its reconnect line, never an update.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            UpdateToastsLog.MemoryFailed(_logger, failure);
        }
    }

    /// <summary>
    /// The toasts of this process, raised through Windows under the application id it runs under, or none
    /// when it runs under no id. Another pack, such as the suite's, raises none either: a person at this PC
    /// did not install it.
    /// </summary>
    /// <param name="holds">What holds the update, or <see langword="null"/> in the start after an update.</param>
    /// <param name="paths">Where the data root and the log are.</param>
    /// <param name="logger">Where refusals are recorded.</param>
    /// <returns>The toasts; dispose them when the process ends.</returns>
    public static IUpdateToasts ForThisProcess(IUpdateHoldsReader? holds, IAppPaths paths, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(paths);

        if (ToastInterop.CurrentAppUserModelId() is not { } id || !StandardLocation.IsShipping(InstallLocation.AppId))
        {
            return NoUpdateToasts.Instance;
        }

        var surface = new WindowsToastSurface(id);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var facts = new UpdateToastFacts(BuildVersion.Current, VelopackLogFor(id), Shortened(paths.LogDirectory, local));

        return new UpdateToasts(surface, holds, UpdateToastMemoryFile.In(paths.RootAppDir), facts, TimeProvider.System, LocalZone.Read, logger, owned: surface);
    }

    /// <summary>
    /// Velopack's own log for an application id, as a person types it:
    /// <c>%LocalAppData%\velopack\velopack_&lt;pack id&gt;.log</c>. The pack id is the id without
    /// Velopack's <c>velopack.</c> prefix.
    /// </summary>
    public static string VelopackLogFor(string appUserModelId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appUserModelId);

        const string Prefix = "velopack.";
        var pack = appUserModelId.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? appUserModelId[Prefix.Length..] : appUserModelId;

        return $@"%LocalAppData%\velopack\velopack_{pack}.log";
    }

    /// <summary>A path under the local application data folder, written with <c>%LocalAppData%</c> the way a person types it; any other path unchanged.</summary>
    public static string Shortened(string path, string localAppData)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(localAppData);

        var root = localAppData.TrimEnd('\\') + '\\';

        return localAppData.Length > 0 && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? @"%LocalAppData%\" + path[root.Length..]
            : path;
    }

    /// <summary>
    /// Stops the countdown, and lets go of the surface when this owns it. It does not wait for the gate:
    /// a call already inside it finishes against a surface that may be going.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        StopCounting();
        _owned?.Dispose();
        _gate.Dispose();
    }

    /// <summary>Takes the gate, unless this has been disposed; answers whether it is held.</summary>
    private async Task<bool> EnterAsync()
    {
        if (Volatile.Read(ref _disposed) is not 0)
        {
            return false;
        }

        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        if (Volatile.Read(ref _disposed) is not 0)
        {
            Leave();
            return false;
        }

        return true;
    }

    private void Leave()
    {
        try
        {
            _ = _gate.Release();
        }
        catch (ObjectDisposedException)
        {
            // Disposed while this call was inside the gate: nothing is left to take it.
        }
    }

    private async Task CountAsync()
    {
        if (Interlocked.Exchange(ref _writing, 1) is not 0)
        {
            return;
        }

        try
        {
            await CountOnceAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A timer's callback: a second that failed is a log record, and an exception here would end the process.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            UpdateToastsLog.UpdateThrew(_logger, failure);
        }
        finally
        {
            Volatile.Write(ref _writing, 0);
        }
    }

    private async Task CountOnceAsync()
    {
        string? version;

        if (!await EnterAsync().ConfigureAwait(false))
        {
            return;
        }

        try
        {
            version = _countdown is null ? null : _raisedFor;
        }
        finally
        {
            Leave();
        }

        // Read outside the gate, for the reason HeldAsync gives, and with no conversation named: the
        // countdown shows none, and a toast may count down for hours.
        if (version is null || ReadCountdown() is not { } holds)
        {
            return;
        }

        if (!await EnterAsync().ConfigureAwait(false))
        {
            return;
        }

        try
        {
            if (_countdown is null || !string.Equals(_raisedFor, version, StringComparison.Ordinal))
            {
                return;
            }

            if (holds.State is UpdateHoldState.None || !string.Equals(holds.Version, version, StringComparison.Ordinal))
            {
                // Nothing else will replace this toast, so it goes: it would count down to an update that no longer
                // waits.
                StopCounting();
                await RemoveAsync(UpdateToastContent.ReadyTag).ConfigureAwait(false);
                UpdateToastsLog.NoLongerWaiting(_logger, version);
                return;
            }

            if (holds.State is UpdateHoldState.Installing)
            {
                // The installing toast is on its way from the background.
                StopCounting();
                return;
            }

            var (values, track) = UpdateToastContent.ReadyData(holds, _clock.GetUtcNow(), _zone(), _track);

            _track = track;

            ToastUpdateResult result;

            try
            {
                result = await _surface.UpdateAsync(UpdateToastContent.ReadyTag, UpdateToastContent.Group, values, ++_sequence).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // An update Windows threw on is a log record; the next second tries again.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                UpdateToastsLog.UpdateThrew(_logger, failure);
                return;
            }

            if (result is ToastUpdateResult.NotificationNotFound)
            {
                // The person clicked it or dismissed it, or it expired.
                StopCounting();
                UpdateToastsLog.Gone(_logger, version);
            }
            else if (result is ToastUpdateResult.Failed)
            {
                UpdateToastsLog.UpdateFailed(_logger, _sequence);
            }
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>What holds the update, every conversation named, for the reconnect line; or <see langword="null"/> when it could not be read.</summary>
    private async Task<UpdateHoldSnapshot?> ReadNamedAsync()
    {
        try
        {
            return _holds is null ? null : await _holds.ReadAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A read that failed is a toast not raised, never a background that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            UpdateToastsLog.ReadFailed(_logger, failure);
            return null;
        }
    }

    /// <summary>What holds the update with no conversation named, for a second of the countdown; or <see langword="null"/> when it could not be read.</summary>
    private UpdateHoldSnapshot? ReadCountdown()
    {
        try
        {
            return _holds?.ReadCountdown();
        }
#pragma warning disable CA1031 // A read that failed is one second without an update, never a background that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            UpdateToastsLog.ReadFailed(_logger, failure);
            return null;
        }
    }

    /// <summary>Removes every other update toast, then shows one, and answers whether Windows took it. Called inside the gate.</summary>
    private async Task<bool> RaiseAsync(string tag, ToastRequest toast, uint sequence)
    {
        foreach (var other in UpdateToastContent.Tags.Where(other => !string.Equals(other, tag, StringComparison.Ordinal)))
        {
            await RemoveAsync(other).ConfigureAwait(false);
        }

        try
        {
            await _surface.ShowAsync(tag, UpdateToastContent.Group, toast, sequence).ConfigureAwait(false);
            UpdateToastsLog.Shown(_logger, tag, toast.SuppressPopup);
            return true;
        }
#pragma warning disable CA1031 // A toast Windows refused is a log record, never a background that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            UpdateToastsLog.ShowThrew(_logger, tag, failure);
            return false;
        }
    }

    private async Task RemoveAsync(string tag)
    {
        try
        {
            await _surface.RemoveAsync(tag, UpdateToastContent.Group).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A toast that could not be removed is a log record.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            UpdateToastsLog.RemoveThrew(_logger, tag, failure);
        }
    }

    private async Task<string?> RememberedAsync()
    {
        try
        {
            return await _memory.WaitedForAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A memory that cannot be read means the banner shows.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            UpdateToastsLog.MemoryFailed(_logger, failure);
            return null;
        }
    }

    private async Task<IReadOnlyList<RelayReconnect>?> EndedForAsync(string version)
    {
        try
        {
            return await _memory.EndedForAsync(version).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A record that cannot be read costs the installed toast its reconnect line.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            UpdateToastsLog.MemoryFailed(_logger, failure);
            return null;
        }
    }

    private async Task ForgetAsync()
    {
        try
        {
            await _memory.ForgetAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A memory that cannot be cleared costs one silent ready toast later.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            UpdateToastsLog.MemoryFailed(_logger, failure);
        }
    }

    private void StopCounting() => Interlocked.Exchange(ref _countdown, null)?.Dispose();
}
