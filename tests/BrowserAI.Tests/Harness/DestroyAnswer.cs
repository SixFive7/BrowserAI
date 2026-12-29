// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What <c>browserai_destroy</c> promises about the folder it was given, in one place, so that
/// every test holds it to the same promise.
/// </summary>
/// <remarks>
/// <para>
/// It does not promise that the folder is gone: Windows does not unlink a file that a browser still
/// maps, and the release comes some time after the process ends. It promises that the answer, its
/// <c>isError</c> and the disk agree. An answer that names what stayed is an error, so that a model
/// does not take it for a destroy that did everything.
/// </para>
/// <para>
/// When something stayed, the session's record decides the ending. Without the record the session
/// is destroyed and the rest is residue. When something kept the record open for as long as the
/// destroy waited, the session is still there, and the answer says to ask again.
/// </para>
/// <para>
/// The heading, the cap and the truncation note are read from <see cref="SessionAnswers"/>. A copy
/// of the text here would stop matching when somebody rewords it, and the test would then pass
/// without checking anything.
/// </para>
/// </remarks>
internal static class DestroyAnswer
{
    /// <summary>
    /// <c>TreeDelete</c> indents every item it names, and the sentence after the list starts at
    /// column zero, which is what ends the list.
    /// </summary>
    private const string TreeDeleteIndent = "  ";

    /// <summary>
    /// Holds one answer to what it promised, in both directions: what stayed is named, what is
    /// named stayed, and the flag says the same.
    /// </summary>
    /// <remarks>
    /// It does not ask whether the folder becomes deletable later. That is about the browser's
    /// teardown, and <see cref="ScratchDirectory.RemoveTreeWhenReleasedAsync"/> answers it.
    /// </remarks>
    public static async Task AccountsForWhatItLeftAsync(string answer, bool? isError, string session)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(session);

        var survivors = SurvivorsNamedIn(answer);
        var leftBehind = Directory.Exists(session);

        await Assert.That(survivors is not null)
            .IsEqualTo(leftBehind)
            .Because(
                $"'{SessionToolSurface.Destroy}' must account for what it left behind: '{session}' {(leftBehind ? "still exists" : "is gone")} and the answer {(survivors is null ? "named no survivors" : "named survivors")}.\n\n{answer}");

        // The flag agrees with the text, in both directions.
        await Assert.That(isError is true)
            .IsEqualTo(survivors is not null)
            .Because(
                $"'{SessionToolSurface.Destroy}' returned isError: {(isError is true ? "true" : "false")} for an answer that {(survivors is null ? "named no survivors" : "named survivors")}.\n\n{answer}");

        if (survivors is { } named)
        {
            // A number, one line per item up to the cap, and every item inside the folder the call
            // was given. An item outside it would mean that the delete left its folder.
            await Assert.That(named.Stated).IsGreaterThan(0).Because(answer);
            await Assert.That(named.Listed.Count)
                .IsEqualTo(Math.Min(named.Stated, SessionAnswers.SurvivorsNamed))
                .Because(answer);

            // The answer says so when it cut the list, and only then.
            await Assert.That(answer.Contains(SessionAnswers.TruncationNote(named.Stated), StringComparison.Ordinal))
                .IsEqualTo(named.Stated > SessionAnswers.SurvivorsNamed)
                .Because(answer);

            var elsewhere = named.Listed.Where(line => !line.StartsWith(session, StringComparison.OrdinalIgnoreCase));

            await Assert.That(string.Join(Environment.NewLine, elsewhere)).IsEmpty().Because(answer);

            // Destroyed or not yet is read from the record itself, `browserai.data`. The lock file
            // says nothing about it.
            await Assert.That(answer.Contains("The session is NOT destroyed yet", StringComparison.Ordinal))
                .IsEqualTo(File.Exists(Path.Combine(session, SessionLayout.DataFileName)))
                .Because(answer);
        }

        // The lock file goes in every case: it says who holds a folder, and not whether there is a
        // session in it.
        await Assert.That(File.Exists(Path.Combine(session, SessionLayout.LockFileName)))
            .IsFalse()
            .Because($"'{SessionToolSurface.Destroy}' has let the directory go for good, or left it for the next call to take.\n\n{answer}");
    }

    /// <summary>
    /// What an answer says stayed: the number it states and the items it names, or
    /// <see langword="null"/> when it says nothing stayed.
    /// </summary>
    /// <remarks>
    /// The number is read from the sentence, so that a number and a list that disagree is a
    /// failure.
    /// </remarks>
    public static (int Stated, IReadOnlyList<string> Listed)? SurvivorsNamedIn(string answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        var lines = answer.Split('\n');
        var heading = Array.FindIndex(lines, line => line.Contains(SessionAnswers.SurvivorsHeading, StringComparison.Ordinal));

        if (heading < 0)
        {
            return null;
        }

        var stated = lines[heading]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(token => int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : (int?)null)
            .FirstOrDefault(value => value is not null);

        var listed = lines[(heading + 1)..]
            .TakeWhile(line => line.StartsWith(TreeDeleteIndent, StringComparison.Ordinal))
            .Select(line => line[TreeDeleteIndent.Length..])
            .ToList();

        // A heading without a number counts as 0, which the caller fails on.
        return (stated ?? 0, listed);
    }
}
