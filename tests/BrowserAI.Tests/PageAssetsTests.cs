// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Page;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The page's style and script as the browser gets them.</summary>
internal sealed partial class PageAssetsTests
{
    /// <summary>
    /// The files begin with the licence lines, which are for the repository, and have places that the program
    /// fills in. Neither reaches the browser, where a place left open would stop the whole script.
    /// </summary>
    [Test]
    public async Task TheStyleAndTheScriptGoOutFilledInAndWithoutTheirLicenceLines()
    {
        await Assert.That(PageAssets.Css).StartsWith(":root {\n");
        await Assert.That(PageAssets.Css).EndsWith("\n}");
        await Assert.That(PageAssets.Css).Contains("@media (min-width: 1200px) {\n");

        await Assert.That(PageAssets.Script).StartsWith("'use strict';\n");
        await Assert.That(PageAssets.Script).EndsWith("\n})();");
        await Assert.That(PageAssets.Script).Contains("const glyphs = {\"window\":\"");
        await Assert.That(PageAssets.Script).Contains("lifted = setTimeout(letGo, 500);");
        await Assert.That(PageAssets.Script).Contains("if (answer === null) { setTimeout(again, 3000); }");

        await Assert.That(PageAssets.Css + PageAssets.Script).DoesNotContain("{{");
        await Assert.That(PageAssets.Css + PageAssets.Script).DoesNotContain("SPDX");
        await Assert.That(PageAssets.Css + PageAssets.Script).DoesNotContain("\r");
    }

    /// <summary>
    /// The pictures of the page are taken from files that a script writes through the page's own code. No build
    /// compiles that script, so a change of the page would break it until somebody takes the pictures again.
    /// Nor does a build see what the other script, which takes the pictures, looks for on each page.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheScriptBehindThePicturesWritesThePagesAndTheCardsThatArePhotographed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("page-pictures");
        var pictures = Path.Combine(RepositoryLayout.Root.FullName, "build", "pictures");

        var run = await ChildRunner.RunAsync(
            "pwsh",
            ["-NoProfile", "-NonInteractive", "-File", Path.Combine(pictures, "render.ps1"), "-Libraries", AppContext.BaseDirectory, "-Out", scratch.Path],
            RepositoryLayout.Root.FullName,
            TestDefaults.ProcessHang);

        await Assert.That(run.ExitCode ?? -1).IsEqualTo(0).Because(run.StandardOutput + run.StandardError);

        var shoot = await File.ReadAllTextAsync(Path.Combine(pictures, "shoot.js"));

        // What it looks for, the page it does that on, and the id or the classes that an element there needs for it.
        var lookedFor = new (string Selector, string Page, string? Id, string[] Classes)[]
        {
            (".map", "sessions", null, ["map"]),
            ("[class~=\"node\"][class~=\"w\"]", "sessions", null, ["node", "w"]),
            (".map-layout", "sessions", null, ["map-layout"]),
            (".inspector", "sessions", null, ["inspector"]),
            ("#card-install", "home", "card-install", []),
            ("#client-claude-code", "setup", "client-claude-code", []),
            (".card.spaced", "storage", null, ["card", "spaced"]),
        };

        // The control: these are all that the script looks for.
        await Assert.That(string.Join(", ", Selector().Matches(shoot).Select(static match => match.Groups["selector"].Value))).IsEqualTo(string.Join(", ", lookedFor.Select(static one => one.Selector)));

        foreach (var (selector, page, id, classes) in lookedFor)
        {
            await Assert.That(shoot).Contains($"'{page}");

            var written = await File.ReadAllTextAsync(Path.Combine(scratch.Path, page + ".html"));
            var there = id is null
                ? ClassAttribute().Matches(written).Any(match => classes.All(match.Groups["classes"].Value.Split(' ').Contains))
                : written.Contains($" id=\"{id}\"", StringComparison.Ordinal);

            await Assert.That(there).IsTrue().Because($"the script looks for {selector} on {page}.html");
        }

        // Drawn as in an installed BrowserAI: a folder button is a link there, and a line explains the browser's question.
        foreach (var page in new[] { "sessions", "home", "storage" })
        {
            var written = await File.ReadAllTextAsync(Path.Combine(scratch.Path, page + ".html"));

            await Assert.That(written).Contains(" data-link-hint=\"").And.Contains(" href=\"browserai:").Because(page);
        }
    }

    /// <summary>A selector in the script that takes the pictures: the quoted texts that begin as one, without the two file extensions.</summary>
    [GeneratedRegex(@"'(?!\.(?:html|png)')(?<selector>[.#\[][^']+)'")]
    private static partial Regex Selector();

    [GeneratedRegex(@" class=""(?<classes>[^""]*)""")]
    private static partial Regex ClassAttribute();
}
