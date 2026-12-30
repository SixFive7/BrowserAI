// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BrowserAI.Sessions;

/// <summary>
/// One session directory, together with every name derived from it: the mutex, the lock file, the
/// data file and the index key.
/// </summary>
/// <remarks>
/// <para>
/// The one place those names come from, behind <c>CanonicalPath</c>, the one place a path is
/// normalised. Two spellings of one directory would be two identities, and a lock on one guards
/// nothing on the other.
/// </para>
/// <para>
/// A mutex name may hold no backslash after <c>Global\</c>, so the path is hashed. The hashed
/// string is upper-cased, so that <c>c:\a</c> and <c>C:\A</c> are one session. The path that is
/// opened is not: Windows can make one directory case-sensitive, and an upper-cased path under it
/// does not exist.
/// </para>
/// </remarks>
internal sealed class SessionPath
{
    /// <summary>
    /// Windows' <c>MAX_PATH</c>, terminating null included. .NET is not bound by it, but
    /// <c>CreateProcessW</c>'s working directory is, so a directory can be created and then be
    /// unusable to start a browser in.
    /// </summary>
    public const int MaxPath = 260;

    /// <summary>The suffix SQLite adds to the store's own path. <c>-wal</c> is as long.</summary>
    private const string WalIndexSuffix = "-shm";

    /// <summary>
    /// The longest a session directory may be: <see cref="MaxPath"/> less its terminator and less the
    /// longest name anything puts directly inside it. That is SQLite's <c>browserai.data-shm</c>: its
    /// file opens are bound by <c>MAX_PATH</c> too, and fail with <c>SQLITE_CANTOPEN</c>. A rollback
    /// journal would be longer, and the store makes none.
    /// </summary>
    /// <remarks>
    /// Asked here and not in <c>CanonicalPath</c>, because <c>browserai_list</c> may name a directory
    /// of any depth.
    /// </remarks>
    public static readonly int LongestSessionDirectory =
        MaxPath - 1 - Math.Max(
            1 + SessionLayout.DataFileName.Length + WalIndexSuffix.Length,
            1 + SessionLayout.OutputFolderName.Length);

    /// <summary>
    /// The order in which BrowserAI's answers and its page give sessions: by the path of their folder, without
    /// regard to case. A reader finds a session where it stood, and one that opens or closes moves no other.
    /// </summary>
    public static StringComparer ByFolder => StringComparer.OrdinalIgnoreCase;

    private SessionPath(string fullPath)
    {
        FullPath = fullPath;

        // The only string that is ever hashed. Invariant, because a culture-sensitive ToUpper gives another
        // string on a Turkish machine.
        Key = fullPath.ToUpperInvariant();
        Hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key)));
        MutexName = LockScopes.PerDirectoryPrefix + Hash[..LockScopes.PerDirectoryHashLength];
        IndexKey = Hash;
        LockFile = Path.Combine(fullPath, SessionLayout.LockFileName);
        DataFile = Path.Combine(fullPath, SessionLayout.DataFileName);
    }

    /// <summary>The absolute directory in the casing of the file system, without a trailing separator. Everything that touches the file system uses this.</summary>
    public string FullPath { get; }

    /// <summary>The upper-cased form: the identity, and never a path to open.</summary>
    public string Key { get; }

    /// <summary>The SHA-256 of <see cref="Key"/>, as upper-case hex.</summary>
    public string Hash { get; }

    /// <summary>The per-directory mutex: <c>Global\BrowserAI-{hash[..32]}</c>. Held only while the directory is created or taken.</summary>
    public string MutexName { get; }

    /// <summary>The session index's file name for this directory: the full hash.</summary>
    public string IndexKey { get; }

    /// <summary>The absolute path of <c>browserai.lock</c>, which a liveness probe opens and a holder keeps open.</summary>
    public string LockFile { get; }

    /// <summary>The absolute path of <c>browserai.data</c>.</summary>
    public string DataFile { get; }

    /// <summary>
    /// Every name a session derives from a directory <c>CanonicalPath</c> has already answered for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It normalises nothing. It refuses a volume root and a path too long, which are legitimate for
    /// <c>browserai_list</c> and never a session directory.
    /// </para>
    /// <para>
    /// The refusals carry no <c>paramName</c>, because their message reaches the calling model and
    /// .NET would add <c>(Parameter 'canonical')</c> to it.
    /// </para>
    /// </remarks>
    /// <param name="canonical">A directory as <c>CanonicalPath.Of</c> answered it.</param>
    /// <returns>The session path and every name derived from it.</returns>
    /// <exception cref="ArgumentException">
    /// The path is empty, a volume root, or too long to hold a session.
    /// </exception>
    public static SessionPath For(string canonical)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonical);

        // `C:\` trims to `C:`, which means the current directory on that drive.
        var trimmed = canonical.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (trimmed.Length is 0 || trimmed.EndsWith(':', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"'{canonical}' is a volume root, not a session directory. A session directory must be a real directory on the volume.");
        }

        // Refused here, or the session would be created and then fail with a message about the browser or
        // the store and not about the path.
        if (trimmed.Length > LongestSessionDirectory)
        {
            throw new ArgumentException(
                $"'{trimmed}' is {trimmed.Length.ToString(CultureInfo.InvariantCulture)} characters, and a session directory may be at most "
                + $"{LongestSessionDirectory.ToString(CultureInfo.InvariantCulture)}. BrowserAI creates '{SessionLayout.DataFileName}' and "
                + $"'{SessionLayout.OutputFolderName}' inside the directory you name, and Windows still bounds a database open and a child's working "
                + $"directory at {MaxPath.ToString(CultureInfo.InvariantCulture)} characters even where .NET does not -- so the directory would be "
                + "created and the session would then fail to open, with a message about the browser, not about the path. Name a path at least "
                + $"{(trimmed.Length - LongestSessionDirectory).ToString(CultureInfo.InvariantCulture)} character(s) shorter.");
        }

        return new SessionPath(trimmed);
    }
}
