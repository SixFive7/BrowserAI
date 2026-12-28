// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Every relative Markdown link in the repository points at something that
/// exists -- in the prose, in the scripts, and in the XML doc comments that make
/// up most of this product's design record.
/// </summary>
/// <remarks>
/// <para>
/// <b>It is a real failure and not a hypothetical one.</b> Measured 2026-08-17
/// at <c>01b0910</c>: of 151 relative Markdown links in the tracked <c>.cs</c>
/// files, <b>91 did not resolve</b> -- every one the same defect, a file three
/// directories below the root writing <c>../../</c> where <c>../../../</c> is
/// required. They spanned nine directories and 42 files and no build, no test
/// and no review had ever reported one of them.
/// </para>
/// <para>
/// <b>Why it survived a suite of 396 tests: the scans read code, and a link
/// lives in a comment.</b> <see cref="RepositoryLayout.ReadCodeAsync"/> blanks
/// comment-only lines deliberately, so that writing down why a rule exists does
/// not violate the rule -- and every scan in this suite used it. A cross
/// reference on a <c>///</c> line was invisible to all of them by construction.
/// <b>So this test reads the raw file text, and must go on doing so.</b>
/// <see cref="TheScanReadsRawTextAndNotCode"/> fails if anyone routes it
/// through the comment-stripping reader, because that change would leave every
/// assertion here passing and the corpus nearly empty.
/// </para>
/// <para>
/// <b>Written before the documentation restructure, not after.</b> That
/// restructure moved and deleted several hundred kilobytes of build-session
/// narrative -- the whole implementation plan, its index, a work list that was
/// mostly closed items, and the log of the first release run. Until this existed
/// there was no way to tell a link the restructure broke from one that had been
/// broken all along, because nothing counted either.
/// </para>
/// <para>
/// <b>The <c>#anchor</c> half is checked too, since 2026-08-18</b>, and the
/// honesty of the gap that used to be stated here bought nothing.
/// <i>Previously: "Resolving one means reproducing the heading-to-slug rule of
/// whichever renderer is reading, and a wrong slug rule would report failures
/// that are not real -- which is the one outcome worse than the gap."</i> What
/// happened instead is that a documentation restructure retitled four headings
/// and moved <b>53 anchored links across 20 files, four of them under
/// <c>src\</c></b>. Not one would have gone red. They were found and repaired by
/// hand, which is the mechanism this repository exists to replace.
/// <see cref="EveryLinkFragmentResolvesToAHeadingThatExists"/> is that half, and
/// <see cref="TheSlugRuleIsTheOneGitHubApplies"/> is what keeps the fear above
/// from coming true -- the slug rule is asserted against worked examples and
/// not trusted.
/// </para>
/// </remarks>
internal sealed partial class DocumentationLinkTests
{
    /// <summary>
    /// Extensions this repository tracks no file of, so a link naming one cannot
    /// be a link into this tree.
    /// </summary>
    /// <remarks>
    /// <para>
    /// There is exactly one such target today and it is not a link at all:
    /// <c>LosslessPassthroughTests</c> holds <c>[Screenshot](café.png)</c> inside
    /// a JSON string literal, as a tool result being passed through unaltered.
    /// It is a link in somebody else's document that this repository is
    /// forbidden to rewrite, which is the whole point of the test carrying it.
    /// </para>
    /// <para>
    /// <b><see cref="TheAssetExclusionHidesNothing"/> is what keeps this list
    /// from becoming a hiding place.</b> It asserts the repository still tracks
    /// no file of any of these kinds -- so the exclusion is vacuous, and the day
    /// somebody adds an image, that test goes red and this list must lose the
    /// entry instead of quietly excusing a real broken link.
    /// </para>
    /// </remarks>
    private static readonly string[] NotThisRepositorysKind =
        [".png", ".jpg", ".jpeg", ".gif", ".svg", ".ico", ".bmp", ".webp", ".zip", ".exe", ".dll", ".pdf"];

    /// <summary>
    /// Where a hand-written file can live. Used only by
    /// <see cref="TheAssetExclusionHidesNothing"/>, which must look wider than
    /// the link scan does: an image would be committed beside the prose that
    /// shows it, not necessarily into a directory the scan already reads.
    /// </summary>
    private static readonly string[] HandWrittenDirectories =
        ["src", "tests", "build", "docs", "internals/kb", "assets", ".claude", ".github"];

