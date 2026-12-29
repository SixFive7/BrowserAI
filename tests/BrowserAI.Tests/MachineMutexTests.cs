// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What the thread that owns a machine-wide mutex does when it cannot release it, and what a mutex that is another
/// account's is told apart by.
/// </summary>
internal sealed class MachineMutexTests
{
    /// <summary>
    /// A mutex disposed while its hold still stands is an error for whoever ends the hold, and the next
    /// waiter is told that the mutex was abandoned.
    /// </summary>
    /// <remarks>
    /// Without the catch on the owner thread, the release throws <c>ObjectDisposedException</c> on a thread
    /// nothing else runs on, which ends the whole process. No path in the product disposes a held mutex.
    /// </remarks>
    [Test]
    public async Task AMutexDisposedUnderItsHoldIsAnErrorOfTheHoldAndNotTheEndOfTheProcess()
    {
        var name = $"{LockScopes.GlobalPrefix}BrowserAI-Tests-{Guid.NewGuid():N}";

        // The second handle keeps the kernel object, so what the first leaves behind can be read.
        using var other = MachineMutex.Create(name);
        var mutex = MachineMutex.Create(name);

        try
        {
            var hold = await mutex.HoldAsync(LockScopes.NeverWaits);

            await Assert.That(hold.Held).IsTrue();

            mutex.Dispose();

            _ = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await hold.DisposeAsync());

            // A hold ends once, so a second disposal does nothing.
            await hold.DisposeAsync();
        }
        finally
        {
            mutex.Dispose();
        }

        await using var next = await other.HoldAsync(TestDefaults.InProcessHang);

        await Assert.That(next.Acquisition).IsEqualTo(MutexAcquisition.AcquiredAbandoned);
    }

    /// <summary>
    /// A mutex that lets everybody in is no use when another account made it: that account can hold it for as long as
    /// it likes. It is refused at once, with the name of the account, and not waited for.
    /// </summary>
    /// <remarks>
    /// The mutex is this user's, because a test has one account, and the product is told that it runs as another. The
    /// control opens the same mutex as its owner.
    /// </remarks>
    [Test]
    public async Task AMutexThatAnotherAccountMadeIsRefusedWithTheNameOfThatAccount()
    {
        var name = $"{LockScopes.GlobalPrefix}BrowserAI-Tests-{Guid.NewGuid():N}";

        using var there = MutexOfAnother.ThatLetsThisUserIn(name);

        var refused = await Assert.That(() => MachineMutex.Create(name, AnotherAccountsPipe.NobodyHere)).Throws<LockNotOursException>();
        var account = $@"{Environment.UserDomainName}\{Environment.UserName}";

        await Assert.That(refused!.Account).IsEqualTo(account, StringComparison.OrdinalIgnoreCase);
        await Assert.That(refused.Message).IsEqualTo($"another Windows account on this PC, '{refused.Account}', has it");

        // The control.
        using var ours = MachineMutex.Create(name);

        await using var hold = await ours.HoldAsync(LockScopes.NeverWaits);

        await Assert.That(hold.Held).IsTrue();
    }

    /// <summary>
    /// A mutex that does not let this process in exists all the same, and the refusal says so: without that, it reads
    /// as a user who may not make machine-wide locks at all. A name that nobody has is still made.
    /// </summary>
    [Test]
    public async Task AMutexThatLetsThisProcessNotInIsToldApartFromOneThatCannotBeMade()
    {
        var name = $"{LockScopes.GlobalPrefix}BrowserAI-Tests-{Guid.NewGuid():N}";

        using (MutexOfAnother.ThatRefusesThisUser(name))
        {
            var refused = await Assert.That(() => MachineMutex.Create(name)).Throws<LockNotOursException>();

            // The owner can always be read by the owner, so the account is known to be this user's.
            await Assert.That(refused!.Account).IsNull();
            await Assert.That(refused.Message).IsEqualTo("a program that runs as administrator has it, and does not let this one use it");
            await Assert.That(refused.InnerException).IsTypeOf<UnauthorizedAccessException>();
        }

        using var made = MachineMutex.Create(name, AnotherAccountsPipe.NobodyHere);

        await Assert.That(made.Name).IsEqualTo(name);
        await Assert.That(LockNotOursException.For(new OtherAccount(null)).Message)
            .IsEqualTo("another Windows account on this PC has it, or a program that runs as administrator, and does not let this one use it");
    }

    /// <summary>
    /// Whoever goes on without a lock, or reports that there is none, gets what Windows refused as an answer: one that
    /// is not this user's, and a name that another kind of object has. A name that is not <c>Global\</c> is a mistake in
    /// the code and is thrown, so that no caller takes it for a lock that cannot be had.
    /// </summary>
    [Test]
    public async Task ALockThatCannotBeHadComesBackAsAnAnswerAndAMistakeInItsNameIsThrown()
    {
        var name = $"{LockScopes.GlobalPrefix}BrowserAI-Tests-{Guid.NewGuid():N}";

        using (MutexOfAnother.ThatRefusesThisUser(name))
        {
            var (made, there, refused) = Asked(name);

            await Assert.That(made || there).IsFalse();
            await Assert.That(refused).IsTypeOf<LockNotOursException>();
        }

        using (new EventWaitHandle(initialState: false, EventResetMode.ManualReset, name))
        {
            var (made, there, refused) = Asked(name);

            await Assert.That(made || there).IsFalse();
            await Assert.That(refused).IsTypeOf<WaitHandleCannotBeOpenedException>();
        }

        await Assert.That(() => MachineMutex.TryCreate(@"Local\BrowserAI-Tests", out _, out _)).Throws<ArgumentException>();

        // The control: the name is free now.
        await Assert.That(Asked(name)).IsEqualTo((true, true, null));
    }

    /// <summary>What an attempt answers, whether there is a mutex with the name asked for, and what refused it. It lets go of the mutex.</summary>
    private static (bool Made, bool There, Exception? Refused) Asked(string name)
    {
        MachineMutex? mutex = null;

        try
        {
            var made = MachineMutex.TryCreate(name, out mutex, out var refused);
            return (made, mutex?.Name == name, refused);
        }
        finally
        {
            mutex?.Dispose();
        }
    }
}
