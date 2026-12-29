// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Tests.Harness;

/// <summary>Velopack's packer, the program the release script packs with.</summary>
internal static class Vpk
{
    /// <summary>Runs <c>vpk</c> and gives its exit code. What it said goes to the test's own output when it failed.</summary>
    public static async Task<int> RunAsync(IReadOnlyList<string> arguments)
    {
        ChildRunner.Result packaging;

        try
        {
            packaging = await ChildRunner.RunAsync("vpk", arguments, Environment.CurrentDirectory, TestDefaults.ProcessHang);
        }
        catch (FileNotFoundException absent)
        {
            throw new InvalidOperationException(
                "'vpk' did not start. The release script needs it too, and refuses without it:"
                + " dotnet tool install -g vpk --version <the Velopack the build resolved>.",
                absent);
        }

        if (packaging.ExitCode is not 0)
        {
            await (TestContext.Current?.OutputWriter.WriteLineAsync($"vpk said: {packaging.StandardOutput}{packaging.StandardError}") ?? Task.CompletedTask);
        }

        return packaging.ExitCode
            ?? throw new TimeoutException($"vpk did not exit within {TestDefaults.ProcessHang} and was terminated. It said: {packaging.StandardOutput}{packaging.StandardError}");
    }
}
