// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;

namespace BrowserAI.Hosting;

/// <summary>
/// Refuses to start when the data root or the install root lies outside the current user's profile,
/// where a second Windows user could reach it.
/// </summary>
/// <remarks>
/// <para>
/// A root that two users share fails without a message at run time. The background's pipe is named
/// for its roots and open only to the user who made it, so the second user's background finds the
/// name taken and exits. Applying an update ends every process under the install root, the other
/// user's browsers included.
/// </para>
/// <para>
/// Both sides go through <see cref="VolumeIdentity.DeepestExistingFinalName"/>, because a text
/// comparison is wrong both ways: a junction, a <c>subst</c> drive, an 8.3 name or the <c>\\?\</c>
/// prefix makes a good root look external, and a junction under the profile that points at a shared
/// folder looks internal.
/// </para>
/// <para>
/// Its limits: it reads no access list, so a profile folder that an administrator opened to a group
/// is accepted and a private folder outside the profile is refused. A root whose final name cannot
/// be read is served with a warning, because a background server that never starts on a locked-down
/// machine is worse. And it judges once, at the start.
/// </para>
/// </remarks>
internal static class InstallRootScope
{
    /// <summary>
    /// How many levels the walk climbs to find a directory that exists. Each level costs one directory
    /// open.
    /// </summary>
    public const int AncestorWalkLimit = 64;

    /// <summary>
    /// Judges where this copy is installed and then both of its roots: may it serve, and what to say if
    /// not.
    /// </summary>
    /// <param name="dataRoot">The data root, absolute.</param>
    /// <param name="installRoot">
    /// The directory that contains <c>current\</c>, or <see langword="null"/> when this process is not
    /// an installed one.
    /// </param>
    /// <param name="packId">
    /// The pack id this process was installed from, or <see langword="null"/>. A shipping copy outside
    /// <see cref="StandardLocation.InstallRoot"/> is refused before the profile is looked at.
    /// </param>
    /// <returns>
    /// The verdict. What could not be established about either root is in it, so that the caller can
    /// log it.
    /// </returns>
    public static InstallRootVerdict Judge(string dataRoot, string? installRoot, string? packId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);

