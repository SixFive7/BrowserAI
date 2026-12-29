// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Frozen;

namespace BrowserAI.Protocol;

/// <summary>The environment block a <c>@playwright/mcp</c> child is started with. A variable the child sees is one named here.</summary>
/// <remarks>
/// <para>
/// It names what may pass and not what may not. Upstream reads <b>56</b> <c>PLAYWRIGHT_MCP_*</c> variables,
/// three of them outside its own config mapping (<c>playwright-core</c> 1.67.0-alpha-2026-12-17), and an
/// environment variable wins over the config file, so an inherited one would silently override a key that
/// BrowserAI wrote. With this list the next variable upstream adds is absent by default.
/// </para>
/// <para>
/// <see cref="Interop.JobLauncher"/> makes the child's whole block from what <see cref="Build"/> returns.
/// </para>
/// </remarks>
internal static class ChildEnvironment
{
    /// <summary>Names passed on from this process when it has them.</summary>
    /// <remarks>
    /// Without <c>SystemRoot</c> a process fails inside Windows with an error that names neither the variable nor the
    /// block. Node and Chromium need the temp and profile names to write their files. Without the proxy and CA
    /// names a PC behind TLS inspection cannot download a browser.
    /// </remarks>
    public static FrozenSet<string> InheritedWhenSet { get; } = new[]
    {
        // Windows itself.
        "SystemRoot", "windir", "SystemDrive", "COMSPEC", "PATH", "PATHEXT",
        "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE", "PROCESSOR_IDENTIFIER", "OS",

        // Where a process may write.
        "TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "HOMEDRIVE", "HOMEPATH",
        "PUBLIC", "ProgramData", "ALLUSERSPROFILE", "ProgramFiles", "ProgramFiles(x86)",
        "ProgramW6432", "CommonProgramFiles", "CommonProgramFiles(x86)", "CommonProgramW6432",

        // Who and where, which Chromium reads directly.
        "USERNAME", "USERDOMAIN", "COMPUTERNAME", "SESSIONNAME",

        // The way out under a company proxy or TLS inspection.
        "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "ALL_PROXY", "NODE_EXTRA_CA_CERTS",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names set on every child, whatever this process's own value is.</summary>
    /// <remarks>
    /// <c>PLAYWRIGHT_SKIP_BROWSER_GC</c> stops Playwright from deleting the browsers it has no <c>.links</c> entry for,
    /// which are all of BrowserAI's; <see cref="Runtime.RevisionPrune"/> removes old revisions instead.
    /// <c>PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD</c> keeps the download BrowserAI's own decision.
    /// </remarks>
    public static FrozenDictionary<string, string> Forced { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["PLAYWRIGHT_SKIP_BROWSER_GC"] = "1",
        ["PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD"] = "1",

        // cmd.exe looks for a program named without a path in the working folder first, and node's
        // is the folder a site's downloads land in. Playwright ends a browser with `taskkill`,
        // named that way, so a file of that name would run in its place. With this set, cmd.exe
        // and node look on the PATH only.
        ["NoDefaultCurrentDirectoryInExePath"] = "1",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names that must never reach a child. <see cref="Build"/> throws when a caller adds one.</summary>
    /// <remarks>
    /// The list above already leaves them out; naming them here is what a test can check. They do harm without an
    /// error: <c>PLAYWRIGHT_DOWNLOAD_HOST</c> and its variants reduce the mirrors to one host,
    /// <c>PLAYWRIGHT_MCP_OUTPUT_MAX_SIZE</c> makes the child delete files it did not create, <c>INIT_CWD</c> moves a
    /// relative browsers path, and <c>PLAYWRIGHT_SKIP_VALIDATE_HOST_REQUIREMENTS</c> writes a line to stderr that
    /// looks like an error.
    /// </remarks>
    public static FrozenSet<string> Refused { get; } = new[]
    {
        "INIT_CWD",
        "NODE_OPTIONS",
        "NODE_PATH",
        "DEBUG",
        "DEBUG_FILE",
        "PLAYWRIGHT_MCP_OUTPUT_MAX_SIZE",

        // Replaces the capability list that BrowserAI writes and does not add to it: tools would disappear
        // without an error.
        "PLAYWRIGHT_MCP_CAPS",

        // These six override a key that BrowserAI writes into the config file. The first is the worst: it
        // opens every path on the PC to the child, where it may only use the session's own output folder.
        "PLAYWRIGHT_MCP_ALLOW_UNRESTRICTED_FILE_ACCESS",
        "PLAYWRIGHT_MCP_CONFIG",
        "PLAYWRIGHT_MCP_OUTPUT_DIR",
        "PLAYWRIGHT_MCP_INIT_SCRIPT",
        "PLAYWRIGHT_MCP_INIT_PAGE",
        "PLAYWRIGHT_MCP_FILE_PATHS",

        "PLAYWRIGHT_DOWNLOAD_HOST",
        "PLAYWRIGHT_CHROMIUM_DOWNLOAD_HOST",
        "PLAYWRIGHT_FIREFOX_DOWNLOAD_HOST",
        "PLAYWRIGHT_WEBKIT_DOWNLOAD_HOST",
        "PLAYWRIGHT_SKIP_VALIDATE_HOST_REQUIREMENTS",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The complete block for one child: the inherited names, then <see cref="Forced"/>, then the caller's own additions.</summary>
    /// <param name="additional">Variables this child needs, such as an absolute <c>PLAYWRIGHT_BROWSERS_PATH</c>.</param>
    /// <returns>The child's environment.</returns>
    /// <exception cref="ArgumentException"><paramref name="additional"/> names a refused variable.</exception>
    public static Dictionary<string, string> Build(IEnumerable<KeyValuePair<string, string>>? additional = null)
    {
        // Windows ignores case here too. A case-sensitive comparer would let `Path` and `PATH` both through,
        // and a refused name under another casing.
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in InheritedWhenSet)
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
            {
                environment[name] = value;
            }
        }

        foreach (var (name, value) in Forced)
        {
            environment[name] = value;
        }

        foreach (var (name, value) in additional ?? [])
        {
            if (Refused.Contains(name))
            {
                throw new ArgumentException(
                    $"'{name}' is refused for every child process and cannot be added to one. See ChildEnvironment.Refused.",
                    nameof(additional));
            }

            environment[name] = value;
        }

        return environment;
    }
}
