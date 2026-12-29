// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using TUnit.Core.Interfaces;

[assembly: ParallelLimiter<BrowserAI.Tests.SuiteParallelism>]

namespace BrowserAI.Tests;

/// <summary>How many tests this suite lets run at once.</summary>
/// <remarks>
/// <para>
/// As many as TUnit starts, which is twice the number of processors: 64 on a machine with 32. The run's
/// <c>--maximum-parallel-tests</c> and the variable <c>TUNIT_MAX_PARALLEL_TESTS</c> change that number,
/// and the coverage block says how many really ran at once. So many tests at a time find races and
/// interference that four or sixteen hide, such as a rename refused because another handle was still
/// closing.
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

    /// <inheritdoc />
    /// <remarks>Read the type's remarks before changing this line.</remarks>
    public int Limit => Unbounded;
}