        return StandardLocation.Judge(packId, installRoot) is { } refused
            ? InstallRootVerdict.Refused(refused.Sentence, refused.AsRootRefusal())
            : Judge(dataRoot, installRoot);
    }

    /// <summary>
    /// Judges both roots against the profile alone, for a process whose pack id does not matter.
    /// </summary>
    public static InstallRootVerdict Judge(string dataRoot, string? installRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);

        var data = Judge(dataRoot, JudgedRoot.Data, dataRoot, installRoot);

        if (!data.MayServe)
        {
            return data;
        }

        // One path would be judged twice with the same answer. A text comparison is enough here: it only
        // saves work.
        if (installRoot is not { Length: > 0 }
            || string.Equals(installRoot, dataRoot, StringComparison.OrdinalIgnoreCase))
        {
            return data;
        }

        var install = Judge(installRoot, JudgedRoot.Install, dataRoot, installRoot);

        if (!install.MayServe)
        {
            return install;
        }

        return (data.Unestablished, install.Unestablished) switch
        {
            (null, null) => InstallRootVerdict.MayServeHere,
            (null, not null) => install,
            (not null, null) => data,
            var (first, second) => InstallRootVerdict.CouldNotEstablish(BothUnestablished(first, second, dataRoot, installRoot)),
        };
    }

    /// <summary>Judges one root against the profile, and writes the refusal for it.</summary>
    private static InstallRootVerdict Judge(string root, JudgedRoot which, string dataRoot, string? installRoot)
    {
        var profile = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolderOption.DoNotVerify);

        if (profile is not { Length: > 0 })
        {
            return InstallRootVerdict.CouldNotEstablish(
                $"{NoProfile}, so BrowserAI cannot tell whether its {Noun(which)} '{root}' is a per-user one.");
        }

        // 1. Characters only, and first, because everything below opens a directory, and opening one on a
        // share that does not answer takes about 22 s. `\\?\C:\...` is no share: it is the long spelling of
        // a local path.
        var probe = root;

        if (VolumeIdentity.IsUncOrDeviceSpelling(root))
        {
            var afterPrefix = root.Length > 4 && root[1] is '\\' && root[2] is '?' or '.' && root[3] is '\\'
                ? root[4..]
                : null;

            if (afterPrefix is null || afterPrefix.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
            {
                return Refuse(
                    which,
                    root,
                    profile,
                    dataRoot,
                    installRoot,
                    "it is a UNC path, so the root is a share, not per-user storage");
            }

            // Without the prefix for the volume question only. CreateFileW takes either spelling, so everything
            // below gets the caller's own.
            probe = afterPrefix;
        }

        // 2. The drive letter's type, still without opening anything: a mapped letter is a share, also
        // behind a `subst`, and opening it could take the same 22 s.
        if (VolumeIdentity.Through(probe).Kind is VolumeKind.Network)
        {
            return Refuse(
                which,
                root,
                profile,
                dataRoot,
                installRoot,
                $"drive '{probe[..2]}' leads to a network drive, so the root is a share, not per-user storage");
        }

        // 3. Only now one directory open per side. A `subst` letter is not refused on sight: it resolves to
        // a real path, which may well be inside the profile.
        var (rootFinal, rootExisting) = VolumeIdentity.DeepestExistingFinalName(root, AncestorWalkLimit);

        if (Canonical(rootFinal) is not { } resolvedAncestor)
        {
            return InstallRootVerdict.CouldNotEstablish(
                $"The filesystem would not say what it calls '{rootExisting}', so BrowserAI cannot tell whether its {Noun(which)} '{root}' is inside this user's profile at '{profile}'. It is serving anyway. {UnseenAtRunTime}");
        }

        var (profileFinal, profileExisting) = VolumeIdentity.DeepestExistingFinalName(profile, AncestorWalkLimit);

        if (Canonical(profileFinal) is not { } resolvedProfile)
        {
            return InstallRootVerdict.CouldNotEstablish(
                $"The filesystem would not say what it calls this user's profile at '{profileExisting}', so BrowserAI cannot tell whether its {Noun(which)} '{root}' is inside it. It is serving anyway. {UnseenAtRunTime}");
        }

        // The part that was cut off to find an existing ancestor goes back on, so that a refusal names the
        // root itself. A part that does not exist cannot be a junction, so the judgement stays the same.
        var resolvedRoot = VolumeIdentity.Rejoined(resolvedAncestor, root, rootExisting);

        // The separator after the profile is needed: `C:\Users\ann-backup` is not inside `C:\Users\ann`.
        var inside = string.Equals(resolvedRoot, resolvedProfile, StringComparison.OrdinalIgnoreCase)
            || (resolvedRoot.Length > resolvedProfile.Length
                && resolvedRoot.StartsWith(resolvedProfile, StringComparison.OrdinalIgnoreCase)
                && resolvedRoot[resolvedProfile.Length] is '\\' or '/');

        return inside
            ? InstallRootVerdict.MayServeHere
            : Refuse(
                which,
                root,
                resolvedProfile,
                dataRoot,
                installRoot,
                string.Equals(resolvedRoot, root, StringComparison.OrdinalIgnoreCase)
                    ? "it is outside this user's profile, so it is not per-user storage"
                    : $"the filesystem calls it '{resolvedRoot}', which is outside this user's profile, so it is not per-user storage");
    }

    /// <summary>Joins two unestablished verdicts into one text that says their shared part once.</summary>
    internal static string BothUnestablished(string first, string second, string dataRoot, string? installRoot)
    {
        const string Served = " It is serving anyway. " + UnseenAtRunTime;

        if (first.StartsWith(NoProfile, StringComparison.Ordinal) && second.StartsWith(NoProfile, StringComparison.Ordinal))
        {
            return $"{NoProfile}, so BrowserAI cannot tell whether its data root '{dataRoot}' and its install root '{installRoot}' are per-user ones.";
        }

        return first.EndsWith(Served, StringComparison.Ordinal) && second.EndsWith(Served, StringComparison.Ordinal)
            ? $"{first[..^Served.Length]} {second[..^Served.Length]} It is serving anyway. {UnseenAtRunTimeForBoth}"
            : $"{first} {second}";
    }

    /// <summary>
    /// The final name without its extended-length prefix, or <see langword="null"/> for a UNC name.
    /// </summary>
    /// <remarks>A UNC name without its prefix would read as a local path and be compared as one.</remarks>
    private static string? Canonical(string? final)
    {
        if (final is null)
        {
            return null;
        }

        var stripped = final.StartsWith(VolumeIdentity.ExtendedLengthPrefix, StringComparison.Ordinal)
            ? final[VolumeIdentity.ExtendedLengthPrefix.Length..]
            : final;

        return stripped.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase) ? null : stripped;
    }

    /// <summary>What a sentence calls one of the two roots.</summary>
    private static string Noun(JudgedRoot which) =>
        which is JudgedRoot.Install ? "install root" : "data root";

    /// <summary>What a root that two users share costs, for a root BrowserAI could not judge.</summary>
    private const string UnseenAtRunTime =
        "If two Windows users share this root, nothing reports it at run time: the second user's background finds its pipe's name taken and exits, and applying an update ends every process under the install root, the other user's browsers included. This is the one line that would say so.";

    /// <summary>The same, said once for both roots.</summary>
    private const string UnseenAtRunTimeForBoth =
        "If two Windows users share these roots, nothing reports it at run time: the second user's background finds its pipe's name taken and exits, and applying an update ends every process under the install root, the other user's browsers included. This is the one line that would say so.";

    /// <summary>What a verdict says when Windows reports no profile for this user, as a clause.</summary>
    private const string NoProfile = "Windows reported no profile directory for this user";

    /// <summary>
    /// The refusal for the log. It names both roots and the remedy for the one at fault, because each
    /// root is moved by a setting that cannot move the other.
    /// </summary>
    private static string Sentence(
        JudgedRoot which,
        string root,
        string profile,
        string dataRoot,
        string? installRoot,
        string why) =>
        $"BrowserAI will not serve out of the {Noun(which)} '{root}': {why}. "

        + "A root two Windows users can both reach is unsafe in a way nothing reports at run time: the background's pipe is named for its roots and open only to the user who made it, so the second user's background finds the name taken and exits, leaving that user's clients with no background; and applying an update ends every process under the install root, the other user's browsers included. "
        + (installRoot is { Length: > 0 } installed
            ? $"Its two roots are the data root '{dataRoot}' and the install root '{installed}'. "
            : $"This build is not installed, so its one root is the data root '{dataRoot}'. ")
        + "Recovery: " + Remedy(which, profile)

        // The log is written under the root and a background writes its refusal into its record there, so
        // the sentence does not say that nothing was written.
        + $"Nothing was started, and no session or browser was created under '{root}'. "
        + "A refused start leaves this line in the log and, for a background, the refusal in its record under the data root, which every relay answers each call from.";

    /// <summary>
    /// What puts a refused root right, as a clause that starts with what to do and ends with a space. A
    /// relay says it too, on every call.
    /// </summary>
    // A shipping install is told its standard folder and no other, because it may be nowhere else.
    private static string Remedy(JudgedRoot which, string profile) =>
        which is JudgedRoot.Install
            ? $"uninstall this copy, then run BrowserAI.exe again without --installto, which installs it into this user's LocalAppData folder; that folder has to be inside '{profile}'. "
            : $"give BrowserAI a data root under '{profile}'. The shipping install keeps its data in this user's LocalAppData folder, which has to be inside the profile. A build started with --data-root has to be handed a folder there: a developer's background, or the suite's test install, whose installer's {LocalAppDataPaths.RootVariable} becomes --data-root. The installer's --installto cannot help here: it moves the install root and never the data root. ";

    /// <summary>The refusing verdict: the whole sentence for the log, and its parts for a relay.</summary>
    private static InstallRootVerdict Refuse(
        JudgedRoot which,
        string root,
        string profile,
        string dataRoot,
        string? installRoot,
        string why) =>
        InstallRootVerdict.Refused(
            Sentence(which, root, profile, dataRoot, installRoot, why),
            new RootRefusal(which, root, why, Remedy(which, profile).TrimEnd()));
}

