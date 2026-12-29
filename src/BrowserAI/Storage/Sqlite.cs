// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Storage;

/// <summary>
/// The entry points and constants of the SQLite that is compiled from <c>third-party/sqlite</c> and linked
/// into this executable.
/// </summary>
/// <remarks>
/// <para>
/// In the published binary the linker resolves every entry point from the static archive
/// (<c>build/Sqlite.targets</c>), so no library is loaded. In a CoreCLR host, which is how the test suite
/// runs this code, <c>e_sqlite3</c> is a loose DLL out of a package; that is why the module has this name.
/// That DLL is built with other flags than the archive, so a fault of the archive shows only in the
/// published binary.
/// </para>
/// <para>
/// Every declaration carries <c>DllImportSearchPath.SafeDirectories</c>. <c>System32</c>, which the Win32
/// declarations use, does not cover the application directory and would not find the DLL beside the host.
/// The value has to be the same everywhere, and nothing checks it: the runtime caches a loaded library by
/// module name, so a wrong declaration works until it happens to be the first one called. The attribute is
/// not valid on a class, so it is repeated.
/// </para>
/// </remarks>
internal static partial class Sqlite
{
    /// <summary>The module every declaration here binds. <c>DirectPInvoke</c> in <c>build/Sqlite.targets</c> names the same one.</summary>
    public const string Module = "e_sqlite3";

    /// <summary>What is reported when the library answers with no version at all.</summary>
    public const string UnknownVersion = "<unknown>";

    /// <summary><c>SQLITE_OK</c>.</summary>
    public const int Ok = 0;

    /// <summary><c>SQLITE_ERROR</c>: a generic failure; <c>sqlite3_errmsg</c> says which.</summary>
    public const int GenericError = 1;

    /// <summary><c>SQLITE_BUSY</c>: another connection holds a lock this one needs.</summary>
    public const int Busy = 5;

    /// <summary><c>SQLITE_READONLY</c>: a write into a database, or a file beside it, that could be opened for reading only.</summary>
    public const int ReadOnly = 8;

    /// <summary><c>SQLITE_CANTOPEN</c>: the file could not be opened or created.</summary>
    public const int CannotOpen = 14;

    /// <summary><c>SQLITE_IOERR</c>: Windows refused an operation on one of the database's files.</summary>
    /// <remarks>
    /// Most of these are real disk faults. One passes by itself: a reader that maps or locks the shared memory of
    /// a database whose holder is just dying. <see cref="Sessions.SessionLock.ReadStoreAsync"/> waits that one out.
    /// </remarks>
    public const int IoError = 10;

    /// <summary><c>SQLITE_MISUSE</c>: the library was used wrongly.</summary>
    /// <remarks>It does not cover a library that was never initialised. That one crashes the process; see <see cref="EnsureInitialized"/>.</remarks>
    public const int Misuse = 21;

    /// <summary><c>SQLITE_RANGE</c>: a bind index outside the statement's parameters.</summary>
    public const int Range = 25;

    /// <summary><c>SQLITE_NOTADB</c>: the file is not a database.</summary>
    public const int NotADatabase = 26;

    /// <summary><c>SQLITE_ROW</c>: <c>sqlite3_step</c> produced a row.</summary>
    public const int Row = 100;

    /// <summary><c>SQLITE_DONE</c>: <c>sqlite3_step</c> finished.</summary>
    public const int Done = 101;

    /// <summary><c>SQLITE_OPEN_READONLY</c>.</summary>
    public const int OpenReadOnly = 0x00000001;

    /// <summary><c>SQLITE_OPEN_READWRITE</c>.</summary>
    public const int OpenReadWrite = 0x00000002;

    /// <summary><c>SQLITE_OPEN_CREATE</c>.</summary>
    public const int OpenCreate = 0x00000004;

    /// <summary><c>SQLITE_OPEN_URI</c>: the name is read as a <c>file:</c> URI, so its query can carry <c>immutable=1</c>.</summary>
    public const int OpenUri = 0x00000040;

    /// <summary><c>SQLITE_LIMIT_LENGTH</c>, the longest value or row, in bytes, for <see cref="Limit"/>.</summary>
    public const int LimitLength = 0;

