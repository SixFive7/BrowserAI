// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A real drive letter, defined for this logon session: a <c>subst</c> or a mapped network drive.
/// </summary>
/// <remarks>
/// <para>
/// <c>DefineDosDeviceW</c> is what <c>subst</c> calls, and with <c>DDD_RAW_TARGET_PATH</c> it
/// writes the same link as <c>net use</c>, so <c>GetDriveTypeW</c> answers <c>DRIVE_REMOTE</c>. It
/// needs no administrator rights, contacts no server, and the letter goes with
/// <see cref="Dispose"/>.
/// </para>
/// <para>
/// Letters are taken upward from E:, while <c>SessionIndexTests.FirstUnmountedDriveLetter</c>
/// searches downward from Z:, so that the two do not meet when they run at the same time.
/// </para>
/// <para>
/// A letter outlives its process, and one that leads to a host that does not answer makes every PowerShell on
/// the PC start with an error. So a second name beside the letter says which process made it, and
/// <see cref="ReclaimLeftBehind"/> takes away what a stopped run left. Such a name is a definition like the
/// letter itself: only this logon session has it, and it is gone at the next sign-in.
/// </para>
/// </remarks>
internal sealed partial class DosDeviceAlias : IDisposable
{
    private const uint RawTargetPath = 0x00000001;
    private const uint RemoveDefinition = 0x00000002;
    private const uint OnlyThisTarget = 0x00000004;
    private const uint TellNobody = 0x00000008;

    private const string Letters = "EFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>The object manager's prefix of a DOS path. Windows puts it before every target that is not raw.</summary>
    private const string DosPath = @"\??\";

    /// <summary>What the name that says who made a letter begins with. The letter follows.</summary>
    private const string MakerPrefix = "BrowserAI.Tests.DriveLetter.";

    /// <summary>The share that a test's network drive leads to. Nothing answers there.</summary>
    public const string UnreachableShare = @"10.255.255.1\share";

    private static readonly (int ProcessId, long Created) Self = (Environment.ProcessId, ProcessIdentity.CreationTimeOf(Environment.ProcessId));

    private static readonly Lock Gate = new();

    private readonly string _maker;
    private bool _removed;

    private DosDeviceAlias(string letter, string target, string maker)
    {
        Letter = letter;
        Target = target;
        _maker = maker;
    }

    /// <summary>The device name, such as <c>X:</c>, without a backslash.</summary>
    public string Letter { get; }

    /// <summary>What the letter was defined as.</summary>
    public string Target { get; }

    public string Root => Letter + @"\";

    /// <summary>A <c>subst</c>: a letter that stands for a local folder, or for a share written as <c>\\host\share</c>.</summary>
    public static DosDeviceAlias Substituting(string directory) => Define(directory, raw: false, Self);

    /// <summary>The same in the name of another process, or beside a program that takes the same letter.</summary>
    /// <param name="directory">The folder.</param>
    /// <param name="maker">The process that counts as its maker, or <see langword="null"/> for this one.</param>
    /// <param name="othersFolder">
    /// Asked with each letter that was free a moment ago: the folder another program gives it now, or
    /// <see langword="null"/>.
    /// </param>
    internal static DosDeviceAlias SubstitutingBeside(string directory, (int ProcessId, long Created)? maker = null, Func<string, string?>? othersFolder = null) =>
        Define(directory, raw: false, maker ?? Self, othersFolder);

    /// <summary>
    /// A mapped network drive: a letter that resolves through the SMB redirector.
    /// </summary>
    /// <param name="hostAndShare">
    /// The <c>host\share</c> part. Name one that fails fast: a dead host name costs more than
    /// twenty seconds if a test ever reaches it.
    /// </param>
    public static DosDeviceAlias MappedTo(string hostAndShare) =>
        Define($@"\Device\LanmanRedirector\;{{letter}}0000000000012345\{hostAndShare}", raw: true, Self);

