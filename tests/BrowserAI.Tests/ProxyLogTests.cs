// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.RegularExpressions;

namespace BrowserAI.Tests;

/// <summary>
/// No two log events of one class share an id, and no retired id is in use: a saved log query is
/// written against the id.
/// </summary>
/// <remarks>
/// The retired ids are read from the <c>RETIRED-EVENT-IDS:</c> line in the comment of the class that
/// retired them, so there is one list and not two. The scan cannot know that an id ever shipped with
/// another meaning, so putting it on that line stays a person's work.
/// </remarks>
internal sealed class ProxyLogTests
{
    /// <summary>The spelling the scan looks for, split so that this file does not match its own scan.</summary>
    private const string EventIdSpelling = "Event" + "Id";

    private static readonly Regex ClassDeclaration =
        new(@"^\s*(?:internal|public|private)?\s*(?:static\s+)?(?:sealed\s+)?partial\s+class\s+(?<name>\w+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MemberDeclaration =
        new(@"partial\s+void\s+(?<name>\w+)\s*\(",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RetiredMarker =
        new(@"RETIRED-" + "EVENT" + @"-IDS:\s*(?<ids>[0-9,\s]+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>One declared log event, and where it was declared.</summary>
    private sealed record Event(string File, string Class, int Id, string Member, int Line);

    [Test]
    public async Task EveryLogEventIdIsUniqueInItsClassAndNoRetiredIdIsInUse()
    {
        var events = new List<Event>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            events.AddRange(EventsIn(Relative(file), await RepositoryLayout.ReadCodeAsync(file)));
        }

        // The control: a scan that finds nothing also finds no duplicates.
        await Assert.That(events.Count).IsGreaterThanOrEqualTo(14);
        await Assert.That(events.Select(e => e.Class).Distinct().Count()).IsGreaterThanOrEqualTo(2);

        await Assert.That(string.Join(Environment.NewLine, Duplicates(events))).IsEmpty();

        // The ids of four digits are given out over the whole product, so that a reader finds one event by them.
        await Assert.That(events.Count(static e => e.Id > 999)).IsGreaterThan(50);
        await Assert.That(string.Join(Environment.NewLine, Duplicates([.. events.Where(static e => e.Id > 999).Select(static e => e with { Class = "the product" })]))).IsEmpty();

        // The raw text and not RepositoryLayout.ReadCodeAsync, which blanks the comment lines that hold
        // the marker. Per class, because an id belongs to the class that declares it.
        var retired = new Dictionary<string, List<int>>(StringComparer.Ordinal);

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            foreach (var (type, ids) in RetiredIn(await File.ReadAllTextAsync(file.FullName)))
            {
                retired[type] = ids;
            }
        }

        // The control: a marker that cannot be read would leave this empty, and every reuse would pass.
        await Assert.That(retired.ContainsKey("ProxyLog"))
            .IsTrue()
            .Because("ProxyLog has the retired ids 10, 11 and 12 and must carry the marker line this test reads them from");

        await Assert.That(retired.ContainsKey("ClientLivenessLog"))
            .IsTrue()
            .Because("ClientLivenessLog has the retired id 76 and must carry the marker line this test reads it from");

        await Assert.That(retired.TryGetValue("StartupLog", out var startup) && startup.Contains(8))
            .IsTrue()
            .Because("StartupLog has the retired id 8, the installer exit, and must carry the marker line this test reads it from");

        var reused = events
            .Where(e => retired.TryGetValue(e.Class, out var ids) && ids.Contains(e.Id))
            .Select(e => $"{e.File}({e.Line}): {e.Class}.{e.Member} uses {EventIdSpelling} {e.Id}, which that class's own"
                + " retired marker says is retired and not to be reused. An id is a key somebody's saved log query may"
                + " still be written against, so a retired one reassigned makes an old query answer about a new event."
                + " Give the event a free id, or -- if the reuse is deliberate -- say so in that comment and take it off the marker.")
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, reused)).IsEmpty();

        // The controls in both directions, on source of their own, because the real tree only ever says
        // "nothing found".
        const string CleanSource = """
            internal static partial class SyntheticLog
            {
                [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "one")]
                public static partial void One(ILogger logger);

                [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "two")]
                public static partial void Two(ILogger logger);
            }
            """;

        var clean = EventsIn("synthetic.cs", CleanSource);

        await Assert.That(clean.Count).IsEqualTo(2);
        await Assert.That(Duplicates(clean)).IsEmpty();

        // A duplicate is caught.
        var collided = EventsIn("synthetic.cs", CleanSource.Replace(
            $"{EventIdSpelling} = 2", $"{EventIdSpelling} = 1", StringComparison.Ordinal));

