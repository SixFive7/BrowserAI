// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>What this repository never asks of Playwright's own command line.</summary>
internal sealed partial class PlaywrightCommandLineTests
{
    /// <summary>The verb.</summary>
    private const string Verb = "uninstall";

    /// <summary>
    /// Nothing in the product or in the build hands Playwright the verb that removes browsers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It deletes every browser in the folder it is pointed at, whatever the environment
    /// says</b>, measured 2026-09-23
    /// ([kb](../../internals/kb/playwright/configuration.md)): the variable that switches Playwright's own
    /// collection off is read where it installs and not where it removes. The browsers folder is
    /// shared by every BrowserAI of the user, so one such call would take the installed
    /// BrowserAI's browsers as well.
    /// </para>
    /// <para>
    /// <b>Two readings.</b> A string that is that one word and nothing else, in <c>src</c> and
    /// <c>build</c>, whichever call it is handed to; and, in a script, the word standing bare on a
    /// line that names Playwright. <b>What it cannot see</b>: the verb put together from pieces,
    /// and a call the suite makes itself, because the suite does hand that verb to Velopack's
    /// updater.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task NothingHandsPlaywrightTheVerbThatRemovesEveryBrowser()
    {
        var offenders = new List<string>();
        var installs = 0;

        foreach (var file in RepositoryLayout.SourceFilesUnder(["src", "build"], ["*.cs", "*.ps1", "*.psm1", "*.mjs", "*.js", "*.sh", "*.csproj", "*.targets", "*.props"]))
        {
            var text = await File.ReadAllTextAsync(file.FullName);

            offenders.AddRange(HandsOver(text, file.Extension).Select(line => $"{file.FullName}: {line}"));

            // The positive control on the corpus: the two places that do run Playwright's
            // command line are read, the provisioner and the payload build.
            installs += text.Contains("\"install-browser\"", StringComparison.Ordinal) || text.Contains("'cli.js') install-browser", StringComparison.Ordinal) ? 1 : 0;
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
        await Assert.That(installs).IsGreaterThanOrEqualTo(2);

        // And on the reading, one per shape.
        await Assert.That(HandsOver($"[payload.PlaywrightMcpCli, \"{Verb}\", \"--all\"]", ".cs")).IsNotEmpty();
        await Assert.That(HandsOver($"await run([cli, '{Verb}']);", ".mjs")).IsNotEmpty();
        await Assert.That(HandsOver($"& $nodeExe (Join-Path $mcpDir 'cli.js') {Verb} --all", ".ps1")).IsNotEmpty();
        await Assert.That(HandsOver($"npx playwright {Verb}", ".sh")).IsNotEmpty();

        // What it leaves alone: the updater's hook argument, a variable, a registry path and prose.
        await Assert.That(HandsOver($"args is [\"--veloapp-{Verb}\"]", ".cs")).IsEmpty();
        await Assert.That(HandsOver($"${Verb} = 'Software\\Uninstall' # playwright", ".ps1")).IsEmpty();
        await Assert.That(HandsOver($"// playwright {Verb} removes them all", ".cs")).IsEmpty();
        await Assert.That(HandsOver($"# npx playwright {Verb}", ".ps1")).IsEmpty();
    }

    /// <summary>The places in one file that hand the verb over.</summary>
    /// <param name="text">The file's text.</param>
    /// <param name="suffix">Its extension, lower-case, with the dot.</param>
    /// <returns>One line per place.</returns>
    private static List<string> HandsOver(string text, string suffix)
    {
        List<string> found = [.. Commentary.LiteralsOf(text, suffix).Where(static literal => literal.Trim() is Verb)];

        if (suffix is ".ps1" or ".psm1" or ".sh")
        {
            var at = 0;

            foreach (var line in text.Split('\n'))
            {
                var bare = BareVerb().Match(line);

                if (bare.Success && NamesPlaywright().IsMatch(line) && !Commentary.IsCommentary(text, suffix, at + bare.Index))
                {
                    found.Add(line.Trim());
                }

                at += line.Length + 1;
            }
        }

        return found;
    }

    /// <summary>The verb as a word of its own, not a variable, a switch or part of a longer name.</summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex(@"(?<![\w$\\-])uninstall(?![\w-])", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BareVerb();

    /// <summary>A line that names Playwright's command line.</summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex(@"playwright|cli\.js", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NamesPlaywright();
}
