// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>
/// The background's one place that makes the clients' entries follow BrowserAI's settings: once
/// after every start, and each time a person changes a setting on the page.
/// </summary>
/// <remarks>
/// <para>
/// <b>One pass at a time</b>, through one gate, so that a start's pass and a change on the page,
/// or two changes, never run RegisterAI at once; a pass reads every client afresh, so the last
/// one follows the last setting. Two backgrounds never both follow: the second start of one
/// install and data root is refused at the pipe before it serves anything.
/// </para>
/// <para>
/// <b>A start is never held up</b>: the background asks for the start's pass after it serves,
/// and it runs on the thread pool while the background goes on.
/// </para>
/// <para>
/// <b>A stop ends no run of RegisterAI.</b> It keeps the next pass and the next run from
/// starting and waits for the run under way, which RegisterAI's own budget bounds
/// (<see cref="RegistrationBudget.Unbounded"/>): RegisterAI ended inside a client's start
/// leaves that client suspended (the hazard index).
/// </para>
/// </remarks>
internal sealed class SettingsFollower : IAsyncDisposable
{
    /// <summary>What a pass or a change concludes when the background is stopping.</summary>
    private const string StoppingSentence = "BrowserAI is stopping, so nothing was set up or removed.";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _lock = new();
    private readonly string? _imagePath;
    private readonly IRegisterAi _tool;
    private readonly string _dataRoot;
    private readonly string? _packId;
    private readonly string _version;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private int _disposed;
    private int _waiting;

    /// <summary>The follower for one background.</summary>
    /// <param name="imagePath">The running image.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="dataRoot">The data root, where the settings and the record are.</param>
    /// <param name="packId">The pack id.</param>
    /// <param name="version">This BrowserAI's version.</param>
    /// <param name="logger">Where each pass reports.</param>
    /// <param name="clock">The clock, or <see langword="null"/> for the system's.</param>
    public SettingsFollower(string? imagePath, IRegisterAi tool, string dataRoot, string? packId, string version, ILogger logger, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(logger);

        _imagePath = imagePath;
        _tool = tool;
        _dataRoot = dataRoot;
        _packId = packId;
        _version = version;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Raised after each pass, from the thread that ran it.</summary>
    public event Action? Changed;

    /// <summary>What the last pass concluded, or <see langword="null"/> before the first.</summary>
    public FollowOutcome? Last
    {
        get
        {
            lock (_lock)
            {
                return field;
            }
        }

        private set
        {
            lock (_lock)
            {
                field = value;
            }
        }
    }

    /// <summary>How many passes and changes wait now for the one under way.</summary>
    /// <remarks>Read by the suite, which holds that a change made while a pass runs waits for it.</remarks>
    internal int Waiting => Volatile.Read(ref _waiting);

    /// <summary>The settings file this follower reads.</summary>
    public RegistrationSettingsFile Settings => RegistrationSettingsFile.In(_dataRoot);

    /// <summary>Asks for a start's pass and returns at once.</summary>
    /// <returns>The pass, for a caller that wants to wait for it; it never throws.</returns>
    public Task<FollowOutcome> FollowAfterStartingAsync() => Task.Run(() => FollowAsync(RegistrationIntent.Start));

    /// <summary>Runs one pass, after any under way.</summary>
    /// <param name="intent">What asks for it.</param>
    /// <returns>What it concluded. Never throws.</returns>
    public async Task<FollowOutcome> FollowAsync(RegistrationIntent intent)
    {
        if (!await EnterAsync().ConfigureAwait(false))
        {
            return Stopped(intent);
        }

        try
        {
            return Publish(await SettingsRegistration.FollowAsync(intent, _imagePath, _tool, _dataRoot, _packId, _version, _logger, _clock, _stopping.Token).ConfigureAwait(false));
        }
        finally
        {
            _ = _gate.Release();
        }
    }

    /// <summary>Changes the settings, writes them when they changed, and makes the entries follow.</summary>
    /// <param name="change">What the person changed.</param>
    /// <returns>What the pass concluded. Never throws.</returns>
    /// <remarks>
    /// <b>Through the same gate</b>, so that the settings a pass reads are the last a person set.
    /// Settings that cannot be read are not written over: the person is told, and nothing changes.
    /// </remarks>
    public async Task<FollowOutcome> ChangeAsync(Func<RegistrationSettings, RegistrationSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        if (!await EnterAsync().ConfigureAwait(false))
        {
            return Stopped(RegistrationIntent.Settings);
        }

        try
        {
            var file = Settings;
            var reading = await file.ReadAsync().ConfigureAwait(false);

            if (reading.Settings is not { } current)
            {
                var why = reading.Unreadable ?? "BrowserAI's settings could not be read.";

                RegistrationLog.SettingsUnreadable(_logger, RegistrationIntent.Settings, why);
                return Publish(new FollowOutcome(RegistrationIntent.Settings, _clock.GetLocalNow(), why, [], Wrote: false));
            }

            var next = change(current);

            if (!next.Equals(current))
            {
                await file.WriteAsync(next).ConfigureAwait(false);
            }

            return Publish(await SettingsRegistration.FollowAsync(RegistrationIntent.Settings, _imagePath, _tool, _dataRoot, _packId, _version, _logger, _clock, _stopping.Token).ConfigureAwait(false));
        }
#pragma warning disable CA1031 // A change on the page is a sentence on the page, never an exception into the handler.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.PassFailed(_logger, failure);
            return Publish(new FollowOutcome(RegistrationIntent.Settings, _clock.GetLocalNow(), $"The settings could not be changed: {failure.Message}", [], Wrote: false));
        }
        finally
        {
            _ = _gate.Release();
        }
    }

