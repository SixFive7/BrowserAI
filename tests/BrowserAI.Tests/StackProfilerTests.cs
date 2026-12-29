// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A Chromium session's browser starts without Chromium's stack sampling profiler, which can crash the whole
/// browser: its stack walk ended Chrome for Testing 155 with 0xC0000005 inside Windows' unwinder.
/// </summary>
/// <remarks>
/// <para>
/// BrowserAI does nothing for this itself. <c>playwright-core</c> passes <c>--disable-stack-profiler</c> since
/// 1.66.0-alpha-2026-11-09 (microsoft/playwright#43364), and Chrome for Testing 158 starts no such profiler of
/// its own (Chromium CL 8573923). A new version that loses both gives no error, so the test looks for the
/// profiler's thread and not for the switch. See <c>internals/facts/chromium.md</c>.
/// </para>
/// <para>
/// Chromium starts that thread as soon as its thread pool exists, so it is there before the first page loads.
/// </para>
/// </remarks>
internal sealed class StackProfilerTests
{
    /// <summary>The name that Chromium gives the profiler's thread.</summary>
    private const string ProfilerThread = "StackSamplingProfiler";

    /// <summary>
    /// The name of the browser's main thread. Finding it shows that the names were read at all.
    /// </summary>
    private const string MainThread = "CrBrowserMain";

    [Test]
    [Property("Ring", "Browser")]
    public async Task AgainstARealChromiumASessionsBrowserStartsNoStackSamplingProfiler()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        var threads = await (await PlainChromium.SharedAsync()).Threads;
        var named = string.Join(", ", threads.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

        await Assert.That(threads).Contains(MainThread).Because($"the browser's threads read as: {named}");
        await Assert.That(threads).DoesNotContain(ProfilerThread).Because($"the browser's threads read as: {named}");
    }
}
