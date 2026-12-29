// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Storage;

/// <summary>A <c>sqlite3*</c> connection, closed by whoever lets go of it last.</summary>
/// <remarks>
/// A <see cref="SafeHandle"/>, because the marshaller then holds a reference for the duration of every
/// call and a concurrent disposal cannot free the pointer under it. Only zero is invalid: <c>-1</c> is
/// an ordinary heap address, so <c>SafeHandleZeroOrMinusOneIsInvalid</c> would be wrong here.
/// </remarks>
internal sealed class SqliteDatabaseHandle : SafeHandle
{
    /// <summary>Creates an invalid handle, which the marshaller fills in. It needs this constructor to be public.</summary>
    public SqliteDatabaseHandle()
        : base(IntPtr.Zero, ownsHandle: true)
    {
    }

    /// <inheritdoc />
    public override bool IsInvalid => handle == IntPtr.Zero;

    /// <inheritdoc />
    /// <remarks>
    /// <c>sqlite3_close_v2</c> always releases: with statements still live it finishes when the last one
    /// goes. <c>sqlite3_close</c> answers <c>SQLITE_BUSY</c> there and leaks, and finalizers run in no
    /// fixed order.
    /// </remarks>
    protected override bool ReleaseHandle()
    {
        _ = Sqlite.CloseV2(handle);
        return true;
    }
}

/// <summary>A <c>sqlite3_stmt*</c> prepared statement, finalized by whoever lets go of it.</summary>
internal sealed class SqliteStatementHandle : SafeHandle
{
    /// <summary>Creates an invalid handle, which the marshaller fills in. It needs this constructor to be public.</summary>
    public SqliteStatementHandle()
        : base(IntPtr.Zero, ownsHandle: true)
    {
    }

    /// <inheritdoc />
    public override bool IsInvalid => handle == IntPtr.Zero;

    /// <inheritdoc />
    /// <remarks>
    /// <c>sqlite3_finalize</c> destroys the statement and answers with the error of the last step, so its
    /// result says nothing about this release.
    /// </remarks>
    protected override bool ReleaseHandle()
    {
        _ = Sqlite.FinalizeStatement(handle);
        return true;
    }
}
