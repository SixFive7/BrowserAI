// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using BrowserAI.Interop;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests.Harness;

/// <summary>A pipe that another Windows account serves, and that this user may open for reading and writing.</summary>
/// <remarks>
/// It stands in for a pipe another person of this PC made under BrowserAI's name, which one account cannot
/// make. Windows' endpoint mapper runs on every PC, as the account NETWORK SERVICE, and lets everyone
/// connect. The product hangs up before it sends anything, so the service sees a connection that says
/// nothing.
/// <para>
/// The service makes the next place on its pipe after it has taken a client, so of two that connect together
/// one finds the pipe busy, and a busy pipe does not say whose it is. The tests that connect to it therefore
/// run one after the other, through <see cref="OneAtATime"/>, and <see cref="OpenAsync"/> looks again.
/// </para>
/// </remarks>
internal static class AnotherAccountsPipe
{
    public const string Name = @"\\.\pipe\epmapper";

    /// <summary>The key of <c>[NotInParallel]</c> for every test that connects to the pipe.</summary>
    public const string OneAtATime = "another account's pipe";

    /// <summary>The account as Windows names it, in the language of this PC.</summary>
    public static string Account { get; } =
        new SecurityIdentifier(WellKnownSidType.NetworkServiceSid, domainSid: null).Translate(typeof(NTAccount)).Value;

    /// <summary>A SID that is no account of this PC, for a test that has to be somebody else than the owner.</summary>
    public const string NobodyHere = "S-1-5-21-1111111111-2222222222-3333333333-1001";

    /// <summary>The owner as the product reports it, with the process that serves the pipe.</summary>
    public static async Task<OtherAccount> OwnerAsync()
    {
        var (handle, error, other) = await OpenAsync();

        using (handle)
        {
            return other ?? throw new InvalidOperationException(handle.IsInvalid
                ? string.Create(CultureInfo.InvariantCulture, $"{Name} could not be opened, so nobody knows whose it is: Windows error {error}.")
                : $"The product takes {Name}, which {Account} serves, for a pipe of this user.");
        }
    }

    /// <summary>What the product's own opening of the pipe gives once the pipe has a place. The caller disposes the handle.</summary>
    public static async Task<(SafeFileHandle Handle, int Error, OtherAccount? Other)> OpenAsync()
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var handle = NamedPipes.OpenClient(Name, out var error, out var other);

            if (error is not NamedPipes.ErrorPipeBusy || waited.Elapsed > TestDefaults.InProcessHang)
            {
                Patience.WaitedFor($"a free place on {Name}", waited.Elapsed);
                return (handle, error, other);
            }

            handle.Dispose();
            await Task.Delay(ProcessBounds.PipeBusyRetry);
        }
    }
}
