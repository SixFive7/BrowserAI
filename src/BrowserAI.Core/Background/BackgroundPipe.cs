// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Interop;

namespace BrowserAI.Background;

/// <summary>
/// The one pipe the background serves: its name, and the methods of a process that is not a relay.
/// </summary>
/// <remarks>
/// <para>
/// One background runs for each user, install root and data root, and every relay, person's start and
/// uninstall hook reaches it here. The pipe is created with <c>FILE_FLAG_FIRST_PIPE_INSTANCE</c>, so a
/// second background finds the name taken and exits.
/// </para>
/// <para>
/// Both sides write newline-delimited JSON-RPC 2.0, the framing of MCP's stdio transport, so a relay
/// forwards its client's frames byte for byte. What BrowserAI's own processes say to each other is
/// JSON-RPC too, under methods that begin with <see cref="MethodPrefix"/>, which no client sends. The
/// relay's own methods are in <c>Relay.RelayProtocol</c>.
/// </para>
/// </remarks>
internal static class BackgroundPipe
{
    public const string NamePrefix = @"\\.\pipe\BrowserAI-Background-";

    /// <summary>The suite's own pipe, in place of the name that the roots give. No registration and no task passes it.</summary>
    public const string PipeArgument = "--pipe";

    public const string MethodPrefix = "browserai/";

    /// <summary>A person's start: hand out a tab, and answer its address.</summary>
    public const string Show = MethodPrefix + "show";

    /// <summary>
    /// A person's start that waits for its page: whether the background answers at all. It is answered from the
    /// pipe alone, so that a page that does not come is not taken for a background that hangs.
    /// </summary>
    public const string Alive = MethodPrefix + "alive";

    /// <summary>Close every session cleanly and end, for the uninstall hook and the suite.</summary>
    public const string Stop = MethodPrefix + "stop";

    /// <summary>A folder link's start: whether the token is the page's, and which folder it stands for.</summary>
    public const string Link = MethodPrefix + "link";

    /// <summary>
    /// What every request id of BrowserAI's own processes begins with. A client never writes it, so an answer
    /// that carries one is never handed to a client or to the MCP server.
    /// </summary>
    public const string IdPrefix = "browserai-";

    /// <summary>
    /// The full name of the pipe for one data root and, for an installed build, one install root. So the
    /// suite's backgrounds never meet the installed one, and two installs of the same pack id each have one.
    /// </summary>
    public static string NameFor(string? installRoot, string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);

        return installRoot is { Length: > 0 }
            ? $"{NamePrefix}{RootKey.For(installRoot)}-{RootKey.For(dataRoot)}"
            : $"{NamePrefix}{RootKey.For(dataRoot)}";
    }

    /// <summary>
    /// The other account that has the name of the pipe, or <see langword="null"/> when that is this user, or nobody.
    /// </summary>
    /// <remarks>
    /// The pipe is opened to see whose it is, and closed at once. A busy pipe does not say it, so it is opened again
    /// until it has a place. One that has none for <see cref="ProcessBounds.BackgroundBusyBound"/> counts as this user's.
    /// </remarks>
    /// <param name="pipeName">The full name of the pipe.</param>
    /// <param name="clock">The clock that the pauses and the bound run on.</param>
    public static async Task<OtherAccount?> WhoElseHasAsync(string pipeName, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);

        var began = clock.GetTimestamp();

        while (true)
        {
            NamedPipes.OpenClient(pipeName, out var error, out var other).Dispose();

            if (error is not NamedPipes.ErrorPipeBusy || clock.GetElapsedTime(began) >= ProcessBounds.BackgroundBusyBound)
            {
                return other;
            }

            await Task.Delay(ProcessBounds.PipeBusyRetry, clock).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What to say when the name of the pipe is not this user's to connect to, as one sentence. Without a
    /// name for the account, the cause can also be on this side: a program that was started with fewer
    /// rights than its user has.
    /// </summary>
    public static string TakenBy(OtherAccount other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return other.Name is null
            ? "Windows does not let this BrowserAI use the pipe its background answers on: another Windows account on this PC has taken its name, or this BrowserAI was started with fewer rights than you have."
            : $"{char.ToUpperInvariant(other.Said[0])}{other.Said[1..]} has taken the name of the pipe BrowserAI's background answers on, so nothing was sent to it and no background of yours can start.";
    }

    /// <summary>Whether a JSON-RPC method is one of BrowserAI's own; <see langword="null"/> stands for a response.</summary>
    public static bool IsOurs(string? method) =>
        method is not null && method.StartsWith(MethodPrefix, StringComparison.Ordinal);
}