        await Assert.That(collided.Count).IsEqualTo(2);
        await Assert.That(Duplicates(collided)).IsNotEmpty();

        // The same id in another class is no collision.
        var twoClasses = EventsIn("synthetic.cs", CleanSource + Environment.NewLine + CleanSource.Replace(
            "SyntheticLog", "OtherSyntheticLog", StringComparison.Ordinal));

        await Assert.That(twoClasses.Count).IsEqualTo(4);
        await Assert.That(Duplicates(twoClasses)).IsEmpty();

        // The marker line is read with its class.
        const string Marker = "// RETIRED-" + "EVENT" + "-IDS: ";

        var parsed = RetiredIn($"internal static partial class SyntheticLog\n{{\n    {Marker}10, 11, 12\n}}");

        await Assert.That(parsed.Count).IsEqualTo(1);
        await Assert.That(parsed[0].Class).IsEqualTo("SyntheticLog");
        await Assert.That(parsed[0].Ids).IsEquivalentTo([10, 11, 12]);

        // Only the marker line is read and never the prose around it, which may name an id that is in use.
        await Assert.That(RetiredIn("// EVENT IDS 10, 11 AND 16 ARE RETIRED")).IsEmpty();
        await Assert.That(retired["ProxyLog"].Contains(16)).IsFalse();

        // Two markers in one file belong to their own classes.
        var twoMarkers = RetiredIn(
            $"internal static partial class OneLog\n{{\n    {Marker}1, 2\n}}\n"
            + $"internal static partial class TwoLog\n{{\n    {Marker}3\n}}");

        await Assert.That(twoMarkers.Count).IsEqualTo(2);
        await Assert.That(twoMarkers[0].Class).IsEqualTo("OneLog");
        await Assert.That(twoMarkers[1].Class).IsEqualTo("TwoLog");
        await Assert.That(twoMarkers[1].Ids).IsEquivalentTo([3]);
    }

    /// <summary>Every log event a text declares, with its enclosing class.</summary>
    private static List<Event> EventsIn(string file, string code)
    {
        var lines = code.Split('\n');
        var found = new List<Event>();
        var enclosing = "(none)";

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];

            if (ClassDeclaration.Match(line) is { Success: true } declaration)
            {
                enclosing = declaration.Groups["name"].Value;
            }

            var marker = line.IndexOf($"{EventIdSpelling} = ", StringComparison.Ordinal);

            if (marker < 0)
            {
                continue;
            }

            var digits = new string([.. line[(marker + EventIdSpelling.Length + 3)..].TakeWhile(char.IsAsciiDigit)]);

            if (!int.TryParse(digits, CultureInfo.InvariantCulture, out var id))
            {
                continue;
            }

            // The method is some lines below the attribute, which can span several.
            var member = "(unnamed)";

            for (var j = i + 1; j < Math.Min(i + 12, lines.Length); j++)
            {
                if (MemberDeclaration.Match(lines[j]) is { Success: true } declared)
                {
                    member = declared.Groups["name"].Value;
                    break;
                }
            }

            found.Add(new Event(file, enclosing, id, member, i + 1));
        }

        return found;
    }

    /// <summary>One line per id that one class declares twice, naming both places.</summary>
    private static List<string> Duplicates(IReadOnlyList<Event> events) =>
    [
        .. events
            .GroupBy(e => (e.Class, e.Id))
            .Where(g => g.Count() > 1)
            .Select(g =>
                $"{g.Key.Class} declares {EventIdSpelling} {g.Key.Id} {g.Count()} times -- "
                + string.Join(", ", g.Select(e => $"{e.Member} at {e.File}({e.Line})"))
                + ". An id identifies an event to whoever reads the log, so two events under one id make a saved query ambiguous."),
    ];

    /// <summary>The ids each marker line names, with the class it stands in.</summary>
    private static List<(string Class, List<int> Ids)> RetiredIn(string code)
    {
        var lines = code.Split('\n');
        var found = new List<(string, List<int>)>();
        var enclosing = "(none)";

        foreach (var line in lines)
        {
            if (ClassDeclaration.Match(line) is { Success: true } declaration)
            {
                enclosing = declaration.Groups["name"].Value;
            }

            if (RetiredMarker.Match(line) is not { Success: true } marker)
            {
                continue;
            }

            found.Add((enclosing, [.. marker.Groups["ids"].Value
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => int.Parse(part, CultureInfo.InvariantCulture))]));
        }

        return found;
    }

    private static string Relative(FileInfo file) =>
        Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName);
}
