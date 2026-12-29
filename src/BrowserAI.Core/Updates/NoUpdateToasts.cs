// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>No toasts: a process that runs under no application id raises none, and neither does another pack than the shipping one.</summary>
internal sealed class NoUpdateToasts : IUpdateToasts
{
    /// <summary>The one instance.</summary>
    public static NoUpdateToasts Instance { get; } = new();

    /// <inheritdoc />
    public Task HeldAsync(string version) => Task.CompletedTask;

    /// <inheritdoc />
    public Task InstallingAsync(string version) => Task.CompletedTask;

    /// <inheritdoc />
    public Task InstalledAsync(string version) => Task.CompletedTask;

    /// <inheritdoc />
    public Task FailedAsync(string version) => Task.CompletedTask;

    /// <inheritdoc />
    public Task EndingAsync(string version, IReadOnlyList<RelayReconnect> needs) => Task.CompletedTask;
}
