// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>What this repository never asks of Playwright's own command line.</summary>
internal sealed partial class PlaywrightCommandLineTests
{
    private const string Verb = "uninstall";

    /// <summary>Nothing in the product or in the build hands Playwright the verb that removes browsers.</summary>
    /// <remarks>
    /// <para>
    /// The verb deletes every browser in the folder it is pointed at, whatever the environment says:
    /// the variable that switches Playwright's own clean-up off is read by an install and not by a
    /// removal. The folder is shared by every BrowserAI of the user, so one call takes the installed
    /// BrowserAI's browsers as well. See <c>internals/kb/playwright/configuration.md</c>.
    /// </para>
    /// <para>
    /// Two readings: a string that is that one word, in <c>src</c> and <c>build</c>, and in a script the
    /// bare word on a line that names Playwright. A verb put together from pieces is not seen. The
    /// suite's own files are left out, because it hands the same word to Velopack's updater.
    /// </para>
    /// </remarks>
    [Test]
    public async Task NothingHandsPlaywrightTheVerbThatRemovesEveryBrowser()
    {
        var offenders = new List<string>();
        var installs = 0;

        foreach (var file in RepositoryLayout.SourceFilesUnder(["src", "build"], ["*.cs", "*.ps1", "*.psm1", "*.mjs", "*.js", "*.sh", "*.csproj", "*.targets", "*.props"]))
        {
            var text = await File.ReadAllTextAsync(file.FullName);

            offenders.AddRange(HandsOver(text, file.Extension).Select(line => $"{file.FullName}: {line}"));

            // The control: the provisioner and the payload build do run Playwright's command line.
            installs += text.Contains("\"install-browser\"", StringComparison.Ordinal) || text.Contains("'cli.js') install-browser", StringComparison.Ordinal) ? 1 : 0;
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
        await Assert.That(installs).IsGreaterThanOrEqualTo(2);

        // One control per shape that has to be found.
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

    /// <summary>The places in one file that hand the verb over, one line per place.</summary>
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
    [GeneratedRegex(@"(?<![\w$\\-])uninstall(?![\w-])", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BareVerb();

    /// <summary>A line that names Playwright's command line.</summary>
    [GeneratedRegex(@"playwright|cli\.js", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NamesPlaywright();
}
