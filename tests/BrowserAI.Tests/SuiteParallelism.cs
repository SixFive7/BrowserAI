// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using TUnit.Core.Interfaces;

[assembly: ParallelLimiter<BrowserAI.Tests.SuiteParallelism>]

namespace BrowserAI.Tests;

/// <summary>How many tests this suite runs at once.</summary>
/// <remarks>
/// <para>
/// All of them. Running every test at once finds races and interference that four or sixteen at a
/// time hide, such as a rename refused because another handle was still closing.
/// </para>
/// <para>
/// Do not lower the limit because a run went red. A test that fails only when the machine is busy
/// has a bound that is really a claim about speed, or found a defect. The bounds come from
/// <c>TestDefaults</c> and are large enough that a starved machine does not reach them. Tests that
/// need the machine for themselves carry <c>[NotInParallel]</c>.
/// </para>
/// </remarks>
internal sealed class SuiteParallelism : IParallelLimit
{
    /// <summary>More than the number of tests, so the scheduler never waits.</summary>
    /// <remarks>
    /// A number and not <see cref="int.MaxValue"/>, because the limit becomes the initial count of a
    /// <see cref="SemaphoreSlim"/>.
    /// </remarks>
    public const int Unbounded = 1024;

    /// <summary>
    /// For a machine that is too small to run everything at once. It is not the default: the suite was
    /// steady at sixteen on a machine with 32 cores.
    /// </summary>
    public const int Demonstrated = 16;

    /// <inheritdoc />
    /// <remarks>Read the type's remarks before changing this line.</remarks>
    public int Limit => Unbounded;
}