    /// <summary><c>SQLITE_INTEGER</c>, a column type.</summary>
    public const int TypeInteger = 1;

    /// <summary><c>SQLITE_TEXT</c>, a column type.</summary>
    public const int TypeText = 3;

    /// <summary><c>SQLITE_BLOB</c>, a column type.</summary>
    public const int TypeBlob = 4;

    /// <summary><c>SQLITE_NULL</c>, a column type.</summary>
    public const int TypeNull = 5;

    /// <summary><c>SQLITE_TRANSIENT</c>: SQLite copies the bound bytes before the bind returns.</summary>
    /// <remarks>
    /// Never <c>SQLITE_STATIC</c> from managed code: a bound array is pinned only during the call, and the
    /// garbage collector may move it afterwards while SQLite still reads the old address.
    /// </remarks>
    public static IntPtr Transient { get; } = new(-1);

    /// <summary>The compile options <c>build/Sqlite.targets</c> passes, spelled the way <c>PRAGMA compile_options</c> reports them.</summary>
    /// <remarks>
    /// <para>
    /// SQLite reports some options with their value and some without, so this list cannot be derived from the
    /// compiler switches; a test holds the two together. Keep a value where it is reported, because a check by
    /// name alone lets <c>DQS=3</c>, the default, pass for <c>DQS=0</c>.
    /// </para>
    /// <para>
    /// <c>THREADSAFE</c> is not in the list because it has to hold for every library this code runs on, the
    /// loose DLL of a test host included; <see cref="RequireASupportedBuild"/> checks it. It departs from the
    /// recommended set of sqlite.org, whose <c>SQLITE_THREADSAFE=0</c> is right only for a program that makes
    /// every call on one thread.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> IntendedCompileOptions { get; } =
    [
        "DEFAULT_MEMSTATUS=0",
        "DEFAULT_WAL_SYNCHRONOUS=1",
        "DQS=0",
        "LIKE_DOESNT_MATCH_BLOBS",
        "MAX_EXPR_DEPTH=0",
        "OMIT_AUTOINIT",
        "OMIT_DECLTYPE",
        "OMIT_DEPRECATED",
        "OMIT_PROGRESS_CALLBACK",
        "OMIT_SHARED_CACHE",
        "STRICT_SUBTYPE",
        "USE_ALLOCA",
    ];

    /// <summary>The version of the linked SQLite, asked from the library itself.</summary>
    public static string Version => Marshal.PtrToStringUTF8(LibVersion()) ?? UnknownVersion;

    /// <summary>Every option <c>PRAGMA compile_options</c> reports for the library this process is bound to.</summary>
    public static IReadOnlyList<string> CompileOptions => LazyCompileOptions.Value;

    /// <summary>The intended options this library does not report.</summary>
    /// <remarks>Empty in the published binary. Not empty in a test host, whose loose DLL is built with other flags.</remarks>
    public static IReadOnlyList<string> MissingIntendedCompileOptions =>
        [.. IntendedCompileOptions.Where(option => !CompileOptions.Contains(option, StringComparer.Ordinal))];

    /// <summary>For the startup record: whether the linked library is the build this tree intends, and what is missing when it is not.</summary>
    /// <remarks>
    /// It reports and never throws, because a startup must not fail over a question about storage. A test reads
    /// it from the published binary's log. The <c>catch</c> does not cover a library that was never initialised:
    /// that is a crash and not an exception.
    /// </remarks>
    public static string BuildReport
    {
        get
        {
            try
            {
                RequireASupportedBuild();

                var missing = MissingIntendedCompileOptions;

                return missing.Count is 0
                    ? "intended"
                    : "missing " + string.Join(',', missing);
            }
            catch (Exception failure) when (failure is SqliteException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                return $"<unavailable: {failure.Message}>";
            }
        }
    }

    /// <summary>Calls <c>sqlite3_initialize</c> once, before anything else in this library is used.</summary>
    /// <remarks>
    /// Required, because the archive is compiled with <c>SQLITE_OMIT_AUTOINIT</c>. Without this call the first
    /// <c>sqlite3_open_v2</c> of the published binary is an access violation (0xC0000005), which no <c>catch</c>
    /// sees. A test host does not show it, because its loose DLL initialises itself.
    /// </remarks>
    public static void EnsureInitialized()
    {
        lock (InitialisationGate)
        {
            if (_initialised)
            {
                return;
            }

            var result = Initialize();

            if (result is not Ok)
            {
                throw new SqliteException(
                    result,
                    $"sqlite3_initialize failed with result {result}. Nothing in this library can be used until it succeeds.");
            }

            _initialised = true;
        }
    }

