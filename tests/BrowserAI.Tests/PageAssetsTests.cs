// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Page;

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
}
