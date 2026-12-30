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

    /// <summary><c>playwright-core</c>'s own trace viewer, the static page in which a session's trace opens.</summary>
    /// <remarks>List the folder and never name its files: each name carries a hash that changes with every upstream build.</remarks>
    public string TraceViewer =>
        Path.Combine(Root, "mcp", "node_modules", "playwright-core", "lib", "vite", "traceViewer");

    /// <summary>Checks that the payload's two required files are there and not empty, so that an incomplete payload names what is missing.</summary>
    /// <remarks>Node runs an empty script without an error, so nothing else would say so.</remarks>
    /// <exception cref="FileNotFoundException">One of them is missing or empty.</exception>
    public void Verify()
    {
        foreach (var file in new[] { NodeExecutable, PlaywrightMcpCli })
        {
            if (new FileInfo(file) is not { Exists: true, Length: > 0 })
            {
                throw new FileNotFoundException(
                    $"The payload is incomplete: '{file}' does not exist or is empty. Run build/payload/Build-Payload.ps1 -FromLock, or install BrowserAI again.",
                    file);
            }
        }
    }
}