    /// <summary>Refuses a library that was compiled without its mutexes.</summary>
    /// <remarks>Storage is reached from several threads, and a library built with <c>SQLITE_THREADSAFE=0</c> corrupts quietly there.</remarks>
    /// <exception cref="SqliteException">The library reports neither <c>THREADSAFE=1</c> nor <c>THREADSAFE=2</c>.</exception>
    public static void RequireASupportedBuild()
    {
        EnsureInitialized();

        // Serialized (1) and multi-thread (2) both keep the mutexes. A library that reports neither is refused as well.
        if (CompileOptions.Contains("THREADSAFE=1", StringComparer.Ordinal)
            || CompileOptions.Contains("THREADSAFE=2", StringComparer.Ordinal))
        {
            return;
        }

        throw new SqliteException(
            Misuse,
            "The linked SQLite does not report THREADSAFE=1 or THREADSAFE=2, so its mutexes may have been compiled out. "
            + "BrowserAI uses SQLite on several threads at once, and a library without mutexes corrupts quietly "
            + "instead of failing. It reports: "
            + (CompileOptions.Count is 0 ? "nothing at all." : string.Join(", ", CompileOptions)));
    }

    /// <summary>The text for a result code without a connection. <c>sqlite3_errmsg</c> says more, but needs a handle.</summary>
    public static string Describe(int result) =>
        Marshal.PtrToStringUTF8(ErrorString(result)) ?? $"result {result}";

    private static Lazy<IReadOnlyList<string>> LazyCompileOptions { get; } = new(ReadCompileOptions);

    private static readonly Lock InitialisationGate = new();

    private static bool _initialised;

    private static IReadOnlyList<string> ReadCompileOptions()
    {
        // The options belong to the library and not to a database, so an in-memory one answers without a file.
        using var database = SqliteDatabase.OpenInMemory();

        return database.Query("PRAGMA compile_options;");
    }

    /// <summary><c>int sqlite3_initialize(void)</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_initialize")]
    private static partial int Initialize();

    /// <summary><c>const char *sqlite3_libversion(void)</c>: a constant inside the library, never freed. It needs no <c>sqlite3_initialize</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_libversion")]
    private static partial IntPtr LibVersion();

    /// <summary><c>const char *sqlite3_errstr(int)</c>: a constant inside the library, never freed.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_errstr")]
    private static partial IntPtr ErrorString(int result);

    /// <summary><c>int sqlite3_open_v2(const char*, sqlite3**, int, const char*)</c>.</summary>
    /// <remarks>
    /// The handle normally comes back on failure too. It carries the error message and must still be closed.
    /// It is invalid only when the allocation itself failed.
    /// </remarks>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_open_v2", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int OpenV2(string filename, out SqliteDatabaseHandle database, int flags, string? vfs);

    /// <summary><c>int sqlite3_close_v2(sqlite3*)</c>: releases the connection, or defers that until the last statement goes.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_close_v2")]
    internal static partial int CloseV2(IntPtr database);

    /// <summary><c>const char *sqlite3_errmsg(sqlite3*)</c>: UTF-8, owned by the connection.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_errmsg")]
    internal static partial IntPtr ErrorMessage(SqliteDatabaseHandle database);

    /// <summary><c>int sqlite3_busy_timeout(sqlite3*, int)</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_busy_timeout")]
    internal static partial int BusyTimeout(SqliteDatabaseHandle database, int milliseconds);

    /// <summary><c>int sqlite3_limit(sqlite3*, int id, int newVal)</c>. It answers with the limit from before, and never fails.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_limit")]
    internal static partial int Limit(SqliteDatabaseHandle database, int id, int value);

