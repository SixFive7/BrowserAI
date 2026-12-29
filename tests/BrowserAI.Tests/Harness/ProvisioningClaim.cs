// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Holds a browsers root's machine-wide provisioning mutex, as another BrowserAI in the
/// middle of an install does. A BrowserAI that cannot take it downloads nothing and waits
/// for the marker the holder writes, so a test that fills the directory itself drives a
/// published binary's provisioning without a download.
/// </summary>
/// <remarks>
/// A named mutex belongs to the thread that took it, and a test that awaits would release it
/// from another thread, so <see cref="MutexHold"/> keeps it on a thread of its own. The
/// caller has to assert <see cref="Held"/>: without the claim BrowserAI downloads a browser.
/// </remarks>
internal sealed class ProvisioningClaim : IAsyncDisposable
{
    /// <summary>Lets the mutex go when a test ends without disposing the claim. The provisioner's own limit.</summary>
    private static readonly TimeSpan Ceiling = TimeSpan.FromMinutes(45);

    private readonly MachineMutex _mutex;
    private readonly MutexHold _hold;
    private readonly CancellationTokenSource _disposing = new();
    private readonly Task _ceiling;
    private int _disposed;

    private ProvisioningClaim(string name, MachineMutex mutex, MutexHold hold)
    {
        MutexName = name;
        _mutex = mutex;
        _hold = hold;
        _ceiling = ReleaseAtTheCeilingAsync();
    }

    /// <summary>The kernel object's name, for a failure message.</summary>
    public string MutexName { get; }

    /// <summary>Whether the mutex was taken.</summary>
    public bool Held => _hold.Held;

    /// <summary>Takes the claim of a BrowserAI that installs this browser into this browsers root.</summary>
    public static async Task<ProvisioningClaim> TakeAsync(string browsersDirectory, string browser)
    {
        var name = BrowserProvisioner.MutexNameFor(browsersDirectory, browser);
        var mutex = MachineMutex.Create(name);

        try
        {
            return new ProvisioningClaim(name, mutex, await mutex.HoldAsync(TestDefaults.ProcessHang));
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    /// <remarks>May be called twice: a test lets the claim go early, and its <c>await using</c> disposes it again.</remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is 1)
        {
            return;
        }

        await _disposing.CancelAsync();
        await _ceiling;
        await _hold.DisposeAsync();
        _mutex.Dispose();
        _disposing.Dispose();
    }

    /// <summary>Lets the mutex go once the limit passes, unless the claim was disposed first.</summary>
    private async Task ReleaseAtTheCeilingAsync()
    {
        try
        {
            await Task.Delay(Ceiling, _disposing.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await _hold.DisposeAsync();
    }
}
