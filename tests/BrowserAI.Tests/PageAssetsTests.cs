// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Page;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The page's style and script as the browser gets them.</summary>
internal sealed class PageAssetsTests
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

        foreach (var (page, card) in new[] { ("sessions", "inspector"), ("home", "card-install"), ("setup", "client-claude-code"), ("storage", "card spaced") })
        {
            var written = await File.ReadAllTextAsync(Path.Combine(scratch.Path, page + ".html"));

            await Assert.That(shoot).Contains(page).And.Contains(card.Replace(' ', '.'));
            await Assert.That(written).Contains($"\"{card}").Because($"{page}.html ends its picture there");
        }
    }
}
