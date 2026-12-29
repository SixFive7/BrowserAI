// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Whether this run got the drive-letter spelling that its shell was to force on it.
/// </summary>
/// <remarks>
/// <para>
/// The release gate runs the suite from Git Bash and from PowerShell because the two hand the test
/// host a different drive letter, <c>c:\</c> and <c>C:\</c>. Which one a Git Bash gives depends on
/// how it was started, so each half forces its spelling by passing <c>dotnet test</c> a full path
/// to the solution. It says in <see cref="Variable"/> what it forced, and a run that got something
/// else fails. Without that, both halves could run with the same spelling and nobody would see it.
/// </para>
/// <para>
/// <see cref="DriveLetterCase"/> is about something else: the paths that tests compose, in both
/// spellings, in every run.
/// </para>
/// <para>
/// Without the variable nothing is declared and nothing is checked, which is an ordinary run.
/// </para>
/// </remarks>
internal static class GateDriveCase
{
    /// <summary>
    /// The variable in which each half of the gate says which spelling it forced. It has to be set
    /// in the shell that starts the test host.
    /// </summary>
    public const string Variable = "BROWSERAI_DRIVE_CASE";

    /// <summary>The value of the Git Bash half.</summary>
    public const string Lower = "lower";

    /// <summary>The value of the PowerShell half.</summary>
    public const string Upper = "upper";

    /// <summary>
    /// The spelling this test host got, or <see langword="null"/> when its base directory is not on
    /// a drive letter. It is read from <see cref="AppContext.BaseDirectory"/> and not from the
    /// working directory, because the suite's paths are composed from that.
    /// </summary>
    public static DriveLetterCase? Received { get; } = SpellingOf(AppContext.BaseDirectory);

    /// <summary>
    /// The spelling the environment says was forced, or <see langword="null"/> when nothing was
    /// declared.
    /// </summary>
    public static DriveLetterCase? Declared { get; } =
        Environment.GetEnvironmentVariable(Variable) switch
        {
            { } value when value.Equals(Lower, StringComparison.OrdinalIgnoreCase) => DriveLetterCase.Lower,
            { } value when value.Equals(Upper, StringComparison.OrdinalIgnoreCase) => DriveLetterCase.Upper,
            _ => null,
        };

    public static GateDriveVerdict Verdict => Judge(Declared, Received);

    /// <summary>
    /// The case of a path's drive letter, or <see langword="null"/> when the path does not begin
    /// with one.
    /// </summary>
    public static DriveLetterCase? SpellingOf(string? path) =>
        path is { Length: >= 2 } && char.IsAsciiLetter(path[0]) && path[1] is ':'
            ? char.IsAsciiLetterUpper(path[0]) ? DriveLetterCase.Upper : DriveLetterCase.Lower
            : null;

    /// <summary>
    /// The verdict on a declared and a received spelling. A pure function, so that both outcomes
    /// are tested in every run. An ordinary run declares nothing, and its own verdict proves
    /// nothing.
    /// </summary>
    public static GateDriveVerdict Judge(DriveLetterCase? declared, DriveLetterCase? received) =>
        declared is not { } wanted
            ? GateDriveVerdict.NotDeclared
            : received == wanted
                ? GateDriveVerdict.AsDeclared
                : GateDriveVerdict.NotAsDeclared;

    /// <summary>The message of a run that did not get the spelling it declared.</summary>
    public static string Refusal(DriveLetterCase? declared, DriveLetterCase? received) =>
        $"This run declared {Variable}={Spelling(declared)}, so the shell that started it meant to force a "
        + $"{Spelling(declared)}-case drive letter onto the test host -- and the test host received {Spelling(received)}: "
        + $"AppContext.BaseDirectory is '{AppContext.BaseDirectory}'. "
        + "The forcing did not take, so this half of the release gate is not the instrument it claims to be, and running "
        + "the suite from two shells proves less than it looks like it proves. "
        + "internals/TESTING.md, 'How the suite is run', owns both invocations: each passes dotnet test an absolute, "
        + "explicitly-spelled path to the solution. A relative path, or a bare 'dotnet test', takes the spelling from "
        + "whatever started the shell instead.";

    /// <summary>
    /// The coverage block's row. It is printed in every run and gives the spelling the run got, not
    /// the one it was meant to get.
    /// </summary>
    public static string CoverageRow =>
        "  " + "drive letter".PadRight(20) + State().PadRight(9) + "  " + Witness();

    private static string State() => Received switch
    {
        DriveLetterCase.Upper => @"UPPER C:\",
        DriveLetterCase.Lower => @"LOWER c:\",
        _ => "UNROOTED ",
    };

    private static string Witness() =>
        $"{AppContext.BaseDirectory} · cwd {Directory.GetCurrentDirectory()} · "
        + Verdict switch
        {
            GateDriveVerdict.NotDeclared =>
                $"{Variable} is unset, so nothing here pins which spelling this half of the gate was meant to receive",

            GateDriveVerdict.AsDeclared =>
                $"{Variable}={Spelling(Declared)} and it took, so this half is a different instrument from the other",

            _ => $"{Variable}={Spelling(Declared)} and IT DID NOT TAKE",
        };

    private static string Spelling(DriveLetterCase? casing) => casing switch
    {
        DriveLetterCase.Upper => Upper,
        DriveLetterCase.Lower => Lower,
        _ => "neither (the base directory is not on a drive letter)",
    };
}

/// <summary>What a declared and a received spelling amount to.</summary>
internal enum GateDriveVerdict
{
    /// <summary>Nothing was declared, as in an ordinary run.</summary>
    NotDeclared,

    /// <summary>The test host got the declared spelling.</summary>
    AsDeclared,

    /// <summary>The test host got another spelling than the declared one. The run fails.</summary>
    NotAsDeclared,
}
