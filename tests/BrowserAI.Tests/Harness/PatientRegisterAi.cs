// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The real RegisterAI with the suite's own limits for every run, in place of the ones the product gives:
/// <see cref="TestDefaults.RegisterAiTimeout"/> and <see cref="TestDefaults.RegisterAiWait"/>.
/// </summary>
/// <remarks>
/// It is for a test that asks what a run does to the real AI apps, and not how long it takes.
/// <see cref="RegistrationBudgetTests"/> holds what the product gives a run.
/// </remarks>
internal sealed class PatientRegisterAi(IRegisterAi inner) : IRegisterAi
{
    /// <inheritdoc />
    public string Executable => inner.Executable;

    /// <inheritdoc />
    public async Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget)
    {
        string[] patient = [.. arguments];
        var timeout = Array.IndexOf(patient, "--timeout");

        if (timeout >= 0)
        {
            patient[timeout + 1] = TestDefaults.RegisterAiTimeout.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);
        }

        var began = Stopwatch.StartNew();
        var run = await inner.RunAsync(patient, TestDefaults.RegisterAiWait);

        if (began.Elapsed > budget)
        {
            Patience.AskedAgain("RegisterAI, which was let go on", budget);
        }

        Patience.WaitedFor($"RegisterAI {(arguments is [var verb, ..] ? verb : "without an argument")}", began.Elapsed);
        return run;
    }
}