    public string PathTo(string relative) => Root + relative;

    /// <summary>
    /// Takes away each letter that a stopped run left behind, and gives a line for each. A letter is taken only
    /// when the name beside it says that a process of the suite made it, that process is gone, and the letter
    /// still stands for what that process gave it.
    /// </summary>
    /// <param name="scratchRoots">The folders below which a letter may stand for a folder.</param>
    public static List<string> ReclaimLeftBehind(params IReadOnlyList<string> scratchRoots)
    {
        ArgumentNullException.ThrowIfNull(scratchRoots);

        var left = new List<(char Letter, string Maker, int ProcessId, string Target)>();
        var acted = new List<string>();

        lock (Gate)
        {
            // All are found before the first goes, because one letter can lead to a folder on another.
            foreach (var candidate in Letters)
            {
                foreach (var maker in DefinitionsOf(MakerPrefix + candidate))
                {
                    if (Parse(maker) is not { } made
                        || ProcessIdentity.IsAlive(made.ProcessId, made.Created)
                        || !IsTheSuites(made.Target, scratchRoots))
                    {
                        continue;
                    }

                    left.Add((candidate, maker, made.ProcessId, made.Target));
                }
            }

            foreach (var (candidate, maker, processId, target) in left)
            {
                var letter = $"{candidate}:";

                if (DefinitionsOf(letter).Contains(target, StringComparer.Ordinal))
                {
                    Remove(letter, target);
                    acted.Add($"took away {letter}, which stood for {target}: process {processId.ToString(CultureInfo.InvariantCulture)} made it and is gone");
                }

                Remove(MakerPrefix + candidate, maker);
            }
        }

        return acted;
    }

    /// <summary>What a letter stands for now, the newest definition first. Empty when nothing is defined on it.</summary>
    internal static IReadOnlyList<string> Definitions(string letter)
    {
        lock (Gate)
        {
            return DefinitionsOf(letter);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        bool survived;

        lock (Gate)
        {
            if (_removed)
            {
                return;
            }

            Remove(Letter, Target);
            Remove(MakerPrefix + Letter[0], _maker);
            _removed = true;

            // Read back before the lock is let go: another test can take the letter as soon as it is free.
            survived = DefinitionsOf(Letter).Contains(Target, StringComparer.Ordinal);
        }

        if (survived)
        {
            throw new InvalidOperationException(
                $"The alias '{Letter}' -> '{Target}' could not be removed. Remove it before running this suite again: subst {Letter} /d.");
        }
    }

    private static DosDeviceAlias Define(string target, bool raw, (int ProcessId, long Created) owner, Func<string, string?>? othersFolder = null)
    {
        lock (Gate)
        {
            foreach (var candidate in Letters)
            {
                var letter = $"{candidate}:";

                if (DefinitionsOf(letter).Count > 0)
                {
                    continue;
                }

                if (othersFolder?.Invoke(letter) is { } others)
                {
                    Add(0, letter, others);
                }

                var resolved = target.Replace("{letter}", letter, StringComparison.Ordinal);

                // VolumeIdentity knows a subst by the same prefix. The two separators of a share are then written
                // as `UNC\`.
                var stored = raw ? resolved
                    : resolved.StartsWith(@"\\", StringComparison.Ordinal) ? $@"{DosPath}UNC\{resolved[2..]}"
                    : DosPath + resolved;
                var maker = string.Create(CultureInfo.InvariantCulture, $"{owner.ProcessId} {owner.Created} {stored}");

                // Who makes it goes first, so that a run that is stopped in between leaves no letter without it.
                Add(RawTargetPath | TellNobody, MakerPrefix + candidate, maker);
                Add(raw ? RawTargetPath : 0, letter, resolved);

                // Read back, because with a letter that holds something else every test proves nothing.
                var found = DefinitionsOf(letter);

                if (found.Count is 1 && string.Equals(found[0], stored, StringComparison.Ordinal))
                {
                    return new DosDeviceAlias(letter, stored, maker);
                }

                Remove(letter, stored);
                Remove(MakerPrefix + candidate, maker);

                if (!found.Contains(stored, StringComparer.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"'{letter}' was defined as '{resolved}' and reads back as '{string.Join("', '", found)}' rather than as '{stored}'.");
                }

                // Another program took the same letter at the same moment. Windows keeps both, the newest in front,
                // so this one takes its own away and goes on with the next letter.
            }
        }

        throw new InvalidOperationException(
            "Every drive letter from E: to Z: is already defined, so a drive-letter alias cannot be created on this machine.");
    }

    private static void Add(uint flags, string name, string target)
    {
        if (!DefineDosDeviceW(flags, name, target))
        {
            throw new InvalidOperationException(
                $"DefineDosDeviceW could not define '{name}' as '{target}' (error {Marshal.GetLastPInvokeError()}). This test proves nothing without a real alias.");
        }
    }

    /// <summary>
    /// Takes away one definition and leaves any other of the same name. Whether it went is read afterwards,
    /// because the call can leave it and still say that it worked.
    /// </summary>
    private static void Remove(string name, string target) =>
        _ = DefineDosDeviceW(RemoveDefinition | RawTargetPath | OnlyThisTarget, name, target);

    /// <summary>Takes away what a test had another program give a letter.</summary>
    internal static void TakeAwayTheOthers(string letter, string folder)
    {
        lock (Gate)
        {
            Remove(letter, DosPath + folder);
        }
    }

    /// <summary>The process and the target out of the name beside a letter, or <see langword="null"/>.</summary>
    private static (int ProcessId, long Created, string Target)? Parse(string maker)
    {
        var parts = maker.Split(' ', 3);

        return parts.Length is 3
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var created)
                ? (processId, created, parts[2])
                : null;
    }

