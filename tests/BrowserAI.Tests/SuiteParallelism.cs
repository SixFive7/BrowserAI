// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using TUnit.Core.Interfaces;

[assembly: ParallelLimiter<BrowserAI.Tests.SuiteParallelism>]

namespace BrowserAI.Tests;

/// <summary>This suite's own limit on the tests that run at once, which is higher than TUnit's.</summary>
/// <remarks>
/// <para>
/// So TUnit's counts: twice the number of processors, unless <c>--maximum-parallel-tests</c> or
/// <c>TUNIT_MAX_PARALLEL_TESTS</c> says otherwise (TUnit 1.96.0). A test that only waits holds one of
/// those places too. Many tests at once find races and interference that four or sixteen at a time
/// hide, such as a rename refused because another handle was still closing.
/// </para>
/// <para>
/// Do not lower either limit because a run went red. A test that fails only when the machine is busy
/// has a bound that is really a claim about speed, or found a defect. The bounds come from
/// <c>TestDefaults</c> and are large enough that a starved machine does not reach them. Tests that
/// need the machine for themselves carry <c>[NotInParallel]</c>.
/// </para>
/// </remarks>
internal sealed class SuiteParallelism : IParallelLimit
{
    /// <summary>More than TUnit starts at once, so this limit makes no test wait.</summary>
    /// <remarks>
    /// A number and not <see cref="int.MaxValue"/>, because the limit becomes the initial count of a
    /// <see cref="SemaphoreSlim"/>.
    /// </remarks>
    public const int Unbounded = 1024;

    /// <summary>
    /// For a machine that is too small for TUnit's own limit. It is not in use: the suite was steady at
    /// sixteen on a machine with 32 cores.
    /// </summary>
    public const int Demonstrated = 16;

    /// <inheritdoc />
    /// <remarks>Read the type's remarks before changing this line.</remarks>
    public int Limit => Unbounded;
}
