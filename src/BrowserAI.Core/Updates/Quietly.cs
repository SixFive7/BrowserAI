// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>
/// Runs a step of an update whose failure must stop nothing: any failure goes to the record that the caller
/// names, and the caller goes on. What a failure costs stands beside each call.
/// </summary>
internal static class Quietly
{
    /// <summary>Runs a step.</summary>
    public static void Run(Action step, Action<Exception> failed) =>
        _ = Read(
            () =>
            {
                step();
                return true;
            },
            otherwise: false,
            failed);

    /// <summary>Runs a step and awaits it.</summary>
    public static Task RunAsync(Func<Task> step, Action<Exception> failed) =>
        ReadAsync(
            async () =>
            {
                await step().ConfigureAwait(false);
                return true;
            },
            otherwise: false,
            failed);

    /// <summary>Reads something, or answers <paramref name="otherwise"/> when that fails.</summary>
    public static T Read<T>(Func<T> read, T otherwise, Action<Exception> failed)
    {
        try
        {
            return read();
        }
#pragma warning disable CA1031 // What this is for: whatever went wrong is recorded, and the caller goes on.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            failed(failure);
            return otherwise;
        }
    }

    /// <summary>Reads something and awaits it, or answers <paramref name="otherwise"/> when that fails.</summary>
    public static async Task<T> ReadAsync<T>(Func<Task<T>> read, T otherwise, Action<Exception> failed)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // What this is for: whatever went wrong is recorded, and the caller goes on.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            failed(failure);
            return otherwise;
        }
    }
}
