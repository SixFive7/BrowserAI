// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Updates;

namespace BrowserAI.App.Page;

/// <summary>The update page's install button, and what the page says about the install it started.</summary>
/// <param name="holds">The background's update core.</param>
/// <param name="clock">The page's clock.</param>
/// <param name="push">Sends every tab a new state.</param>
internal sealed class InstallButton(IUpdateHolds holds, TimeProvider clock, Action push)
{
    private readonly Lock _gate = new();
    private bool _installing;
    private PageNote? _note;

    /// <summary>What the update page says about the install that runs or was refused, or <see langword="null"/>.</summary>
    public PageNote? Note
    {
        get
        {
            lock (_gate)
            {
                return _note;
            }
        }
    }

    /// <summary>
    /// Takes the sentence about a refused install away. It does not say when that was, and it could stand there for
    /// weeks. An install that still runs keeps its sentence.
    /// </summary>
    public void LetGoOfTheNote()
    {
        lock (_gate)
        {
            _note = _installing ? _note : null;
        }
    }

    /// <summary>Installs the version that the page showed.</summary>
    public bool Press(string? version)
    {
        if (version is not { Length: > 0 })
        {
            return false;
        }

        lock (_gate)
        {
            if (_installing)
            {
                return true;
            }

            _installing = true;

            _note = new PageNote($"Installing BrowserAI {version}: first a look whether another program is in its way, then every browser closes and every conversation is disconnected.");
        }

        push();
        _ = Task.Run(() => InstallAsync(version), CancellationToken.None);
        return true;
    }

    private async Task InstallAsync(string version)
    {
        PageNote? refused;

        try
        {
            // Closing every session takes at most a minute for each, and the hand-over comes after that.
            using var bounded = new CancellationTokenSource(UpdateBudgets.CrashTripwire, clock);

            refused = await holds.InstallNowAsync(version, bounded.Token).ConfigureAwait(false) is { } why
                ? new PageNote(why)
                : null;
        }
#pragma warning disable CA1031 // An install that threw is a sentence on the page; the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            refused = new PageNote($"BrowserAI {version} was not installed.", failure.Message);
        }

        // Nothing is said about an install that started: the background's own stop tells every tab that,
        // and how to get the page back.
        lock (_gate)
        {
            _installing = false;
            _note = refused;
        }

        push();
    }
}
