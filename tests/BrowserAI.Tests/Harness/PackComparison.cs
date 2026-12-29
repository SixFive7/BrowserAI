// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Compares two packs of one publish, the suite's and the one under the shipping names, entry by entry.
/// </summary>
internal static class PackComparison
{
    /// <summary>The embedded execution stub, whose base name follows the pack's title.</summary>
    private static readonly Regex StubEntryName =
        new(@"(?<dir>^|.*/)[^/]+_ExecutionStub\.exe$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The part of a package that lists one content type per extension.</summary>
    private const string ContentTypesPart = "[Content_Types].xml";

    /// <summary>One <c>Default</c> or <c>Override</c> declaration.</summary>
    private static readonly Regex ContentTypeDeclaration =
        new(@"<(?:Default|Override)\b[^>]*/?>", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The strings whose presence allows an entry to differ between the two packs.</summary>
    /// <remarks>
    /// The shipping title is not one of them: every binary carries it, so it would allow every difference.
    /// </remarks>
    private static readonly string[] Licensed =
    [
        ReleaseLayout.PackId,
        ReleaseLayout.TestPackId,
        ReleaseLayout.TestPackTitle,
    ];

    /// <summary>Every entry of one package, keyed on its name with the id removed.</summary>
    /// <remarks>
    /// Two entries that come to one name are refused. The second would take the place of the first, and
    /// nothing would compare the first any more.
    /// </remarks>
    /// <param name="package">The package.</param>
    /// <param name="id">The id it was packed under.</param>
    /// <returns>The bytes of every entry.</returns>
    public static async Task<Dictionary<string, byte[]>> EntriesAsync(string package, string id)
    {
        using var archive = await ZipFile.OpenReadAsync(package);

        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var namedBy = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var entry in archive.Entries)
        {
            var name = NormaliseEntryName(entry.FullName, id);

            if (!namedBy.TryAdd(name, entry.FullName))
            {
                throw new InvalidDataException(
                    $"{Path.GetFileName(package)} holds '{namedBy[name]}' and '{entry.FullName}', which are both '{name}' without the pack's own names, so only one of them would be compared");
            }

            await using var stream = await entry.OpenAsync();
            using var bytes = new MemoryStream();

            await stream.CopyToAsync(bytes);
            entries[name] = bytes.ToArray();
        }

        return entries;
    }

    /// <summary>
    /// An entry's name without the two things that may differ between the packs: the pack id and the
    /// stub's base name.
    /// </summary>
    /// <remarks>
    /// Velopack 1.2.158 names the stub in the package after the pack's title. Only that one entry is
    /// renamed: taking the shipping title out of every name would give two binaries one key. The bytes are
    /// still compared.
    /// </remarks>
    public static string NormaliseEntryName(string name, string id)
    {
        ArgumentNullException.ThrowIfNull(name);

        return StubEntryName.Replace(name.Replace(id, "<id>", StringComparison.Ordinal), "${dir}<stub>_ExecutionStub.exe");
    }

    /// <summary>Whether two content-types parts declare the same things, in any order.</summary>
    public static bool SameDeclarations(byte[] left, byte[] right)
    {
        static List<string> declarations(byte[] bytes) =>
        [
            .. ContentTypeDeclaration
                .Matches(Encoding.UTF8.GetString(bytes))
                .Select(match => match.Value)
                .Order(StringComparer.Ordinal),
        ];

        var a = declarations(left);
        var b = declarations(right);

        // Two empty reads are not "the same".
        return a.Count > 0 && a.SequenceEqual(b, StringComparer.Ordinal);
    }

    /// <summary>
    /// Compares two packages' entries: how many differ, and which of those mention none of
    /// <see cref="Licensed"/>.
    /// </summary>
    public static (int Differing, List<string> Offenders) Compare(
        Dictionary<string, byte[]> left,
        Dictionary<string, byte[]> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        var differing = 0;
        var offenders = new List<string>();

        foreach (var (name, bytes) in left.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (!right.TryGetValue(name, out var other) || bytes.AsSpan().SequenceEqual(other))
            {
                continue;
            }

            // `vpk` writes one declaration per extension in the order it first meets them, and the suite's
            // stub, `BrowserAI (suite)_ExecutionStub.exe`, sorts elsewhere. So the order depends on the title.
            // The set is still compared.
            if (name is ContentTypesPart && SameDeclarations(bytes, other))
            {
                continue;
            }

            differing++;

            if (!Array.Exists(Licensed, text => Mentions(bytes, text) || Mentions(other, text)))
            {
                offenders.Add(
                    $"{name} differs ({bytes.Length} vs {other.Length} bytes) and neither copy mentions any of"
                    + $" '{string.Join("', '", Licensed)}', so the two packs did not come from one publish");
            }
        }

        return (differing, offenders);
    }

    /// <summary>Whether some bytes carry a string, in UTF-8 or in UTF-16.</summary>
    public static bool Mentions(byte[] bytes, string text) =>
        bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0
        || bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text)) >= 0;
}
