// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>What one run of RegisterAI did, before anything is read out of it.</summary>
/// <param name="ExitCode">Its exit code, or <see langword="null"/> when it did not run to an exit.</param>
/// <param name="Output">What it wrote to stdout: one JSON document, when it ran.</param>
/// <param name="Error">What it wrote to stderr.</param>
/// <param name="TimedOut">Whether it ran past its budget and was stopped.</param>
/// <param name="Failure">Why it could not be started, or <see langword="null"/>.</param>
internal sealed record ToolRun(int? ExitCode, string Output, string Error, bool TimedOut, string? Failure)
{
    /// <summary>Why it was not started, when that was no failure: whoever asked for it is stopping, or <see langword="null"/>.</summary>
    public string? Stopped { get; init; }

    /// <summary>A run that was not started, because whoever asked for it is stopping.</summary>
    public static ToolRun StoppedBy(string why) => new(null, string.Empty, string.Empty, TimedOut: false, why) { Stopped = why };
}

/// <summary>
/// Runs RegisterAI. An interface, so that the tests can drive the registration without an AI app,
/// an install or a settings file.
/// </summary>
internal interface IRegisterAi
{
    /// <summary>The executable, for a sentence a person reads.</summary>
    string Executable { get; }

    /// <summary>Runs the tool once. It never throws for a tool that is missing, fails or hangs.</summary>
    Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget);

    /// <summary>The same, unless it may not start any more by the time that it would.</summary>
    /// <param name="arguments">The command line.</param>
    /// <param name="budget">How long it may take.</param>
    /// <param name="stopped">Asked right before the start: why nothing may start any more, or <see langword="null"/> to go on.</param>
    Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget, Func<string?> stopped)
    {
        ArgumentNullException.ThrowIfNull(stopped);

        return stopped() is { } why ? Task.FromResult(ToolRun.StoppedBy(why)) : RunAsync(arguments, budget);
    }
}
