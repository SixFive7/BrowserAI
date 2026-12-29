// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Hosting;

/// <summary>
/// The one folder the shipping install may be in, and the refusal of a copy that is somewhere else.
/// </summary>
/// <remarks>
/// <para>
/// One folder, because each Windows user has one copy: Velopack keeps one entry in Windows' list of
/// apps and one shortcut for each pack id, and a second copy would take both over. Velopack's Setup
/// offers no way to switch <c>--installto</c> off, and a hook that fails does not undo an install
/// (Velopack 1.2.161, <c>internals/facts/installer.md</c>), so all a hook can do is set nothing up;
/// every later start of that copy refuses too.
/// </para>
/// <para>
/// Another pack id, such as the suite's test pack, may be anywhere.
/// </para>
/// </remarks>
internal static class StandardLocation
{
    /// <summary>The shipping pack's id, as the release packs it.</summary>
    public const string ShippingPackId = "BrowserAI.app";

    /// <summary>The folder under the user's LocalAppData that the shipping install is in.</summary>
    public const string InstallFolderName = "BrowserAI.app";

    /// <summary>
    /// What an install hook that refuses exits with. Setup treats every value but zero as a failed
    /// hook: it logs it, shows a box after a non-silent install, and exits 0 itself.
    /// </summary>
    public const int RefusedExitCode = 5;

    /// <summary>What puts a copy outside the standard folder right.</summary>
    public const string Remedy = "Uninstall this copy, then run BrowserAI.exe again without --installto.";

    /// <summary>The title of the box a person meets at a refused copy's start.</summary>
    public const string NoticeTitle = "BrowserAI was not set up";

    /// <summary>The standard install root of this Windows user: <c>%LOCALAPPDATA%\BrowserAI.app</c>.</summary>
    public static string InstallRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        InstallFolderName);

    /// <summary>Whether a pack id is the shipping pack's.</summary>
    public static bool IsShipping(string? packId) =>
        string.Equals(packId, ShippingPackId, StringComparison.OrdinalIgnoreCase);

    /// <summary>What the folder of another pack's data is called when nothing names one: its id with this behind it.</summary>
    public const string OtherPackDataSuffix = ".data";

    /// <summary>
    /// The data root a start uses, or <see langword="null"/> for the default. The shipping install always
    /// takes the default, whatever it is handed, and so does a build that is not installed when it is handed
    /// none. Another pack never does: its default is a folder named for itself, so that its uninstall, when
    /// what its hooks saved is lost, does not offer to delete the shipping install's data.
    /// </summary>
    public static string? DataRootFor(string? packId, string? handed) =>
        IsShipping(packId) ? null
        : handed is { Length: > 0 } || packId is not { Length: > 0 } ? handed
        : Path.Combine(Path.GetDirectoryName(LocalAppDataPaths.Default)!, packId + OtherPackDataSuffix);

    /// <summary>
    /// The update source an install takes, or <see langword="null"/> for the production feed. The
    /// shipping install always takes that feed, whatever it is handed: a program that can change its
    /// arguments must not be able to choose what it installs.
    /// </summary>
    public static string? UpdateSourceFor(string? packId, string? handed) =>
        IsShipping(packId) ? null : handed;

    /// <summary>
    /// Whether a copy may be set up and may start where it is: <see langword="null"/> when it may, and
    /// when it is not installed.
    /// </summary>
    public static StandardLocationRefusal? Judge(string? packId, string? installRoot) =>
        Judge(packId, installRoot, InstallRoot);

    /// <summary>The same judgement against a standard folder that a test names.</summary>
    internal static StandardLocationRefusal? Judge(string? packId, string? installRoot, string standardRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(standardRoot);

        if (!IsShipping(packId) || installRoot is not { Length: > 0 })
        {
            return null;
        }

        return IsTheStandardFolder(installRoot, standardRoot) ? null : new StandardLocationRefusal(installRoot, standardRoot);
    }

    private static bool IsTheStandardFolder(string installRoot, string standardRoot) =>
        RootKey.Same(installRoot, standardRoot)
        || string.Equals(Comparable(installRoot), Comparable(standardRoot), StringComparison.OrdinalIgnoreCase);

    private static string Comparable(string root)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        }
        catch (Exception failure) when (failure is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return root;
        }
    }
}

/// <summary>A shipping copy outside the standard folder.</summary>
/// <param name="InstallRoot">Where the copy is.</param>
/// <param name="StandardRoot">The one folder the shipping install goes into.</param>
internal sealed record StandardLocationRefusal(string InstallRoot, string StandardRoot)
{
    /// <summary>The whole sentence, for the log, the installer's log and the box.</summary>
    public string Sentence =>
        $"This copy of BrowserAI is in '{InstallRoot}', and BrowserAI installs only into '{StandardRoot}', because each Windows user has one copy. Nothing was set up, and this copy does not start. {StandardLocation.Remedy}";

    /// <summary>The refusal in the parts a relay answers each call with.</summary>
    public RootRefusal AsRootRefusal() =>
        new(
            JudgedRoot.Install,
            InstallRoot,
            $"BrowserAI installs only into '{StandardRoot}', because each Windows user has one copy, and nothing was set up for this copy",
            "uninstall this copy, then run BrowserAI.exe again without --installto.");
}
