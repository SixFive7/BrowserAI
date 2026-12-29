// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The drive letters that tests make: a stopped run's go with the next run, and two runs never share one.</summary>
internal sealed class DosDeviceAliasTests
{
    /// <summary>
    /// What the letters lead to. A letter needs no folder that exists, and another test program that clears away
    /// what a stopped run left does not know this one.
    /// </summary>
    private static string Folder { get; } = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, $"no-folder-{Guid.NewGuid():N}");

    /// <summary>
    /// A letter goes when the process that made it is gone and it stands for something of the suite's, also when
    /// that is a folder on another such letter. The letter of a running process stays, and so does one that
    /// stands for anything else.
    /// </summary>
    [Test]
    public async Task ALetterThatAStoppedRunLeftIsTakenAwayAndNoOther()
    {
        // This process's pid with another creation time: Windows gives a pid out again.
        var gone = (Environment.ProcessId, 1L);
        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);

        using var left = DosDeviceAlias.SubstitutingBeside(Path.Combine(Folder, "left"), gone);
        using var below = DosDeviceAlias.SubstitutingBeside(left.PathTo("below"), gone);
        using var living = DosDeviceAlias.Substituting(Path.Combine(Folder, "living"));
        using var somebodys = DosDeviceAlias.SubstitutingBeside(Environment.SystemDirectory, gone);

        var acted = DosDeviceAlias.ReclaimLeftBehind(Folder);

        await Assert.That($"left {stands(left)}, below it {stands(below)}, of a running process {stands(living)}, of somebody else {stands(somebodys)}")
            .IsEqualTo("left False, below it False, of a running process True, of somebody else True");
        await Assert.That(string.Join(" | ", acted)).Contains($"took away {left.Letter}, which stood for {left.Target}: process {pid} made it and is gone");
        await Assert.That(string.Join(" | ", acted)).Contains($"took away {below.Letter}, which stood for {below.Target}: process {pid} made it and is gone");

        static bool stands(DosDeviceAlias alias) => DosDeviceAlias.Definitions(alias.Letter).Contains(alias.Target, StringComparer.Ordinal);
    }

    /// <summary>
    /// Another program that takes the same letter at the same moment keeps it, and this one gets the next.
    /// Windows takes both definitions without a word and answers with the newest.
    /// </summary>
    [Test]
    public async Task TwoProgramsThatTakeOneLetterAtOnceEndWithALetterEach()
    {
        var others = Path.Combine(Folder, "others");
        string? taken = null;

        try
        {
            using var mine = DosDeviceAlias.SubstitutingBeside(Path.Combine(Folder, "mine"), othersFolder: letter =>
            {
                if (taken is not null)
                {
                    return null;
                }

                taken = letter;
                return others;
            });

            await Assert.That(mine.Letter).IsNotEqualTo(taken);
            await Assert.That(string.Join("|", DosDeviceAlias.Definitions(mine.Letter))).IsEqualTo(mine.Target);
            await Assert.That(string.Join("|", DosDeviceAlias.Definitions(taken!))).IsEqualTo($@"\??\{others}");
        }
        finally
        {
            if (taken is not null)
            {
                DosDeviceAlias.TakeAwayTheOthers(taken, others);
            }
        }
    }
}