/// <summary>
/// A refused root in the parts a relay's sentence is made of. The background writes them into its
/// record, and every relay answers its calls with them.
/// </summary>
/// <param name="Which">Which root was refused.</param>
/// <param name="Root">The root, as the refusing process resolved it.</param>
/// <param name="Why">What is wrong with it, as a clause.</param>
/// <param name="Remedy">What puts it right, as a clause that starts with what to do.</param>
internal sealed record RootRefusal(JudgedRoot Which, string Root, string Why, string Remedy)
{
    /// <summary>What a sentence calls the refused root.</summary>
    public string Noun => Which is JudgedRoot.Install ? "install root" : "data root";
}

/// <summary>
/// Which of this process's two roots is judged. It picks the noun and the remedy; the test is the
/// same for both.
/// </summary>
internal enum JudgedRoot
{
    /// <summary>The data root: browsers, session index and log.</summary>
    Data,

    /// <summary>The install root: the binary.</summary>
    Install,
}

/// <summary>
/// What <see cref="InstallRootScope.Judge(string, string?)"/> concluded: it may serve, it may not,
/// or it may because the question could not be settled, which is logged.
/// </summary>
internal sealed record InstallRootVerdict
{
    /// <summary>The root is inside this user's profile.</summary>
    public static readonly InstallRootVerdict MayServeHere = new() { MayServe = true };

    /// <summary>Whether BrowserAI may serve out of this root.</summary>
    public required bool MayServe { get; init; }

    /// <summary>
    /// The whole refusal, or <see langword="null"/> when <see cref="MayServe"/> is
    /// <see langword="true"/>.
    /// </summary>
    public string? Refusal { get; init; }

    /// <summary>
    /// What kept the question from being settled, or <see langword="null"/>. BrowserAI serves and logs
    /// it.
    /// </summary>
    public string? Unestablished { get; init; }

    /// <summary>
    /// The refusal in its parts, for the background's record and the relays that read it, or
    /// <see langword="null"/> when <see cref="MayServe"/> is <see langword="true"/>.
    /// </summary>
    public RootRefusal? Detail { get; init; }

    /// <summary>Builds the refusing verdict.</summary>
    /// <param name="refusal">The whole sentence.</param>
    /// <param name="detail">The same refusal in its parts.</param>
    public static InstallRootVerdict Refused(string refusal, RootRefusal detail) =>
        new() { MayServe = false, Refusal = refusal, Detail = detail };

    /// <summary>Builds the undecided verdict, which still serves.</summary>
    public static InstallRootVerdict CouldNotEstablish(string why) =>
        new() { MayServe = true, Unestablished = why };
}
