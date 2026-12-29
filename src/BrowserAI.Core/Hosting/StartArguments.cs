// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Hosting;

/// <summary>Reads a command line the same way in both programs.</summary>
internal static class StartArguments
{
    /// <summary>
    /// What follows the first of an argument, whatever it is; <see langword="null"/> when the argument is not
    /// there or is the last one.
    /// </summary>
    public static string? ValueOf(IReadOnlyList<string>? args, string argument)
    {
        if (args is null)
        {
            return null;
        }

        for (var index = 0; index < args.Count - 1; index++)
        {
            if (string.Equals(args[index], argument, StringComparison.Ordinal))
            {
                return args[index + 1];
            }
        }

        return null;
    }
}