    /// <summary>Whether a letter leads to what only the suite gives one: its own unreachable share, or a folder below one of its scratch roots.</summary>
    private static bool IsTheSuites(string target, IReadOnlyList<string> scratchRoots)
    {
        var path = target;

        // A subst of a folder on another subst: the folder it leads to in the end is what counts.
        for (var letters = 0; path.StartsWith(DosPath, StringComparison.Ordinal) && letters < Letters.Length; letters++)
        {
            path = path[DosPath.Length..];

            if (path.Length > 2 && path[1] is ':' && DefinitionsOf(path[..2]) is [var leadsTo, ..] && leadsTo.StartsWith(DosPath, StringComparison.Ordinal))
            {
                path = leadsTo + path[2..];
            }
        }

        return path.EndsWith($@"\{UnreachableShare}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($@"\{UnreachableShare}\", StringComparison.OrdinalIgnoreCase)
            || scratchRoots.Any(root => WindowWatch.IsUnder(path + "\\", root));
    }

    /// <summary>What a name stands for now, the newest definition first. Empty when nothing is defined on it.</summary>
    /// <remarks>
    /// It refuses a caller that does not hold <see cref="Gate"/>, because outside the lock the
    /// letter may already be another test's.
    /// </remarks>
    private static unsafe List<string> DefinitionsOf(string name)
    {
        if (!Gate.IsHeldByCurrentThread)
        {
            throw new InvalidOperationException(
                "A drive letter was read outside the lock that hands the letters out, so what it stands for may be another arm's alias.");
        }

        const int Capacity = 4096;
        var buffer = stackalloc char[Capacity];
        var length = QueryDosDeviceW(name, buffer, Capacity);

        // One text behind the other, each with a zero at its end, and an empty one after the last.
        return [.. new string(buffer, 0, (int)length).Split('\0', StringSplitOptions.RemoveEmptyEntries)];
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DefineDosDeviceW(uint dwFlags, string lpDeviceName, string lpTargetPath);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint QueryDosDeviceW(string lpDeviceName, char* lpTargetPath, uint ucchMax);
}