    /// <summary>
    /// Runs one change a person asked for on the page, through the gate every pass takes: the
    /// settings change first, when they do, and the change is handed them as they are after it.
    /// </summary>
    /// <typeparam name="T">What the change concludes.</typeparam>
    /// <param name="change">How the settings change first, or <see langword="null"/> to leave them as they are.</param>
    /// <param name="run">The change itself, handed the settings it follows.</param>
    /// <param name="refused">What the change concludes when it cannot run, handed why: BrowserAI is stopping, or its settings cannot be read.</param>
    /// <returns>What the change concluded. Never throws.</returns>
    /// <remarks>
    /// <b>A set-up on the page turns its app's switch on</b>, so that no start takes away what a
    /// person just set up, and every register on the page carries the approval the settings say.
    /// </remarks>
    public async Task<T> RunAsync<T>(Func<RegistrationSettings, RegistrationSettings>? change, Func<RegistrationSettings, Task<T>> run, Func<string, T> refused)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(refused);

        if (!await EnterAsync().ConfigureAwait(false))
        {
            return refused(StoppingSentence);
        }

        var wrote = false;

        try
        {
            var file = Settings;
            var reading = await file.ReadAsync().ConfigureAwait(false);

            if (reading.Settings is not { } current)
            {
                var why = reading.Unreadable ?? "BrowserAI's settings could not be read.";

                RegistrationLog.SettingsUnreadable(_logger, RegistrationIntent.Settings, why);
                return refused(why);
            }

            var next = change?.Invoke(current) ?? current;

            if (!next.Equals(current))
            {
                await file.WriteAsync(next).ConfigureAwait(false);
                wrote = true;
            }

            return await run(next).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A change on the page is a sentence on the page, never an exception into the handler.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.PassFailed(_logger, failure);
            return refused($"The change could not be made: {failure.Message}");
        }
        finally
        {
            _ = _gate.Release();

            if (wrote)
            {
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Keeps every pass and run from starting, and waits for the run under way.</summary>
    /// <returns>When nothing of this follower runs.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);

        // The pass under way, if any, finishes the run it is in and starts no other.
        await _gate.WaitAsync().ConfigureAwait(false);

        _gate.Dispose();
        _stopping.Dispose();
    }

    /// <summary>Takes the gate, unless the follower is stopping.</summary>
    private async Task<bool> EnterAsync()
    {
        if (Volatile.Read(ref _disposed) is not 0)
        {
            return false;
        }

        try
        {
            var entering = _gate.WaitAsync(_stopping.Token);

            if (entering.IsCompleted)
            {
                await entering.ConfigureAwait(false);
            }
            else
            {
                _ = Interlocked.Increment(ref _waiting);

                try
                {
                    await entering.ConfigureAwait(false);
                }
                finally
                {
                    _ = Interlocked.Decrement(ref _waiting);
                }
            }
        }
        catch (Exception failure) when (failure is OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }

        if (_stopping.IsCancellationRequested)
        {
            _ = _gate.Release();
            return false;
        }

        return true;
    }

    private FollowOutcome Stopped(RegistrationIntent intent) =>
        new(intent, _clock.GetLocalNow(), StoppingSentence, [], Wrote: false);

    private FollowOutcome Publish(FollowOutcome outcome)
    {
        Last = outcome;
        Changed?.Invoke();
        return outcome;
    }
}
