// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Reflection;
using System.Text.RegularExpressions;

namespace BrowserAI.Tests;

/// <summary>Whether the check of the whole catalogue waits for every test that meets one of its texts.</summary>
internal sealed partial class ErrorCatalogueTests
{
    /// <summary>
    /// A test that meets a text and is not named there can end after the check. The check is then red now and then, and
    /// names a text that is sent.
    /// </summary>
    [Test]
    public async Task TheCheckOfTheWholeCatalogueWaitsForEveryTestThatMeetsAText()
    {
        var members = await MembersAsync();
        HashSet<string> meeting = [with(StringComparer.Ordinal), nameof(Match), nameof(Record)];

        // Again until nothing new is found, because a test can go through a method of its own.
        while (members.Where(member => !meeting.Contains(member.Name) && meeting.Any(name => Calls(member.Text, name))).Select(static member => member.Name).ToList() is { Count: > 0 } more)
        {
            meeting.UnionWith(more);
        }

        const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        var tests = typeof(ErrorCatalogueTests).GetMethods(Declared)
            .Where(static method => method.IsDefined(typeof(TestAttribute)))
            .Select(static method => method.Name)
            .Where(meeting.Contains)
            .ToHashSet(StringComparer.Ordinal);

        // One calls in a function inside it and one through a method beside it, so the search finds both.
        await Assert.That(tests).Contains(nameof(TheStaleToolListRowIsEmittedByAConnectionThatCallsBeforeItLists));
        await Assert.That(tests).Contains(nameof(TheUnusableProfileRowIsEmittedByAResumeWhoseProfileFolderRefusesTheAccount));

        var awaited = typeof(ErrorCatalogueTests).GetMethod(nameof(EveryRowInTheCatalogueWasTriggeredBySomethingAbove), Declared)!
            .GetCustomAttributes<DependsOnAttribute>()
            .Select(static named => named.TestName)
            .ToHashSet(StringComparer.Ordinal);

        await Assert.That(string.Join(Environment.NewLine, tests.Where(test => !awaited.Contains(test)).Order(StringComparer.Ordinal))).IsEmpty()
            .Because($"each of these needs a [DependsOn] at {nameof(EveryRowInTheCatalogueWasTriggeredBySomethingAbove)}");
    }

    /// <summary>Whether a member's text calls a method of this class, and not one of the same name on something else.</summary>
    private static bool Calls(string text, string name) =>
        Regex.IsMatch(text, $@"(?<![\w.]){name}\(");

    /// <summary>
    /// The methods of this class with the text up to the next member, over all its files and without comments. A member
    /// begins on a line that is indented by four spaces.
    /// </summary>
    private static async Task<IReadOnlyList<(string Name, string Text)>> MembersAsync()
    {
        List<(string Name, string Text)> members = [];

        foreach (var file in RepositoryLayout.SourceAndScriptFiles.Where(static file => file.Name.StartsWith(nameof(ErrorCatalogueTests), StringComparison.Ordinal)))
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);
            var starts = Regex.Matches(code, "^    [a-z].*", RegexOptions.Multiline);

            for (var i = 0; i < starts.Count; i++)
            {
                if (Regex.Match(starts[i].Value, @"\b(?<name>\w+)\(") is { Success: true } declared)
                {
                    // From the parameters on, so that a method does not count as calling itself.
                    var from = starts[i].Index + declared.Index + declared.Length;

                    members.Add((declared.Groups["name"].Value, code[from..(i + 1 < starts.Count ? starts[i + 1].Index : code.Length)]));
                }
            }
        }

        return members;
    }
}
