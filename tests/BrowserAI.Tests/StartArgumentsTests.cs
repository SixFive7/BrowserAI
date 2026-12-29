// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;

namespace BrowserAI.Tests;

/// <summary>What a start of either program reads out of its arguments.</summary>
internal sealed class StartArgumentsTests
{
    /// <summary>
    /// The value is what follows the argument, whatever it is; the first one counts, and an argument at the end
    /// has none.
    /// </summary>
    /// <param name="line">The command line, its arguments divided by <c>|</c>.</param>
    /// <param name="value">What is read, or <see langword="null"/>.</param>
    [Test]
    [Arguments("", null)]
    [Arguments("--name", null)]
    [Arguments("--other|--name", null)]
    [Arguments("--name|one", "one")]
    [Arguments("--other|--name|one|--more", "one")]
    [Arguments("--name|one|--name|two", "one")]
    [Arguments("--name|--name", "--name")]
    [Arguments("--name|--other", "--other")]
    [Arguments("--name||two", "")]
    [Arguments("one|two", null)]
    [Arguments("--NAME|one", null)]
    public async Task TheValueIsWhatFollowsTheFirstOfAnArgument(string line, string? value)
    {
        var args = line.Length is 0 ? [] : line.Split('|');

        await Assert.That(StartArguments.ValueOf(args, "--name")).IsEqualTo(value);
    }

    /// <summary>A start without a command line has no value for anything.</summary>
    [Test]
    public async Task NoCommandLineHasNoValue() =>
        await Assert.That(StartArguments.ValueOf(null, "--name")).IsNull();
}
