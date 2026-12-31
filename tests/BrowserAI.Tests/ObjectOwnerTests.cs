// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests;

/// <summary>Whose an object of Windows is, and what a client of the background's pipe does when it is not this user's.</summary>
internal sealed class ObjectOwnerTests
{
    /// <summary>
    /// The first half is a pipe Windows lets this user write to, so nothing but the look at its owner keeps
    /// BrowserAI from sending. The control is a pipe this test makes, as the background makes its own.
    /// </summary>
    [Test]
    [NotInParallel(AnotherAccountsPipe.OneAtATime)]
    public async Task APipeAnotherAccountServesIsNotHandedOutAndSaysWhoseItIs()
    {
        var (refused, error, other) = await AnotherAccountsPipe.OpenAsync();

        using (refused)
        {
            await Assert.That(refused.IsInvalid).IsTrue().Because("a connection to another account's pipe was handed out");
            await Assert.That(error).IsEqualTo(NamedPipes.ErrorAccessDenied);
            await Assert.That(other?.Name).IsEqualTo(AnotherAccountsPipe.Account);
            await Assert.That(other?.ProcessId).IsNotNull();
            await Assert.That(other!.Said).IsEqualTo(string.Create(CultureInfo.InvariantCulture, $"another Windows account on this PC, '{AnotherAccountsPipe.Account}' (pid {other.ProcessId}),"));
            await Assert.That(BackgroundPipe.TakenBy(other)).IsEqualTo(string.Create(
                CultureInfo.InvariantCulture,
                $"Another Windows account on this PC, '{AnotherAccountsPipe.Account}' (pid {other.ProcessId}), has taken the name of the pipe BrowserAI's background answers on, so nothing was sent to it and no background of yours can start."));
        }

        // The control.
        var name = PublishedBackground.NewPipeName();

        using var server = NamedPipes.CreateStreamServer(name);
        using var client = NamedPipes.OpenClient(name, out var none, out var ours);

        await Assert.That(client.IsInvalid).IsFalse();
        await Assert.That(none).IsEqualTo(0);
        await Assert.That(ours).IsNull();

        // No pipe at all is nobody's.
        using var missing = NamedPipes.OpenClient(PublishedBackground.NewPipeName(), out var notFound, out var nobody);

        await Assert.That(missing.IsInvalid).IsTrue();
        await Assert.That(notFound).IsEqualTo(NamedPipes.ErrorFileNotFound);
        await Assert.That(nobody).IsNull();
    }