    /// <summary><c>int sqlite3_exec(sqlite3*, const char*, callback, void*, char**)</c>.</summary>
    /// <remarks>
    /// Always pass <see cref="IntPtr.Zero"/> for the error message: SQLite allocates that string and wants
    /// <c>sqlite3_free</c> for it, and <see cref="ErrorMessage"/> gives the same text.
    /// </remarks>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_exec", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int Exec(SqliteDatabaseHandle database, string sql, IntPtr callback, IntPtr argument, IntPtr errorMessage);

    /// <summary><c>sqlite3_int64 sqlite3_last_insert_rowid(sqlite3*)</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_last_insert_rowid")]
    internal static partial long LastInsertRowId(SqliteDatabaseHandle database);

    /// <summary><c>int sqlite3_changes(sqlite3*)</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_changes")]
    internal static partial int Changes(SqliteDatabaseHandle database);

    /// <summary><c>int sqlite3_prepare_v2(sqlite3*, const char*, int, sqlite3_stmt**, const char**)</c>. It compiles the first statement and ignores the rest.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_prepare_v2", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int PrepareV2(SqliteDatabaseHandle database, string sql, int byteCount, out SqliteStatementHandle statement, IntPtr tail);

    /// <summary><c>int sqlite3_step(sqlite3_stmt*)</c>: <see cref="Row"/>, <see cref="Done"/> or a failure.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_step")]
    internal static partial int Step(SqliteStatementHandle statement);

    /// <summary><c>int sqlite3_finalize(sqlite3_stmt*)</c>. Its result is the last step's error and not this call's; the statement is destroyed either way.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_finalize")]
    internal static partial int FinalizeStatement(IntPtr statement);

    /// <summary><c>int sqlite3_bind_text(sqlite3_stmt*, int, const char*, int, void(*)(void*))</c>.</summary>
    /// <remarks>
    /// Never pass <c>-1</c> for the byte count: SQLite then reads to the first zero byte and cuts a value that
    /// carries U+0000. Zero-terminate the array, so that its pointer is never null.
    /// </remarks>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_bind_text")]
    internal static partial int BindText(SqliteStatementHandle statement, int index, byte[] value, int byteCount, IntPtr destructor);

    /// <summary><c>int sqlite3_bind_blob(sqlite3_stmt*, int, const void*, int, void(*)(void*))</c>. Never pass a zero-length array: its pointer is null, which binds SQL <c>NULL</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_bind_blob")]
    internal static partial int BindBlob(SqliteStatementHandle statement, int index, byte[] value, int byteCount, IntPtr destructor);

    /// <summary><c>int sqlite3_bind_int64(sqlite3_stmt*, int, sqlite3_int64)</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_bind_int64")]
    internal static partial int BindInt64(SqliteStatementHandle statement, int index, long value);

    /// <summary><c>int sqlite3_bind_null(sqlite3_stmt*, int)</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_bind_null")]
    internal static partial int BindNull(SqliteStatementHandle statement, int index);

    /// <summary><c>int sqlite3_column_type(sqlite3_stmt*, int)</c>: one of the <c>Type*</c> constants.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_column_type")]
    internal static partial int ColumnType(SqliteStatementHandle statement, int index);

    /// <summary><c>sqlite3_int64 sqlite3_column_int64(sqlite3_stmt*, int)</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_column_int64")]
    internal static partial long ColumnInt64(SqliteStatementHandle statement, int index);

    /// <summary><c>const unsigned char *sqlite3_column_text(sqlite3_stmt*, int)</c>: UTF-8, owned by the statement.</summary>
    /// <remarks>Call this before <see cref="ColumnBytes"/>: it converts the value in place, and the length is the length after that.</remarks>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_column_text")]
    internal static partial IntPtr ColumnText(SqliteStatementHandle statement, int index);

    /// <summary><c>const void *sqlite3_column_blob(sqlite3_stmt*, int)</c>: owned by the statement. Zero for a zero-length blob as well as for SQL <c>NULL</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_column_blob")]
    internal static partial IntPtr ColumnBlob(SqliteStatementHandle statement, int index);

    /// <summary><c>int sqlite3_column_bytes(sqlite3_stmt*, int)</c>: the length of what the last typed accessor returned.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport(Module, EntryPoint = "sqlite3_column_bytes")]
    internal static partial int ColumnBytes(SqliteStatementHandle statement, int index);
}
