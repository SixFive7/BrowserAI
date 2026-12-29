// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;

namespace BrowserAI.Tests;

/// <summary>One call of Windows on a thread of its own: which thread it gets, and where its answer goes.</summary>
internal sealed class WindowsCallThreadTests
{
    /// <summary>
    /// The call runs in the apartment it asked for, on a thread with its name that is none of the pool's and that
    /// does not keep the process alive.
    /// </summary>
    [Test]
    [Arguments(ApartmentState.STA)]
    [Arguments(ApartmentState.MTA)]
    public async Task ACallRunsInItsApartmentOnAThreadOfItsOwn(ApartmentState apartment)
    {
        var (state, name, background, pooled) = await WindowsCallThread.RunAsync(apartment, "the test's call", static () =>
        {
            var here = Thread.CurrentThread;

            return (here.GetApartmentState(), here.Name, here.IsBackground, here.IsThreadPoolThread);
        });

        await Assert.That(state).IsEqualTo(apartment);
        await Assert.That(name).IsEqualTo("the test's call");
        await Assert.That(background).IsTrue();
        await Assert.That(pooled).IsFalse();
    }

    /// <summary>What a call throws reaches the one who awaits it, and never ends the process.</summary>
    [Test]
    [Arguments(ApartmentState.STA)]
    [Arguments(ApartmentState.MTA)]
    public async Task AFailureGoesToTheCaller(ApartmentState apartment)
    {
        var thrown = await Assert.That(async () => await WindowsCallThread.RunAsync<int>(apartment, "the test's call", static () => throw new InvalidOperationException("Windows said no.")))
            .Throws<InvalidOperationException>();

        await Assert.That(thrown!.Message).IsEqualTo("Windows said no.");
    }
}