    [Test]
    public async Task EveryRelativeLinkResolvesToSomethingThatExists()
    {
        var offenders = new List<string>();

        foreach (var (file, line, number, target) in await LinksAsync())
        {
            var resolved = Path.GetFullPath(Path.Combine(file.DirectoryName!, target.Replace('/', Path.DirectorySeparatorChar)));

            if (File.Exists(resolved) || Directory.Exists(resolved))
            {
                continue;
            }

            // The offender list IS the message: path, line and target, which is
            // everything needed to fix one without opening anything.
            offenders.Add(
                $"{Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName)}:{number}: '{target}' does not exist"
                + $" -- {line.Trim()}");
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    [Test]
    public async Task EveryLinkFragmentResolvesToAHeadingThatExists()
    {
        var offenders = new List<string>();
        var anchorsOf = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var resolved = 0;
        var fromCode = 0;
        var withinOneDocument = 0;

        foreach (var (file, line, number, path, fragment) in await FragmentsAsync())
        {
            FileInfo document;

            if (path.Length is 0)
            {
                // A same-file fragment resolves against the document it is
                // written in -- and a file with no headings has nothing for it to
                // resolve to, so one in a .cs or a .ps1 is reported and not
                // waved through. There are none today; this is the rule with no
                // hiding place in it, not an exception waiting to be
                // added.
                if (!IsMarkdown(file))
                {
                    offenders.Add(Offence(file, number, line, $"'#{fragment}' is a same-file fragment in a file that has no headings"));
                    continue;
                }

                document = file;
                withinOneDocument++;
            }
            else
            {
                document = new FileInfo(Path.GetFullPath(Path.Combine(file.DirectoryName!, path.Replace('/', Path.DirectorySeparatorChar))));

                // A fragment on something that is not Markdown is somebody
                // else's rule -- GitHub's `Program.cs#L42` line anchors are the
                // real case. This repository writes none, and guessing at one
                // would be the wrong-slug-rule failure in a second form.
                if (!IsMarkdown(document))
                {
                    continue;
                }

                // A target that does not exist is EveryRelativeLinkResolves...'s
                // to report, and reporting it twice would have one fix clear two
                // offender lists.
                if (!document.Exists)
                {
                    continue;
                }

                fromCode += file.Extension is ".cs" ? 1 : 0;
            }

            if (!anchorsOf.TryGetValue(document.FullName, out var anchors))
            {
                anchors = await AnchorsAsync(document);
                anchorsOf[document.FullName] = anchors;
            }

            resolved++;

            if (!anchors.Contains(fragment))
            {
                // The offender list IS the message, as above -- and the nearest
                // surviving heading is what turns "this is wrong" into "this is
                // what it was renamed to".
                var nearest = anchors
                    .Where(anchor => anchor.StartsWith(fragment[..Math.Min(fragment.Length, 12)], StringComparison.Ordinal))
                    .Take(3)
                    .ToList();

                offenders.Add(Offence(
                    file,
                    number,
                    line,
                    $"'{Path.GetRelativePath(RepositoryLayout.Root.FullName, document.FullName)}#{fragment}' names no heading"
                    + (nearest.Count is 0 ? string.Empty : $" -- nearest: {string.Join(", ", nearest)}")));
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // Not vacuous, and not vacuous in each half separately. Re-measured
        // 2026-08-18 by the procedure below to **568 fragments -- 512 across
        // documents, 56 within one, and 76 of the 512 written in a `.cs` doc
        // comment** (previously "556: 501, 55, and 77", and "554: 500, 54, and
        // 76" before that, both earlier the same day). That half is the one no
        // renderer ever displays and the one the retitling incident broke four
        // of.
        //
        // ⚠️ **The `.cs` figure went 77 → 76 and no `.cs` file in this change
        // set gained or lost a fragment link**, checked file by file against
        // HEAD. The cause is not established and is deliberately not guessed at;
        // the number above is what the scan returned. The total is separately
        // asserted against the sentence in `AGENTS.md` by
        // `RecordedCountTests.TheFragmentCountInClaudeMdIsWhatTheScanFinds`, so
        // it is now a red build and not a stamp somebody has to remember. The floors are a long way under
        // these numbers on purpose: they exist to catch a narrowing that empties
        // the scan, not to pin counts that move whenever a document is written.
        //
        // ⚠️ These three are MEASURED, never derived from the last figure by
        // counting the links in a diff. Re-establish by temporarily asserting
        // `IsEqualTo(-1).Because($"{resolved} {fromCode} {withinOneDocument}")`
        // and running this test alone; the failure prints all three. Adjusting
        // them by arithmetic would make a stamp that reads exactly like a
        // measurement and is not one.
        //
        // ⚠️ Those three numbers are what found the prune defect recorded on
        // RepositoryLayout.NotOursAtTheRoot: this scan counted 552 where a
        // script counting the same corpus outside the suite counted 554, and the
        // gap was two files nothing in the suite could see. A count that nobody
        // compares against a second, independent count is not evidence.
        await Assert.That(resolved).IsGreaterThan(300);
        await Assert.That(fromCode).IsGreaterThan(20);
        await Assert.That(withinOneDocument).IsGreaterThan(20);
    }

    [Test]
    [Arguments("The scope boundary", "the-scope-boundary")]
    // ⚠️ THIS ONE KEEPS ITS EM DASH ON PURPOSE, and is the reason the
    // 2026-09-23 dash sweep has a named exception. What it pins is that GitHub
    // DROPS the character instead of hyphenating it -- the branch of the rule
    // that made 105 anchors move when the prose was swept. Rewriting it to two
    // hyphens would leave that branch unexercised, which is the only thing this
    // worked example is for. *(It mirrored AGENTS.md's own heading until that
    // sweep; the heading is ASCII now and this example is no longer a quotation
    // of it.)*
    [Arguments("BrowserAI — working instructions", "browserai--working-instructions")]
    [Arguments("Install → update → rollback, end to end", "install--update--rollback-end-to-end")]
    [Arguments("7. `ApplyUpdatesAndRestart(null)` as a bare restart", "7-applyupdatesandrestartnull-as-a-bare-restart")]
    [Arguments("**Bold**, *italic* and `code`", "bold-italic-and-code")]
    [Arguments("A [linked](https://example.invalid) word", "a-linked-word")]
    [Arguments("Under_scores and hyphen-ated", "under_scores-and-hyphen-ated")]
    [Arguments("Trailing spaces   ", "trailing-spaces")]
    [Arguments("<b>Inline HTML</b> vanishes", "inline-html-vanishes")]
    [Arguments("`Setup.exe -- <args>` hangs forever", "setupexe----args-hangs-forever")]
    public async Task TheSlugRuleIsTheOneGitHubApplies(string heading, string expected)
    {
        // The fear this file used to state -- "a wrong slug rule would report
        // failures that are not real" -- is answered here and not by
        // confidence. Every case is a heading this repository actually carries
        // or a shape one of them is made of, and the two-hyphen answers are the
        // ones a hand-written rule gets wrong: an em-dash and an arrow are
        // dropped as characters while the spaces on either side of them each
        // still become a hyphen.
        await Assert.That(MarkdownAnchor.Slug(heading)).IsEqualTo(expected);
    }

    [Test]
    public async Task RepeatedHeadingsGetTheSuffixGitHubGivesThem()
    {
        // CHANGELOG.md carries "Added", "Changed" and "Fixed" once per release,
        // so this is not a hypothetical rule: without the suffix every link into
        // the second one of a pair would resolve to the first, and the check
        // would pass while pointing at the wrong section.
        var anchors = AnchorsIn(["## Fixed", "text", "## Fixed", "text", "## Fixed", "```", "## Fenced", "```", "#Nothashheading", "## <a id=\"pinned\"></a>Explicit"]);

        await Assert.That(anchors.Contains("fixed")).IsTrue();
        await Assert.That(anchors.Contains("fixed-1")).IsTrue();
        await Assert.That(anchors.Contains("fixed-2")).IsTrue();
        await Assert.That(anchors.Contains("fixed-3")).IsFalse();

        // A heading inside a fenced block is a heading in an example, not a
        // heading -- nothing links to it and nothing may resolve to it.
        await Assert.That(anchors.Contains("fenced")).IsFalse();

        // A hash with no space after it is not a heading either.
        await Assert.That(anchors.Contains("nothashheading")).IsFalse();

        // An explicit HTML anchor is honoured, because GitHub honours it. This
        // repository writes none today -- it is here so that writing the first
        // one is not a red build.
        await Assert.That(anchors.Contains("pinned")).IsTrue();
        await Assert.That(anchors.Contains("explicit")).IsTrue();
    }

    [Test]
    public async Task TheScanReadsRawTextAndNotCode()
    {
        // The defect this file exists for lived entirely on comment-only lines.
        // Routing the scan through ReadCodeAsync -- the reader every other scan
        // in this suite uses, and the obvious thing for a later editor to
        // "tidy" it into -- would blank those lines and leave the assertion
        // above passing over almost nothing.
        //
        // So: count the links the raw text carries, count what survives the
        // comment-stripping reader, and require the first to be far larger. It
        // is not a ratio anybody tuned; on 2026-08-17 it was 1413 against 4.
        //
        // Corrected 2026-08-17 (previously IsGreaterThan(1000)). The
        // documentation restructure deleted the whole implementation plan, and
        // the corpus went 1413 -> 725 in one commit -- so the floor was
        // measuring the plan and not the corpus this guards. The number is
        // deliberately a long way under 725: it exists to catch a narrowing that
        // empties the scan, not to pin a count that legitimately moves whenever
        // a document is added or retired. The RATIO below is the real
        // assertion, and it is untouched.
        var raw = (await LinksAsync()).Count;

        var throughTheCodeReader = 0;
        foreach (var file in RepositoryLayout.LinkBearingFiles.Where(file => file.Extension is ".cs"))
        {
            throughTheCodeReader += MarkdownLink().Count(await RepositoryLayout.ReadCodeAsync(file));
        }

        await Assert.That(raw).IsGreaterThan(500);
        await Assert.That(throughTheCodeReader * 10).IsLessThan(raw);
    }

    [Test]
    public async Task TheScanCoversEveryKindOfFileThatCarriesALink()
    {
        // A scan looking at four files proves nothing, and the enumeration
        // narrowing is a change that otherwise leaves every assertion here
        // green. Each clause below is a kind of file that carried at least one
        // of the 91 broken links or the prose they pointed at.
        var scanned = RepositoryLayout.LinkBearingFiles;

        await Assert.That(scanned.Count).IsGreaterThan(150);
        await Assert.That(scanned.Any(file => file.Extension is ".md")).IsTrue();
        await Assert.That(scanned.Any(file => file.Extension is ".cs")).IsTrue();
        await Assert.That(scanned.Any(file => file.Extension is ".ps1")).IsTrue();

        // Both halves of the tree, and the repository root, which is where the
        // charter and this file's own instructions live.
        var relative = scanned
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName))
            .ToList();

        await Assert.That(relative.Any(path => path.StartsWith("src" + Path.DirectorySeparatorChar, StringComparison.Ordinal))).IsTrue();
        await Assert.That(relative.Any(path => path.StartsWith("tests" + Path.DirectorySeparatorChar, StringComparison.Ordinal))).IsTrue();
        await Assert.That(relative.Any(path => !path.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal))).IsTrue();

        // ⚠️ AND NOTHING OF OURS IS MISSING, checked against a second
        // enumeration that reaches the tree by a different route. Added
        // 2026-08-18, after the prune list -- which matched a directory NAME at
        // any depth, case-insensitively -- quietly took src\BrowserAI\Artifacts\
        // out of every scan built on this walk, because the repository root has
        // an artifacts\ build-output directory. Five product source files, three
        // tests, no symptom. A prune reports nothing when it removes the wrong
        // thing, so the only defence is a second count that disagrees.
        var missing = RepositoryLayout.SourceAndScriptFiles
            .Select(file => file.FullName)
            .Except(scanned.Select(file => file.FullName), StringComparer.OrdinalIgnoreCase)
            .Select(path => Path.GetRelativePath(RepositoryLayout.Root.FullName, path))
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();

        // And nothing that is not ours. A build-output tree carries copies of
        // this repository's own files, so a scan that reached one would report
        // an offender nobody can fix and pass again after the next clean.
        var notOurs = relative
            .Where(path => path.Split(Path.DirectorySeparatorChar)
                .Any(segment => segment is ".git" or ".work" or "payload" or "artifacts" or "bin" or "obj" or "node_modules"))
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, notOurs)).IsEmpty();
    }

    [Test]
    public async Task TheAssetExclusionHidesNothing()
    {
        // NotThisRepositorysKind is justified by a fact about the tree, not by
        // taste, so the fact is asserted, not remembered.
        //
        // ⚠️ THE FACT CHANGED ON 2026-09-16 AND THE OLD ONE HAD ALREADY GONE
        // QUIET. It read "the repository tracks no file of these kinds", and its
        // own comment said the day an image was committed this would go red.
        // It did not: `assets\BrowserAI.ico` was committed on 2026-09-15 and
        // this arm never saw it, because `assets` was not one of the directories
        // Walk() looks in. The claim was true of everywhere it looked and false
        // of the repository.
        //
        // What is asserted now is the property the exclusion actually needs:
        // every file of an excluded kind lives in `assets\`, and every
        // reference to one is resolved by
        // EveryAssetReferenceInTheProseResolvesToTheFileItNames. An asset
        // ANYWHERE ELSE is outside both, which is the hole this closes.
        var directory = "assets" + Path.DirectorySeparatorChar;

        var stray = RepositoryLayout.LinkBearingFiles
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName))
            .Concat(Walk())
            .Where(path => NotThisRepositorysKind.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .Where(path => !path.StartsWith(directory, StringComparison.OrdinalIgnoreCase))
            .Select(path => $"{path}: a file of a kind the link scan skips, outside the assets directory, where nothing resolves a reference to it")
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, stray)).IsEmpty();

        // And the place it excuses is a real one with things in it, so the
        // exemption above is narrow, not vacuous.
        var kept = Walk()
            .Count(path => path.StartsWith(directory, StringComparison.OrdinalIgnoreCase)
                && NotThisRepositorysKind.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));

        await Assert.That(kept).IsGreaterThan(3);
    }

    /// <summary>
    /// <b>Every reference to an asset in this repository's prose resolves to the
    /// file it names</b> -- Markdown's own image syntax, the plain links, and the
    /// HTML <c>src</c> and <c>href</c> attributes the prose uses for layout.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Added 2026-09-16, when this repository started carrying assets and
    /// showing one.</b> <see cref="NotThisRepositorysKind"/> takes every asset
    /// extension out of <see cref="EveryRelativeLinkResolvesToSomethingThatExists"/>,
    /// and that was safe for exactly as long as the tree held no asset. It holds
    /// five now -- an icon in three forms, its master and a social preview -- and
    /// <c>README.md</c> shows one of them at the top of the page, which is the
    /// first image this project has ever published. Without this arm the whole
    /// set was outside every check the suite makes: a rename would have broken
    /// the front page of the repository and nothing would have said so.
    /// </para>
    /// <para>
    /// <b>Markdown files only, and the line is principled, not
    /// convenient.</b> A <c>.md</c> file's link is a link. A <c>.cs</c> file's
    /// string literal is data -- <c>LosslessPassthroughTests</c> carries an
    /// upstream tool result naming a screenshot that this repository is forbidden
    /// to rewrite, and this file carries three controls of its own. Resolving
    /// those would be reading somebody else's document as though it were ours,
    /// which is the same mistake <see cref="OutsideCodeSpans"/> exists to avoid
    /// one layer down.
    /// </para>
    /// <para>
    /// <b>The HTML half is not decoration.</b> An image that has to sit BESIDE a
    /// heading cannot be written in Markdown at all -- there is no width, no
    /// height and no float in the syntax -- so the one image this repository
    /// publishes is an <c>&lt;img&gt;</c> tag, and a scan that read only the
    /// Markdown shape would have covered everything except the file it was
    /// written for.
    /// </para>
    /// <para>
    /// <b>Planted red before it was trusted</b>, by pointing <c>README.md</c> at
    /// a file one character away from the one that is there.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryAssetReferenceInTheProseResolvesToTheFileItNames()
    {
        // ⚠️ THE CONTROLS ARE BUILT AT RUN TIME FROM CHARACTER CONSTANTS, and
        // that is the same rule this file already keeps for its regex remarks:
        // a literal here that spelled a real reference would be read by this
        // very scan when it reaches this file -- and, unlike a `.cs` file, a
        // `.md` one is in the corpus. Written this way, no line below is a
        // reference to anything.
        const char Bang = '!';
        const char Quote = '"';

        using var scratch = await ScratchDirectory.CreateAsync("asset-references");

        var present = Path.Combine(scratch.Path, "there.png");
        await File.WriteAllBytesAsync(present, [0x89, 0x50, 0x4E, 0x47]);

        var document = Path.Combine(scratch.Path, "prose.md");

        await File.WriteAllTextAsync(
            document,
            $"{Bang}[shown](there.png)\n"
            + $"<img src={Quote}there.png{Quote} width={Quote}96{Quote}>\n"
            + "[the master](there.png)\n"
            + $"<a href={Quote}there.png{Quote}>a link</a>\n"
            + $"<source srcset={Quote}dark.png{Quote}>\n"
            + $"{Bang}[missing](gone.png)\n"
            + $"<img src={Quote}https://example.invalid/remote.png{Quote}>\n"
            + $"[prose](RepositoryLayout.cs) and `{Bang}[quoted](quoted.png)` stay out of it\n");

        var control = await AssetReferencesAsync(new FileInfo(document));

        // Four resolve, two do not, a dark picture among them, the absolute URL
        // is somebody else's, the ordinary prose link belongs to the other scan,
        // and the quoted one is not a reference at all.
        await Assert.That(control.Select(reference => reference.Target).Order(StringComparer.Ordinal))
            .IsEquivalentTo(["dark.png", "gone.png", "there.png", "there.png", "there.png", "there.png"]);

        var missed = Unresolved(control);

        await Assert.That(missed.Count).IsEqualTo(2);
        await Assert.That(missed[0]).Contains("dark.png");
        await Assert.That(missed[1]).Contains("gone.png");

        // ⚠️ THE QUOTED-RECORD FALLBACK, in both directions. A ledger is a
        // verbatim snapshot of a file that was written at the repository root,
        // so its references resolve from there as well as from beside it -- and
        // a reference that resolves from NEITHER is still an offender, which is
        // the half that would silently disappear if the fallback were a skip.
        await Assert.That(IsQuotedRecord(Path.Combine(
            RepositoryLayout.Root.FullName, "internals", "ledger", "a-session.md"))).IsTrue();
        await Assert.That(IsQuotedRecord(Path.Combine(
            RepositoryLayout.Root.FullName, "internals", "reviews", "a-review.md"))).IsFalse();

        var ledger = new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "internals", "ledger", "planted.md"));
        // One folder deeper than docs/, which has a README.md of its own since 2026-12-28.
        var prose = new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "docs", "guide", "planted.md"));

        // README.md is at the root, and neither file is beside one.
        await Assert.That(Resolves(ledger, "README.md")).IsTrue();
        await Assert.That(Resolves(prose, "README.md")).IsFalse();

        // And the root does not rescue a name that is nowhere.
        await Assert.That(Resolves(ledger, "no-such-file-anywhere.png")).IsFalse();

        // ---- and now the tree ----------------------------------------------
        var found = new List<(FileInfo File, string Line, int Number, string Target)>();

        foreach (var file in RepositoryLayout.LinkBearingFiles.Where(IsMarkdown))
        {
            found.AddRange(await AssetReferencesAsync(file));
        }

        await Assert.That(string.Join(Environment.NewLine, Unresolved(found))).IsEmpty();

        // Not vacuous. The front page's own icon is one of these, so a scan that
        // found nothing would be a scan that stopped reading and not a tree
        // with nothing in it.
        await Assert.That(found.Count).IsGreaterThan(4);
    }

    /// <summary>
    /// Every reference in one Markdown file that names a file in this repository
    /// and not a document: an image, an HTML attribute, or a link whose
    /// target is one of <see cref="NotThisRepositorysKind"/>.
    /// </summary>
    /// <param name="file">The Markdown file to read.</param>
    /// <returns>The file, the line, its 1-based number, and the target.</returns>
    private static async Task<List<(FileInfo File, string Line, int Number, string Target)>> AssetReferencesAsync(FileInfo file)
    {
        var found = new List<(FileInfo, string, int, string)>();
        var lines = await File.ReadAllLinesAsync(file.FullName);

        for (var index = 0; index < lines.Length; index++)
        {
            // RAW text with code spans blanked, for the reason on this class: a
            // reference somebody QUOTED is not a reference somebody MADE.
            var line = OutsideCodeSpans(lines[index]);

            var targets = ImageLink().Matches(line).Cast<Match>()
                .Concat(HtmlReference().Matches(line).Cast<Match>())
                .Select(match => match.Groups["target"].Value)
                .Concat(MarkdownLink().Matches(line).Cast<Match>()
                    .Select(match => match.Groups["target"].Value)
                    .Where(target => NotThisRepositorysKind.Contains(
                        Path.GetExtension(target.Split('#', 2)[0]), StringComparer.OrdinalIgnoreCase)));

            foreach (var target in targets.Distinct(StringComparer.Ordinal))
            {
                // An absolute URL is somebody else's to keep working, exactly as
                // it is for the link scan.
                if (Uri.TryCreate(target, UriKind.Absolute, out _) || target.StartsWith('#', StringComparison.Ordinal))
                {
                    continue;
                }

                found.Add((file, lines[index], index + 1, target.Split('#', 2)[0]));
            }
        }

        return found;
    }

    /// <summary>Which of a set of references name nothing that is there.</summary>
    /// <param name="references">What was found.</param>
    /// <returns>One message per reference that does not resolve.</returns>
    private static List<string> Unresolved(List<(FileInfo File, string Line, int Number, string Target)> references) =>
    [
        .. references
            .Where(reference => !Resolves(reference.File, reference.Target))
            .Select(reference => Offence(
                reference.File,
                reference.Number,
                reference.Line,
                $"'{reference.Target}' names a file that is not there")),
    ];

    /// <summary>
    /// Whether one reference names a file that is there, from where it is
    /// written.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Beside the file that carries it, and -- for a quoted record only -- from
    /// the repository root as well.</b> A document written in this tree points
    /// at its neighbours, and resolving it any other way would let a wrong path
    /// pass because something of that name happens to exist at the top.
    /// </para>
    /// <para>
    /// ⚠️ <b>A ledger is not written in this tree.</b> It is a verbatim snapshot
    /// of a file that was kept in the scratch directory at the repository root
    /// and is sealed against editing, so the paths quoted inside it mean what
    /// they meant where they were written -- <c>assets/icon-128.png</c> is the
    /// front page's icon and not a missing file beside the ledger. That is the
    /// same principle the remark on
    /// <see cref="EveryAssetReferenceInTheProseResolvesToTheFileItNames"/>
    /// already states about somebody else's document; what is new is that the
    /// document can be ours and still not be written from here. The check stays
    /// live either way: a reference that resolves from neither place is still
    /// reported, which is what the planted control below asserts.
    /// </para>
    /// </remarks>
    /// <param name="file">The file the reference is written in.</param>
    /// <param name="target">The reference's target, already stripped of any fragment.</param>
    /// <returns>Whether it names a file that exists.</returns>
    private static bool Resolves(FileInfo file, string target)
    {
        var relative = target.Replace('/', Path.DirectorySeparatorChar);

        if (File.Exists(Path.GetFullPath(Path.Combine(file.DirectoryName!, relative))))
        {
            return true;
        }

        return IsQuotedRecord(file.FullName)
            && File.Exists(Path.GetFullPath(Path.Combine(RepositoryLayout.Root.FullName, relative)));
    }

    /// <summary>
    /// Whether a path names a record this repository quotes and not a
    /// document it writes.
    /// </summary>
    /// <remarks>
    /// <b>One directory, named, not inferred.</b> Everything under
    /// <c>internals/ledger/</c> is a snapshot taken whole from somewhere else and
    /// never edited afterwards; nothing else in the tree has that property, and
    /// the day something does it gets named here on purpose instead of
    /// acquiring the exemption by where it happens to sit.
    /// </remarks>
    /// <param name="path">A full or relative path.</param>
    /// <returns>Whether it is a quoted record.</returns>
    private static bool IsQuotedRecord(string path) =>
        path.Replace('\\', '/').Contains("/internals/ledger/", StringComparison.OrdinalIgnoreCase);

    /// <summary>A Markdown image reference's target.</summary>
    /// <remarks>
    /// The exclamation mark is required and is the whole difference from
    /// <see cref="MarkdownLink"/>: a link to a document is that scan's, and an
    /// image is this one's whatever its extension.
    /// </remarks>
    [GeneratedRegex(@"!\[[^\]]*\]\((?<target>[^)\s]+)\)")]
    private static partial Regex ImageLink();

    /// <summary>
    /// An HTML <c>src</c>, <c>srcset</c> or <c>href</c> attribute's value.
    /// </summary>
    /// <remarks>
    /// <b>The attribute and not the tag</b>, because the tags that can carry
    /// one are not a closed set -- <c>img</c>, <c>a</c>, <c>source</c>,
    /// <c>image</c> -- and a scan anchored on a tag name is one tag away from
    /// seeing nothing. ⚠️ <b><c>srcset</c> since 2026-12-28</b>: the pages show a picture for
    /// a dark screen through <c>source srcset</c>, which this read past, so a dark picture that
    /// was not there would have gone unseen. One file for each attribute, as they are written here.
    /// </remarks>
    [GeneratedRegex(@"(?:src|srcset|href)\s*=\s*(?<quote>[\x22\x27])(?<target>[^\x22\x27]+)\k<quote>")]
    private static partial Regex HtmlReference();

    /// <summary>
    /// A line with every inline code span blanked, so that a link somebody
    /// <b>quoted</b> is not read as a link somebody <b>made</b>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Added 2026-08-26, and it is the same rule this class already rests
    /// on, one layer over.</b> The remarks above say the scan must read raw text
    /// and never <see cref="RepositoryLayout.ReadCodeAsync"/>, because writing
    /// down <i>why</i> a rule exists must not violate the rule. Quoting a link is
    /// the same act: <c>TODO.md</c> carries the verbatim text of an upstream
    /// feature request, and that text quotes upstream's own output --
    /// <c>`- [Snapshot](./page-2026-08-25T09-14-22-104Z.yml)`</c> -- as an example
    /// of the defect being reported. It is inside a code span, so no renderer
    /// treats it as a link, and this scan reported it as a broken one.
    /// </para>
    /// <para>
    /// <b>It loses no coverage, and that was measured, not argued.</b>
    /// Counted over the whole scanned corpus on 2026-08-26: <b>1,304</b> link
    /// targets raw, <b>1,300</b> after blanking, and all <b>four</b> of the
    /// difference are the same quoted example -- upstream's snapshot line, in
    /// <c>TODO.md</c>, in <c>README.md</c> and twice in this file. Not one real
    /// link in the tree is hidden. The pairing is what makes it safe: the pattern
    /// requires an opening and a closing backtick on the same line, so an
    /// unpaired one matches nothing and blanks nothing, and the pattern begins at
    /// the closing bracket and not the opening one -- so backticks around a
    /// link's <i>text</i>, which is the commonest shape in this repository's
    /// prose, sit entirely outside what it looks at. (Spelled in words and
    /// not shown, for the reason <see cref="MarkdownLink"/>'s own remark gives:
    /// a paragraph here that writes the shape out becomes an occurrence of it,
    /// and this one did -- the scan named this very line.) Blanking is by equal-length
    /// spaces so that every match index still lands in the raw line the offender
    /// message prints.
    /// </para>
    /// <para>
    /// ⚠️ <b>The first version of that measurement said five, and the fifth was
    /// real.</b> A line in <c>internals/DECISIONS.md</c> carried <b>25</b> backticks -- an
    /// odd number -- because a <b>lone carriage return</b> sat inside it where the
    /// two characters <c>\r</c> belonged, in the path
    /// <c>&lt;browsers root&gt;\reinstall.lock</c>. That split the line, left one
    /// half with unbalanced spans, and shifted every pairing on it, so a genuine
    /// link went dark. It was a pre-existing defect, not a limit of this
    /// approach -- a CommonMark renderer pairs single backticks left to right
    /// exactly as this does, so GitHub had been rendering that line wrong all
    /// along -- and it was repaired, not accommodated. <b>Anything that
    /// hides a link is a defect somewhere</b>; the count above is what says which
    /// one, and re-running it is a loop over the corpus and not a judgement.
    /// </para>
    /// <para>
    /// <b>The alternative was to reword the quoted text</b>, and it was rejected:
    /// the paragraph's own instruction is <i>"File this text, unchanged"</i>, so
    /// editing it to please a scanner would break the one thing it is for.
    /// </para>
    /// </remarks>
    /// <param name="line">One raw line.</param>
    /// <returns>The line, with inline code spans replaced by spaces.</returns>
    private static string OutsideCodeSpans(string line) =>
        InlineCodeSpan().Replace(line, match => new string(' ', match.Length));

    /// <summary>
    /// A quoted link is not a link, and a link beside a code span still is.
    /// </summary>
    /// <remarks>
    /// <b>The positive control for <see cref="OutsideCodeSpans"/>.</b> A blanking
    /// step that blanked too much would empty the corpus and leave every
    /// assertion in this class green over nothing -- the standing failure mode of
    /// every scan here -- so both directions are asserted against literals, and
    /// the real offender that provoked the change is one of them.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALinkQuotedInsideACodeSpanIsNotOneTheRepositoryMade()
    {
        static List<string> targets(string line) =>
        [
            .. MarkdownLink().Matches(OutsideCodeSpans(line)).Cast<Match>().Select(match => match.Groups["target"].Value),
        ];

        // The real line, from TODO.md's verbatim upstream request. It was the
        // whole of this test's reason and it must stay invisible to the scan.
        await Assert.That(targets("> working directory, for example `- [Snapshot](./page-2026-08-25T09-14-22-104Z.yml)`.")).IsEmpty();

        // An ordinary link is still seen -- without this the emptiness above is
        // satisfied by a blanking step that ate the line.
        //
        // ⚠️ The targets below name an ASSET extension deliberately, and the
        // first draft did not: with `internals/DECISIONS.md` in them, these three literals
        // were themselves read as links by the very scan they are about, and
        // `EveryRelativeLinkResolvesToSomethingThatExists` named all three --
        // correctly, because `internals/DECISIONS.md` does not resolve from this
        // directory. An asset extension is in `NotThisRepositorysKind`, so the
        // real scan skips it, and no fragment is used because the fragment scan
        // does not apply that filter.
        await Assert.That(targets("see [Shot](example.png) for the rest")).IsEquivalentTo(["example.png"]);

        // And a link on the same line as a code span, which is the common shape
        // in this repository's prose and the one a cruder fix would destroy.
        await Assert.That(targets("the `session` argument is in [Shot](example.png)")).IsEquivalentTo(["example.png"]);

        // An unpaired backtick blanks nothing, so a fence line or a stray cannot
        // hide a real link behind it.
        await Assert.That(targets("a stray ` and then [Shot](example.png)")).IsEquivalentTo(["example.png"]);
    }

    /// <summary>One inline code span, opening and closing backtick required.</summary>
    [GeneratedRegex(@"`[^`]*`")]
    private static partial Regex InlineCodeSpan();

    /// <summary>Every relative link target in the repository, with where it was written.</summary>
    /// <returns>The file, the whole line, the 1-based line number, and the target with any anchor removed.</returns>
    private static async Task<List<(FileInfo File, string Line, int Number, string Target)>> LinksAsync()
    {
        var found = new List<(FileInfo, string, int, string)>();

        foreach (var file in RepositoryLayout.LinkBearingFiles)
        {
            // RAW text. Never RepositoryLayout.ReadCodeAsync -- see the remarks
            // on this class, and TheScanReadsRawTextAndNotCode, which fails if
            // this line is ever changed.
            var lines = await File.ReadAllLinesAsync(file.FullName);

            for (var index = 0; index < lines.Length; index++)
            {
                foreach (var match in MarkdownLink().Matches(OutsideCodeSpans(lines[index])).Cast<Match>())
                {
                    var target = match.Groups["target"].Value;

                    // An absolute URL is somebody else's to keep working, and a
                    // bare fragment is a link within one document.
                    if (Uri.TryCreate(target, UriKind.Absolute, out _) || target.StartsWith('#', StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var path = target.Split('#', 2)[0];
                    if (path.Length == 0 || NotThisRepositorysKind.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    found.Add((file, lines[index], index + 1, path));
                }
            }
        }

        return found;
    }

    /// <summary>
    /// How many <c>#fragment</c> links the repository carries, for the sentence
    /// in <c>AGENTS.md</c> that publishes the number.
    /// </summary>
    /// <remarks>
    /// <b>Exposed so the published count and its check come from one
    /// implementation.</b> A second scan written beside the sentence would be a
    /// second definition of "a fragment", and the two would eventually answer
    /// different questions over the same tree -- which is exactly the accident
    /// <c>RecordedCountTests</c> exists to stop.
    /// </remarks>
    /// <returns>The count.</returns>
    internal static async Task<int> FragmentCountAsync() => (await FragmentsAsync()).Count;

    /// <summary>Every link in the repository that carries a <c>#fragment</c>.</summary>
    /// <remarks>
    /// The sibling of <see cref="LinksAsync"/>, which throws the fragment away.
    /// Both walk the same raw text for the same reason, and a link with a
    /// fragment appears in both lists -- once for its file half and once for its
    /// anchor half.
    /// </remarks>
    /// <returns>
    /// The file, the whole line, the 1-based line number, the file half -- empty
    /// for a same-document link -- and the fragment, without its <c>#</c>.
    /// </returns>
    private static async Task<List<(FileInfo File, string Line, int Number, string Path, string Fragment)>> FragmentsAsync()
    {
        var found = new List<(FileInfo, string, int, string, string)>();

        foreach (var file in RepositoryLayout.LinkBearingFiles)
        {
            // RAW text, for the reason given on LinksAsync and on this class.
            var lines = await File.ReadAllLinesAsync(file.FullName);

            for (var index = 0; index < lines.Length; index++)
            {
                foreach (var match in MarkdownLink().Matches(OutsideCodeSpans(lines[index])).Cast<Match>())
                {
                    var target = match.Groups["target"].Value;

                    // An absolute URL is somebody else's to keep working -- and
                    // that includes its anchor.
                    if (Uri.TryCreate(target, UriKind.Absolute, out _))
                    {
                        continue;
                    }

                    var halves = target.Split('#', 2);

                    if (halves.Length is not 2 || halves[1].Length is 0)
                    {
                        continue;
                    }

                    found.Add((file, lines[index], index + 1, halves[0], halves[1]));
                }
            }
        }

        return found;
    }

    /// <summary>Every anchor a document offers, as GitHub would compute them.</summary>
    /// <param name="document">The Markdown file to read.</param>
    /// <returns>The anchors, without their <c>#</c>.</returns>
    private static async Task<HashSet<string>> AnchorsAsync(FileInfo document) =>
        AnchorsIn(await File.ReadAllLinesAsync(document.FullName));

    /// <summary>
    /// The anchors a Markdown document's lines offer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Separated from the file read so that the collision and fencing rules can
    /// be asserted against a literal and not against a scratch file -- the
    /// rules are what a mis-port would get wrong, and they are stated in
    /// a test that cannot fail for a reason to do with the disk.
    /// </para>
    /// <para>
    /// <b>Fenced blocks are skipped and explicit HTML anchors are honoured.</b>
    /// A <c>## Heading</c> inside a fenced example is an example; an
    /// <c>&lt;a id="..."&gt;</c> is a real anchor on GitHub. This repository
    /// writes none of the second kind today, and it is handled anyway so that
    /// writing the first one is not a red build.
    /// </para>
    /// </remarks>
    /// <param name="lines">The document's lines.</param>
    /// <returns>The anchors, without their <c>#</c>.</returns>
    private static HashSet<string> AnchorsIn(IEnumerable<string> lines)
    {
        var anchors = new HashSet<string>(StringComparer.Ordinal);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var fenced = false;

        foreach (var line in lines)
        {
            foreach (var pinned in ExplicitAnchor().Matches(line).Cast<Match>())
            {
                _ = anchors.Add(pinned.Groups["id"].Value);
            }

            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }

            if (fenced || AtxHeading().Match(line) is not { Success: true } heading)
            {
                continue;
            }

            var slug = MarkdownAnchor.Slug(heading.Groups["title"].Value);

            _ = seen.TryGetValue(slug, out var before);
            seen[slug] = before + 1;

            // GitHub's de-duplication: the first occurrence keeps the slug and
            // every later one takes the next free suffix.
            _ = anchors.Add(before is 0 ? slug : $"{slug}-{before}");
        }

        return anchors;
    }

    /// <summary>Whether a file is Markdown, and so has headings at all.</summary>
    /// <param name="file">The file.</param>
    /// <returns><c>true</c> if it is a <c>.md</c> file.</returns>
    private static bool IsMarkdown(FileInfo file) =>
        file.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase);

    /// <summary>One offender line: where it is, what is wrong, and the text that carries it.</summary>
    /// <param name="file">The file the link is written in.</param>
    /// <param name="number">The 1-based line number.</param>
    /// <param name="line">The whole line.</param>
    /// <param name="complaint">What is wrong with it.</param>
    /// <returns>The message.</returns>
    private static string Offence(FileInfo file, int number, string line, string complaint) =>
        $"{Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName)}:{number}: {complaint} -- {line.Trim()}";

    /// <summary>Every file in the repository, so the asset claim covers more than the scan does.</summary>
    private static IEnumerable<string> Walk() =>
        RepositoryLayout.Root.EnumerateFiles("*", SearchOption.TopDirectoryOnly)
            .Concat(HandWrittenDirectories
                .Select(name => new DirectoryInfo(Path.Combine(RepositoryLayout.Root.FullName, name)))
                .Where(directory => directory.Exists)
                .SelectMany(directory => directory.EnumerateFiles("*", SearchOption.AllDirectories))
                .Where(file => !Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName)
                    .Split(Path.DirectorySeparatorChar)
                    .Any(segment => segment is "bin" or "obj" or "node_modules")))
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName));

    /// <summary>
    /// An inline Markdown link's target.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Whitespace is excluded from the target on purpose, and it is what
    /// keeps PowerShell out of the results.</b> <c>$measured.Sum ?? 0</c> in
    /// <c>build/Build-Payload.ps1</c> and <c>[datetime]::UtcNow - $startedUtc</c>
    /// beside it land between a closing bracket and a parenthesis by coincidence
    /// of syntax, not because anybody wrote a link. Both carry a space, and so
    /// does the third. Verified 2026-08-17: this leaves all three unmatched and
    /// matches every real link.
    /// </para>
    /// <para>
    /// <b>No paragraph in this file may spell the pattern it matches.</b> The
    /// first draft of this remark quoted the bracket-parenthesis pair to explain
    /// itself, which made this file an offender in its own scan -- with the
    /// ellipsis inside it as the target that did not resolve. It is the same
    /// trap <c>NeverByImageNameTests</c> composes its needles at run time to
    /// avoid, and the honest way out is to describe the syntax instead of
    /// excluding this file, because an exclusion here would be the one place in
    /// the repository where a broken link is allowed to live.
    /// </para>
    /// <para>
    /// The tree holds no angle-bracketed target, no titled link and no
    /// reference-style definition, so those forms are not handled.
    /// </para>
    /// </remarks>
    [GeneratedRegex(@"\]\((?<target>[^)\s]+)\)")]
    private static partial Regex MarkdownLink();

    /// <summary>
    /// An ATX heading: one to six hashes, whitespace, then the text.
    /// </summary>
    /// <remarks>
    /// <b>The whitespace after the hashes is required, and so is the anchor at
    /// the start of the line.</b> Without the first, a Markdown line beginning
    /// <c>#nothing</c> would register an anchor no renderer offers; without the
    /// second, a hash mid-sentence would. The tree carries no setext heading --
    /// the underlined form -- and no closing hash sequence, verified 2026-08-18
    /// across all 258 headings, so neither is handled.
    /// </remarks>
    [GeneratedRegex(@"^#{1,6}\s+(?<title>.*?)\s*$")]
    private static partial Regex AtxHeading();

    /// <summary>An explicit HTML anchor, which GitHub honours alongside the headings.</summary>
    [GeneratedRegex(@"<a\s+(?:id|name)=""(?<id>[^""]+)""")]
    private static partial Regex ExplicitAnchor();

}
