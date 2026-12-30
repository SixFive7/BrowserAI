// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Runtime;

/// <summary>Where the vendored runtime lives: <c>node.exe</c> and the <c>@playwright/mcp</c> tree that BrowserAI spawns.</summary>
/// <remarks>
/// <see cref="AppContext.BaseDirectory"/> is right here and wrong for anything that has to outlive an update
/// (<see cref="Hosting.IAppPaths"/>), because an update replaces that folder whole. The payload has to be replaced with it:
/// it is the copy of upstream the binary was tested against.
/// </remarks>
/// <param name="root">The payload directory. Production passes nothing and gets the one beside the binary; the tests pass the repository's own <c>payload\</c>.</param>
internal sealed class PayloadLayout(string? root = null)
{
    /// <summary>The payload directory's name beside the binary, in an installed BrowserAI's <c>current</c> folder too.</summary>
    public const string DirectoryName = "payload";

    /// <summary>The script of the process that Playwright downloads a browser in. Nothing else runs it.</summary>
    private const string DownloadScript = @"lib\entry\oopBrowserDownload.js";

    private static readonly string[] NamesInPlaywrightCore =
        ["browsers.json", "package.json", @"lib\bootstrap.js", @"lib\coreBundle.js", @"lib\utilsBundle.js", DownloadScript];

    /// <summary>The payload directory.</summary>
    public string Root { get; } = root ?? Path.Combine(AppContext.BaseDirectory, DirectoryName);

    /// <summary>The bundled Node runtime.</summary>
    public string NodeExecutable => Path.Combine(Root, "node", "node.exe");

    /// <summary><c>@playwright/mcp</c>'s entry point, addressed as a file, because its <c>.cmd</c> shim would need a shell.</summary>
    public string PlaywrightMcpCli =>
        Path.Combine(Root, "mcp", "node_modules", "@playwright", "mcp", "cli.js");

    /// <summary><c>playwright-core</c>'s own <c>browsers.json</c>, from which the browser revisions come.</summary>
    public string BrowsersManifest =>
        Path.Combine(Root, "mcp", "node_modules", "playwright-core", "browsers.json");

    /// <summary>What <c>cli.js</c> loads of <c>playwright-core</c> whenever it starts, and the script of the process that it downloads a browser in.</summary>
    /// <remarks><c>PayloadTests</c> compares the list with what the Playwright in the payload loads.</remarks>
    public IReadOnlyList<string> PlaywrightFiles =>
        [.. NamesInPlaywrightCore.Select(name => Path.Combine(Root, "mcp", "node_modules", "playwright-core", name))];

    /// <summary><c>playwright-core</c>'s own trace viewer, the static page in which a session's trace opens.</summary>
    /// <remarks>List the folder and never name its files: each name carries a hash that changes with every upstream build.</remarks>
    public string TraceViewer =>
        Path.Combine(Root, "mcp", "node_modules", "playwright-core", "lib", "vite", "traceViewer");

    /// <summary>Checks that the files that Playwright cannot do without are there and not empty, so that an incomplete payload names what is missing.</summary>
    /// <remarks>Node runs an empty script without an error, so nothing else would say so.</remarks>
    /// <param name="toInstall">Whether it has to install a browser. A session whose browser is there does without the download script.</param>
    /// <exception cref="FileNotFoundException">One of them is missing or empty.</exception>
    public void Verify(bool toInstall)
    {
        foreach (var file in (string[])[NodeExecutable, PlaywrightMcpCli, .. PlaywrightFiles.Where(file => toInstall || !file.EndsWith(DownloadScript, StringComparison.Ordinal))])
        {
            if (new FileInfo(file) is not { Exists: true, Length: > 0 })
            {
                throw new FileNotFoundException(
                    $"The payload is incomplete: '{file}' does not exist or is empty. Run build/payload/Build-Payload.ps1 -FromLock, or install BrowserAI again.",
                    file);
            }
        }
    }

    /// <summary>Why Playwright could not be run from the payload, or <see langword="null"/> when it could: <see cref="Verify"/>, and whether every file of it can be read.</summary>
    /// <remarks>
    /// For a caller that deletes a browser which only Playwright's installer brings back. Every file is opened, because the
    /// installer loads many, and one that another program holds stops it. Runs on the file-system thread.
    /// </remarks>
    public string? WhyUnusableHere()
    {
        try
        {
            Verify(toInstall: true);

            foreach (var file in FileSystemThread.Here.Files(Path.Combine(Root, "mcp"), "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous).Dispose();
            }

            return null;
        }
        catch (FileNotFoundException incomplete)
        {
            return incomplete.Message;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return $"a download needs BrowserAI's own files, and one of them cannot be read. {refused.Message}";
        }
    }
}
