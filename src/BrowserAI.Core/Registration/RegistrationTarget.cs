// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>
/// Which executable a client is pointed at, decided from a path and the file's PE header.
/// </summary>
/// <remarks>
/// <para>
/// Never the execution stub that Velopack 1.2 puts at <c>&lt;root&gt;\BrowserAI.exe</c>, beside
/// <c>&lt;root&gt;\current\BrowserAI.exe</c>. The stub starts the app and exits in 59 ms, so a
/// client registered against it sees its MCP server die at the handshake. That is why a path
/// outside a <c>current</c> directory is refused.
/// </para>
/// <para>
/// The file must declare the Windows subsystem (<see cref="Runtime.PeSubsystem"/>), because a
/// windowless client gives a console file a console window at every start, and a name proves
/// nothing about a mispacked or older build.
/// </para>
/// <para>
/// No Velopack call here: those throw under <c>dotnet run</c> and in a test host. How to check
/// the stub again: <c>internals/facts/installer.md</c>.
/// </para>
/// </remarks>
internal sealed record RegistrationTarget
{
    /// <summary>The directory an installed BrowserAI runs out of, and the only one a client may be pointed into.</summary>
    public const string CurrentDirectoryName = "current";

    /// <summary>The one executable: what the Start Menu points at, what every Velopack hook runs as, and what a client is given.</summary>
    public const string AppFileName = "BrowserAI.exe";

    /// <summary>The argument that makes the executable serve a client over stdio. A start without it is a person's.</summary>
    public const string McpArgument = "--mcp";

    /// <summary>The executable a client is given, absolute.</summary>
    public required string Command { get; init; }

    /// <summary>What a client passes the executable.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [McpArgument];

    /// <summary>The command and its arguments, one element each, the way a registration writes them.</summary>
    public IReadOnlyList<string> CommandLine => [Command, .. Arguments];

    /// <summary>
    /// The install root, which contains <c>current\</c>. Nothing that has to outlive an update may
    /// live there: <c>Setup.exe</c> replaces it and an uninstall empties it.
    /// </summary>
    public required string InstallRoot { get; init; }

    /// <summary>
    /// The install that a running image's path names, or <see langword="null"/> for a path outside a <c>current</c>
    /// directory. It reads no file, so it says nothing about whether a client may be pointed there.
    /// </summary>
    /// <remarks>
    /// For whatever is about the install and not about the file: a virus scanner that has the file at that moment must
    /// not make an install look like none.
    /// </remarks>
    public static RegistrationTarget? NamedBy(string? imagePath) =>
        Path.IsPathFullyQualified(imagePath ?? string.Empty)
        && Path.GetDirectoryName(imagePath) is { } directory
        && string.Equals(Path.GetFileName(directory), CurrentDirectoryName, StringComparison.OrdinalIgnoreCase)
        && Path.GetDirectoryName(directory) is { } root
            ? new RegistrationTarget { Command = Path.Combine(directory, AppFileName), InstallRoot = root }
            : null;

    /// <summary>Decides what to register from the running image's path.</summary>
    /// <param name="imagePath">
    /// The path of the binary being asked about, normally <see cref="Environment.ProcessPath"/>
    /// inside a Velopack hook.
    /// </param>
    /// <param name="clock">What a wait for a program that has the file open is counted on, or <see langword="null"/> for the PC's clock.</param>
    /// <returns>The target, or why a client may not be pointed at this path.</returns>
    public static async Task<RegistrationResolution> ResolveAsync(string? imagePath, TimeProvider? clock = null)
    {
        if (imagePath is not { Length: > 0 })
        {
            return RegistrationResolution.Refused("The running image has no path, so there is nothing to register. BrowserAI composes the server's path from the directory it is itself running out of, and a process that cannot name its own image has no directory to compose from.");
        }

        if (!Path.IsPathFullyQualified(imagePath))
        {
            return RegistrationResolution.Refused($"'{imagePath}' is not a fully qualified path. A registered command is resolved by the client, in whatever working directory the client happens to have, so a relative one would name a different file on every launch -- or none.");
        }

        var directory = Path.GetDirectoryName(imagePath);

        if (directory is not { Length: > 0 })
        {
            return RegistrationResolution.Refused($"'{imagePath}' has no parent directory, so it cannot be an installed BrowserAI.");
        }

        var directoryName = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        if (!string.Equals(directoryName, CurrentDirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            // Keeps the execution stub out of a client's configuration.
            return RegistrationResolution.Refused($"'{imagePath}' is not inside a '{CurrentDirectoryName}' directory, so it is not the binary an installed BrowserAI serves stdio from. The execution stub sits beside that directory and exits in 59 ms without waiting -- a client registered against it sees its MCP server die at the handshake. Nothing is registered.");
        }

        var root = Path.GetDirectoryName(directory);

        if (root is not { Length: > 0 })
        {
            return RegistrationResolution.Refused($@"'{imagePath}' is inside a '{CurrentDirectoryName}' directory with no parent, so it is not an installed layout: an installed BrowserAI runs out of '<install root>\{CurrentDirectoryName}\{AppFileName}'.");
        }

        // Above is about the path of the process that asks, below about the file a client would be handed.
        // In an install the two are one file, but a caller may ask about a layout it composed.
        var server = Path.Combine(directory, AppFileName);

        if (!File.Exists(server))
        {
            return RegistrationResolution.Refused($"'{server}' is not there. BrowserAI registers the {AppFileName} in the folder its hooks run in, and this install has no such file. Nothing is registered: a client pointed at a missing file reports a server that will not start, without saying which file is missing. Reinstall BrowserAI.");
        }

        // A wrong answer lasts for minutes or longer: an app without its entry, or a page that shows no command.
        var subsystem = await Runtime.PeSubsystem.OfAsync(server, ProcessBounds.ProgramReadPatience, clock).ConfigureAwait(false);

        if (subsystem is not Runtime.PeSubsystem.WindowsGui)
        {
            var kind = subsystem switch
            {
                null => "it has no readable PE header",
                Runtime.PeSubsystem.WindowsCui => "it is a console-subsystem binary (3)",
                _ => $"its subsystem is {subsystem.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            };

            return RegistrationResolution.Refused($"'{server}' is not a Windows-subsystem file: {kind}. BrowserAI is one Windows-subsystem file, so that nothing that starts it, a client included, gives it a console window. A file of another kind at that name is a mispacked release or an older build, and registering it would put a console window on the screen at every session start. Nothing is registered.") with
            {
                // A virus scanner that has the file and a file that is no program look the same from here.
                MayPass = subsystem is null,
            };
        }

        return new RegistrationResolution(new RegistrationTarget { Command = server, InstallRoot = root }, string.Empty);
    }
}

/// <summary>What <see cref="RegistrationTarget.ResolveAsync"/> decided about an image path.</summary>
/// <param name="Target">The target, when there is one.</param>
/// <param name="Refusal">Why there is none, as a sentence naming the path and what was expected, or empty.</param>
/// <param name="MayPass">Whether there can be one a little later, because the file could not be read now.</param>
internal sealed record RegistrationResolution(RegistrationTarget? Target, string Refusal, bool MayPass = false)
{
    /// <summary>Whether a client may be pointed at this path.</summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(Target))]
    public bool Resolved => Target is not null;

    /// <summary>A refusal, and why.</summary>
    public static RegistrationResolution Refused(string refusal) => new(null, refusal);
}
