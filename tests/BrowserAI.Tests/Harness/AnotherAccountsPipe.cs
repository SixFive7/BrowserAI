// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.Principal;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>A pipe that another Windows account serves, and that this user may open for reading and writing.</summary>
/// <remarks>
/// It stands in for a pipe another person of this PC made under BrowserAI's name, which one account cannot
/// make. Windows' endpoint mapper runs on every PC, as the account NETWORK SERVICE, and lets everyone
/// connect. The product hangs up before it sends anything, so the service sees a connection that says
/// nothing.
/// </remarks>
internal static class AnotherAccountsPipe
{
    public const string Name = @"\\.\pipe\epmapper";

    /// <summary>The account as Windows names it, in the language of this PC.</summary>
    public static string Account { get; } =
        new SecurityIdentifier(WellKnownSidType.NetworkServiceSid, domainSid: null).Translate(typeof(NTAccount)).Value;

    /// <summary>A SID that is no account of this PC, for a test that has to be somebody else than the owner.</summary>
    public const string NobodyHere = "S-1-5-21-1111111111-2222222222-3333333333-1001";

    /// <summary>The owner as the product reports it, with the process that serves the pipe.</summary>
    public static OtherAccount Owner()
    {
        using var refused = NamedPipes.OpenClient(Name, out _, out var other);

        return other ?? throw new InvalidOperationException($"The product takes {Name}, which {Account} serves, for a pipe of this user.");
    }
}
