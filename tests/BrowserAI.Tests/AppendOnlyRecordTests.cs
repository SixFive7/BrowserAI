// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BrowserAI.Tests;

/// <summary>
/// The section of a released version still says what it said at its release, in <c>CHANGELOG.md</c> and in
/// the file with the older versions.
/// </summary>
/// <remarks>
/// A rename or a sweep over the whole tree reaches the changelog too, and nobody reads that part of
/// the difference. A seal turns it red. What a section already said is sealed and not the section as
/// a whole, so a line may still be added at its end.
/// </remarks>
internal sealed partial class AppendOnlyRecordTests
{
    /// <summary>What the section of one version said when it was released.</summary>
    /// <param name="Version">The version in the section's heading.</param>
    /// <param name="Characters">How many characters are sealed, with line ends as <c>\n</c>.</param>
    /// <param name="Sha256">The hash of those characters.</param>
    /// <param name="BodySha256">
    /// The hash of the same characters without the heading, which carries the day of the release. It
    /// tells a day that moved from a text that was rewritten.
    /// </param>
    private readonly record struct Seal(string Version, int Characters, string Sha256, string BodySha256);

    private static readonly Seal[] Sealed =
    [
        new("0.1.0", 3691, "06cc0bf329ac09ccefe767e0f967a7a8a123f94693be8d044189d7e9a262efa7", "bb565ea0ffbac9ba51823dd1c3737b263bd1e0453c86d2b38ed8fa7b271c2a39"),
        new("1.0.0", 343098, "ac1750b1787ebcf2a968a4b61610c6dced13c83545b93f075f6af5f533ac2756", "4cbdcb02e277a083fc853b0869fe387cc810ec525d4e6e54bcf98d39fd7938f3"),
        new("1.1.0", 65625, "8c3bb1bf45ac1e1244ad4c45cd4fa09a6b7110d3b0aee3dd1717e738abe25cbe", "e913688090a3efac0df1fc39bc63f65eb60596f7a354ee68316da92c8b75f97b"),
        new("2.0.0", 24577, "e06c930eb015f7de4471e2f41382cf7d4a96d6c4fd8739e8067fcabf0dfc3949", "00a356103c38c7282b5db136373ba9974b9088652d9f71eab959e0cff442ac2e"),
        new("2.1.0", 35601, "f42af0773ee70e3173ecb3f2d46d83e77710a57fb25b9c10c272f9c86c019f25", "123ad7f86471348b0bf32d6bdf77d8bc890c3f378e1fe0820515c225c241c830"),
        new("2.2.0", 44788, "d3a3e12aaff054847060848f088d99de897d219d86be0d1d7fdf2030ddbb3d91", "8bd713b81244d0afc20f4969acaa68819195cbf973b5a16d6234e4c8f815410c"),
    ];

    [Test]
    public async Task EveryReleasedSectionStillStartsWithWhatItSaidWhenItWasSealed()
    {
        var sections = await SectionsAsync();
        var broken = new List<string>();

        foreach (var seal in Sealed)
        {
            if (!sections.TryGetValue(seal.Version, out var text))
            {
                broken.Add($"{seal.Version}: sealed, and no changelog has such a section");
            }
            else if (Explain(seal, text) is { } complaint)
            {
                broken.Add(complaint);
            }
        }

        await Assert.That(string.Join(Environment.NewLine, broken)).IsEmpty();
    }

    /// <summary>The newest section is the one a sweep reaches first, so a version without a seal is red too.</summary>
    [Test]
    public async Task EveryReleasedSectionIsSealed()
    {
        var sections = await SectionsAsync();
        var unsealed = sections
            .Where(section => Sealed.All(seal => seal.Version != section.Key))
            .Select(section => $"no seal: add {Resealed(section.Key, section.Value)}");

        await Assert.That(string.Join(Environment.NewLine, unsealed)).IsEmpty();
        await Assert.That(sections.Count).IsGreaterThan(1);
    }

    /// <summary>
    /// A cut that moves to another day changes the heading of a sealed section, and has to be sealed
    /// anew in the same commit. Everything else has to be put back, so the two messages differ.
    /// </summary>
    [Test]
    public async Task ADateSetAtTheCutIsReportedAsAHeadingRatherThanAsARewrite()
    {
        var sections = await SectionsAsync();
        var seal = Sealed.Single(entry => entry.Version is "1.0.0");
        var real = sections[seal.Version];

        await Assert.That(Explain(seal, real)).IsNull();

        // Made from the real heading, so that it differs from it whatever day that is.
        var heading = FirstLine(real);
        var otherHeading = heading[..^1] + (heading[^1] is '1' ? '2' : '1');

        await Assert.That(Explain(seal, otherHeading + real[heading.Length..])!).Contains("HEADING LINE").And.Contains(otherHeading);
        await Assert.That(Explain(seal, real[..2000] + "x" + real[2001..])!).Contains("REWRITTEN");
        await Assert.That(Explain(seal, real[..(seal.Characters - 1)])!).Contains("TRUNCATED");
        await Assert.That(Explain(seal, real + "One more line." + Environment.NewLine)).IsNull();
    }

    private static string? Explain(Seal seal, string text)
    {
        if (text.Length < seal.Characters)
        {
            return $"{seal.Version}: TRUNCATED -- {text.Length} characters where {seal.Characters} were sealed. Put the missing part back.";
        }

        var prefix = text[..seal.Characters];

        if (Digest(prefix) == seal.Sha256)
        {
            return null;
        }

        return Digest(Body(prefix)) == seal.BodySha256
            ? $"{seal.Version}: only the HEADING LINE changed, now '{FirstLine(prefix)}'. When the day of the release moved, seal it anew in the same commit: {Resealed(seal.Version, text)}"
            : $"{seal.Version}: REWRITTEN -- the first {seal.Characters} characters are not what they were. Put them back; if the change is meant, seal it anew: {Resealed(seal.Version, text)}";
    }

    private static string Resealed(string version, string text) =>
        string.Create(CultureInfo.InvariantCulture, $"new(\"{version}\", {text.Length}, \"{Digest(text)}\", \"{Digest(Body(text))}\")");

    private static string Body(string text) => text[Math.Min(text.Length, FirstLine(text).Length + 1)..];

    private static string FirstLine(string text) => text.Split('\n', 2)[0];

    private static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The sections of the released versions, each from its heading to the next one. A version that stands twice throws.</summary>
    private static async Task<Dictionary<string, string>> SectionsAsync()
    {
        var sections = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in RepositoryLayout.Changelogs)
        {
            var changelog = (await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, file))).ReplaceLineEndings("\n");
            var headings = VersionHeading().Matches(changelog);

            for (var index = 0; index < headings.Count; index++)
            {
                var end = index + 1 < headings.Count ? headings[index + 1].Index : changelog.Length;

                sections.Add(headings[index].Groups["version"].Value, changelog[headings[index].Index..end]);
            }
        }

        sections.Remove("Unreleased");

        return sections;
    }

    [GeneratedRegex(@"^## \[(?<version>[^\]]+)\]", RegexOptions.Multiline)]
    private static partial Regex VersionHeading();
}