    /// <summary>
    /// A busy pipe does not say whose it is, so a background that finds its name taken asks again, and does not take
    /// another account's pipe for one of this user.
    /// </summary>
    /// <remarks>
    /// One account cannot make another's pipe. A pipe that lets nobody in stands in for it, because a refusal counts as
    /// another account's pipe.
    /// </remarks>
    [Test]
    public async Task ABusyPipeIsAskedAgainWhoseItIs()
    {
        var name = PublishedBackground.NewPipeName();
        var clock = new ManualClock();
        Task<OtherAccount?> asking;

        using (NamedPipes.CreateStreamServer(name))
        using (var taker = NamedPipes.OpenClient(name, out var error, out _))
        {
            await Assert.That(taker.IsInvalid).IsFalse().Because(string.Create(CultureInfo.InvariantCulture, $"the one place on the pipe was not taken: Windows error {error}"));

            asking = BackgroundPipe.WhoElseHasAsync(name, clock);

            await Assert.That(asking.IsCompleted).IsFalse().Because("a busy pipe was taken for one of this user");

            // One that stays busy counts as this user's.
            var patient = new ManualClock();
            var givingUp = BackgroundPipe.WhoElseHasAsync(name, patient);

            patient.Advance(ProcessBounds.BackgroundBusyBound);
            await Assert.That(await givingUp.WaitAsync(TestDefaults.InProcessHang)).IsNull();
        }

        var nobody = new PipeSecurity();

        nobody.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, domainSid: null), PipeAccessRights.FullControl, AccessControlType.Deny));

        await using var closed = NamedPipeServerStreamAcl.Create(name[@"\\.\pipe\".Length..], PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, nobody);

        clock.Advance(ProcessBounds.PipeBusyRetry);
        await Assert.That(await asking.WaitAsync(TestDefaults.InProcessHang)).IsEqualTo(new OtherAccount(null));
    }

    /// <summary>
    /// Whoever serves a pipe can ask Windows to act as its client. At the level BrowserAI connects with, the server
    /// learns who the client is and can open nothing in his name.
    /// </summary>
    [Test]
    public async Task TheServerOfAPipeLearnsWhoTheClientIsAndCannotActAsHim()
    {
        // Once before, because a file cannot be opened in the name of a client that is only identified, and an
        // assembly may still have to be loaded.
        TokenImpersonationLevel before;

        using (var self = WindowsIdentity.GetCurrent())
        {
            before = self.ImpersonationLevel;
        }

        await Assert.That(before).IsEqualTo(TokenImpersonationLevel.None);

        var name = PublishedBackground.NewPipeName();

        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        using var server = NamedPipes.CreateStreamServer(name);
        using var client = NamedPipes.OpenClient(name, out var error, out _);

        await Assert.That(client.IsInvalid).IsFalse().Because(string.Create(CultureInfo.InvariantCulture, $"Windows error {error}"));
        await Assert.That(await NamedPipes.WaitForClientAsync(server, hang.Token)).IsTrue();

        await using var writing = new FileStream(client, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
        using var serverEnd = new SafePipeHandle(server.DangerousGetHandle(), ownsHandle: false);
        await using var serving = new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: true, serverEnd);

        // Windows gives the server the client's identity once it has read something from him.
        await writing.WriteAsync(new byte[] { 1 }, hang.Token);
        await Assert.That(await serving.ReadAsync(new byte[1], hang.Token)).IsEqualTo(1);

        var level = TokenImpersonationLevel.None;
        string? user = null;

        serving.RunAsClient(() =>
        {
            using var asClient = WindowsIdentity.GetCurrent(ifImpersonating: true);

            level = asClient?.ImpersonationLevel ?? TokenImpersonationLevel.None;
            user = asClient?.User?.Value;
        });

        await Assert.That(level).IsEqualTo(TokenImpersonationLevel.Identification);
        await Assert.That(user).IsEqualTo(NamedPipes.CurrentUserSid());
    }

    /// <summary>
    /// What a program makes that runs as administrator belongs to the Administrators group, so a background that was
    /// started that way is still this user's. SYSTEM is in the same row because it can do everything anyway.
    /// </summary>
    [Test]
    [Arguments("S-1-5-32-544", true)]
    [Arguments("S-1-5-18", true)]
    [Arguments("S-1-5-20", false)]
    [Arguments("S-1-5-32-545", false)]
    [Arguments(AnotherAccountsPipe.NobodyHere, false)]
    [Arguments(null, false)]
    public async Task TheAdministratorsAndSystemCountAsThisUserAndNobodyElseDoes(string? owner, bool thisUsers)
    {
        var user = NamedPipes.CurrentUserSid();

        await Assert.That(ObjectOwner.IsThisUsers(owner, user)).IsEqualTo(thisUsers);
        await Assert.That(ObjectOwner.IsThisUsers(user, user)).IsTrue();

        if (owner is not null)
        {
            // The same through a security descriptor in its text form, which is what the Task Scheduler hands out.
            await Assert.That(ObjectOwner.OtherThanThisUser($"O:{owner}") is null).IsEqualTo(thisUsers);
        }
    }

    /// <summary>
    /// .NET says who this user is and Windows who made an object, and each writes the SID in its own way. Written
    /// differently, this user's own background would count as somebody else's. An account of this PC or a domain,
    /// one of Entra, SYSTEM, a virtual account and the largest numbers there are.
    /// </summary>
    [Test]
    [Arguments("S-1-5-21-1004336348-1177238915-682003330-1001")]
    [Arguments("S-1-12-1-3450105219-1234567890-4294967295-2147483648")]
    [Arguments("S-1-5-18")]
    [Arguments("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")]
    [Arguments("S-1-5-21-4294967295-4294967295-4294967295-4294967295")]
    [Arguments(null)]
    public async Task DotNetWritesTheSidOfAnyAccountAsWindowsDoes(string? account)
    {
        var sid = new SecurityIdentifier(account ?? NamedPipes.CurrentUserSid());
        var bytes = GC.AllocateArray<byte>(sid.BinaryLength, pinned: true);

        sid.GetBinaryForm(bytes, 0);

        await Assert.That(sid.Value).IsEqualTo(account ?? NamedPipes.CurrentUserSid());
        await Assert.That(NamedPipes.SpelledSid(Marshal.UnsafeAddrOfPinnedArrayElement(bytes, 0))).IsEqualTo(sid.Value);

        GC.KeepAlive(bytes);
    }

    /// <summary>
    /// An account that Windows knows is named, one it does not know is named by its SID, and an owner that is not there
    /// or cannot be read counts as somebody else.
    /// </summary>
    [Test]
    public async Task AnOwnerIsNamedAndOneThatCannotBeReadIsSomebodyElse()
    {
        await Assert.That(ObjectOwner.OtherThanThisUser($"O:{NamedPipes.CurrentUserSid()}")).IsNull();
        await Assert.That(ObjectOwner.OtherThanThisUser("O:NS")).IsEqualTo(new OtherAccount(AnotherAccountsPipe.Account));
        await Assert.That(ObjectOwner.OtherThanThisUser($"O:{AnotherAccountsPipe.NobodyHere}")).IsEqualTo(new OtherAccount(AnotherAccountsPipe.NobodyHere));

        foreach (var unreadable in (string[])["D:P(A;;GA;;;SY)", "not a descriptor", ""])
        {
            await Assert.That(ObjectOwner.OtherThanThisUser(unreadable)).IsEqualTo(new OtherAccount(null)).Because(unreadable);
        }

        using var noHandle = new SafeFileHandle();

        await Assert.That(ObjectOwner.OtherThanThisUser(noHandle)).IsEqualTo(new OtherAccount(null));
        await Assert.That(new OtherAccount(null).Said).IsEqualTo("another Windows account on this PC");
        await Assert.That(new OtherAccount(@"PC\bob").Said).IsEqualTo(@"another Windows account on this PC, 'PC\bob',");
    }
}
