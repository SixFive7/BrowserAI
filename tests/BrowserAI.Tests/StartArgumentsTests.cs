// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Page;
using BrowserAI.Registration;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>What each start reads out of its arguments.</summary>
internal sealed class StartArgumentsTests
{
    /// <summary>
    /// The value is what follows the argument, whatever it is; the first one counts, and an argument at the end
    /// has none.
    /// </summary>
    /// <param name="line">The command line, with <c>@</c> for the argument.</param>
    /// <param name="value">What is read, or <see langword="null"/>.</param>
    [Test]
    [Arguments("", null)]
    [Arguments("@", null)]
    [Arguments("--other|@", null)]
    [Arguments("@|one", "one")]
    [Arguments("--other|@|one|--more", "one")]
    [Arguments("@|one|@|two", "one")]
    [Arguments("@|@", "@")]
    [Arguments("@|--other", "--other")]
    [Arguments("@||two", "")]
    [Arguments("one|two", null)]
    public async Task TheValueIsWhatFollowsTheFirstOfAnArgument(string line, string? value)
    {
        (string Argument, Func<string[], string?> Read)[] starts =
        [
            (LinkScheme.LinkArgument, App.LinkStart.LinkFrom),
            (PageOpener.WriteAddressArgument, PageOpener.WriteAddressFrom),
            (App.Program.ReportArgument, App.Program.ReportPathFrom),
            (AfterUpdate.Argument, AfterUpdate.TargetIn),
            (Program.DataRootArgument, args => Program.ValueOf(args, Program.DataRootArgument)),
        ];

        foreach (var (argument, read) in starts)
        {
            var args = line.Length is 0 ? [] : line.Split('|').Select(part => part is "@" ? argument : part).ToArray();

            await Assert.That(read(args)).IsEqualTo(value is "@" ? argument : value).Because($"{argument} in '{line}'");

            // An argument is written in one way only.
            await Assert.That(read([argument.ToUpperInvariant(), "one"])).IsNull();
        }
    }
}
