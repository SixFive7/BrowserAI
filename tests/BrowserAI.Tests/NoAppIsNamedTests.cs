// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// No file of the registration path names an AI app in its code: which apps there are, and what each is
/// called, is RegisterAI's answer.
/// </summary>
/// <remarks>
/// So an app that RegisterAI learns later needs nothing here but the newer RegisterAI. Comments are
/// left out. Recognising a connected app is another subject: <c>KnownClients</c>,
/// <c>ClientRecognition</c> and <c>ConversationReader</c> read what an app sends over MCP, and name it.
/// </remarks>
internal sealed class NoAppIsNamedTests
{
    /// <summary>The files beside the registration folder that are on its path, below <c>src</c>.</summary>
    private static readonly string[] Beside =
    [
        "BrowserAI.App/AppState.cs",
        "BrowserAI.App/ClientState.cs",
        "BrowserAI.App/StatusReport.cs",
        "BrowserAI.App/Page/IPageRegistration.cs",
        "BrowserAI.App/Page/PageSetup.cs",
        "BrowserAI.App/Page/RegisterAiPageRegistration.cs",
        "BrowserAI.App/Page/RegistrationNotes.cs",
        "BrowserAI.App/Page/SetupContent.cs",
    ];

    /// <summary>
    /// The names are the suite's and every one the payload's RegisterAI knows, so an app it learns later is
    /// looked for without an edit here.
    /// </summary>
    [Test]
    public async Task NoFileOfTheRegistrationPathNamesAnApp()
    {
        var apps = File.Exists(RepositoryPayload.RegisterAi) ? TestApps.All.Union(await HarnessVariables.AppsAsync()).ToList() : [.. TestApps.All];
        var source = Path.Combine(RepositoryLayout.Root.FullName, "src");
        var files = Directory.EnumerateFiles(Path.Combine(source, "BrowserAI.Core", "Registration"), "*.cs")
            .Concat(Beside.Select(file => Path.Combine(source, file.Replace('/', Path.DirectorySeparatorChar))))
            .ToList();

        var found = new List<string>();

        foreach (var file in files)
        {
            found.AddRange(Named(await File.ReadAllTextAsync(file), apps).Select(name => $"{Path.GetRelativePath(source, file)}: {name}"));
        }

        await Assert.That(string.Join(Environment.NewLine, found)).IsEmpty();

        // The scan read the files it is about: the folder's, and those beside it.
        await Assert.That(files.Count).IsGreaterThan(Beside.Length + 10);
    }

    /// <summary>The control for the scan above.</summary>
    [Test]
    public async Task AnAppNamedInCodeIsFoundAndOneInACommentIsNot()
    {
        foreach (var code in new[]
        {
            "var who = \"claude-code\";",
            "return $\"{app} and Codex\";",
            "public static RegistrationClient ClaudeCode { get; }",
            "case AppId.DeepSeekHarness:",
            "const string Home = \"CODEX_HOME\";",
            "/* fine */ var text = \"\"\"DeepSeek Harness\"\"\";",
        })
        {
            await Assert.That(Named(code, TestApps.All)).IsNotEmpty().Because(code);
        }

        foreach (var code in new[]
        {
            "// Claude Code and Codex were named here.",
            "/// <summary>Stands for <c>RegistrationClient.Codex</c>.</summary>\nvar app = result.App.DisplayName;",
            "/* deepseek-harness */ var one = 1;",
            "var client = document.Results[0];",
        })
        {
            await Assert.That(string.Join(", ", Named(code, TestApps.All))).IsEmpty().Because(code);
        }
    }

    /// <summary>The apps a file's code names: by the first word of the name or of the id, which every spelling of either begins with.</summary>
    private static IEnumerable<string> Named(string text, IReadOnlyList<AiApp> apps)
    {
        var code = new StringBuilder(text);

        foreach (var (start, end) in Commentary.SpansOf(text, ".cs"))
        {
            for (var index = start; index < end; index++)
            {
                code[index] = ' ';
            }
        }

        var plain = code.ToString();

        return apps
            .SelectMany(static app => new[] { app.DisplayName.Split(' ')[0], app.Key.Split('-')[0] })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(word => plain.Contains(word, StringComparison.OrdinalIgnoreCase));
    }
}
