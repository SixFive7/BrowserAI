// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Hosting;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What a relay recorded about the calls it answered itself, because it had no background: whether it held
/// the call until its bound, or held nothing.
/// </summary>
/// <remarks>
/// A test that measures the time of such an answer goes red on a busy PC, where the relay did as it
/// should. The relay's own record says which of its two ways it took. How long the hold itself is, is
/// held by <c>RelayTests.Holding.cs</c> on a clock that the test moves.
/// </remarks>
internal static partial class RelayRecords
{
    /// <summary>The reason of a call that was answered at once, because waiting could not change it.</summary>
    public const string HeldNothing = "waiting cannot help";

    /// <summary>The reason of a call that was held until the bound, and then answered with what the finder said.</summary>
    public const string HeldToTheBound = "no background appeared while it was held";

    /// <summary>The reason of a call that the background had taken when its pipe closed, which is answered at once too.</summary>
    public const string ThePipeClosed = "the background's pipe closed while the call was running";

    /// <summary>The reasons a relay of this data root recorded, joined, in the order it answered the calls.</summary>
    /// <param name="dataRoot">The data root the relay was started with.</param>
    /// <param name="relay">The relay, which has to be running.</param>
    /// <returns>One line per call that it answered without a background.</returns>
    public static async Task<string> ReasonsAsync(string dataRoot, RawStdioClient relay)
    {
        ArgumentNullException.ThrowIfNull(relay);

        return ReasonsIn(await ProcessLogRecords.InAsync(
            new LocalAppDataPaths(dataRoot).LogDirectory,
            relay.ProcessId,
            ProcessIdentity.CreationTimeOf(relay.ProcessId)));
    }

    /// <summary>The same, for a relay that writes to this PC's own data root, as the published one does.</summary>
    public static async Task<string> ReasonsAsync(RawStdioClient relay)
    {
        ArgumentNullException.ThrowIfNull(relay);

        return ReasonsIn(await ProcessLogRecords.SinceItsCreationAsync(relay.ProcessId, ProcessIdentity.CreationTimeOf(relay.ProcessId)));
    }

    /// <summary>The reasons in one process's records, one line each.</summary>
    private static string ReasonsIn(string records) =>
        string.Join('\n', AnsweredWithoutTheBackground().Matches(records).Select(static match => match.Groups["reason"].Value));

    [GeneratedRegex(@"Relay: answered call \S+ without the background, because (?<reason>[^\r\n]+)\.\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AnsweredWithoutTheBackground();
}
