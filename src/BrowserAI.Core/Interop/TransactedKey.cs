// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// One key of the registry, opened in a transaction: what is written through it counts in one step, or not at all
/// when anybody else wrote to that key meanwhile.
/// </summary>
/// <remarks>
/// Only what others write after the first write in here ends the transaction. What they wrote before it has to be
/// looked for, outside the transaction and after that first write. More in <c>internals/facts/windows.md</c>.
/// </remarks>
internal sealed partial class TransactedKey : IDisposable
{
    private const uint KeyRead = 0x20019;
    private const uint KeyWrite = 0x20006;

    private const int ErrorSuccess = 0;

    /// <summary>Another write has ended the transaction, and this call came after that.</summary>
    private const int ErrorTransactionNotActive = 6701;

    /// <summary>The same, said by the commit.</summary>
    private const int ErrorTransactionAlreadyAborted = 6704;

    /// <summary>Another transaction has written to the key and has not ended.</summary>
    private const int ErrorTransactionalConflict = 6800;

    private readonly SafeFileHandle _transaction;

    private TransactedKey(SafeFileHandle transaction, RegistryKey key)
    {
        _transaction = transaction;
        Key = key;
    }

    /// <summary>The key. A write through it counts once <see cref="TryCommit"/> says so.</summary>
    public RegistryKey Key { get; }

    /// <summary>
    /// Opens a key, or makes it, in a transaction of its own. The answer is <see langword="null"/> when Windows gives
    /// none, which it does not while the log of the transactions of that hive is damaged.
    /// </summary>
    /// <param name="hive">The hive.</param>
    /// <param name="subKey">The key under it.</param>
    public static TransactedKey? Open(RegistryKey hive, string subKey)
    {
        ArgumentNullException.ThrowIfNull(hive);
        ArgumentException.ThrowIfNullOrEmpty(subKey);

        using var root = hive.OpenSubKey(string.Empty, writable: true);

        if (root is null)
        {
            return null;
        }

        SafeFileHandle? transaction = CreateTransaction(0, 0, 0, 0, 0, 0, null);
        SafeRegistryHandle? opened = null;

        try
        {
            if (transaction.IsInvalid
                || RegCreateKeyTransactedW(root.Handle, subKey, 0, 0, 0, KeyRead | KeyWrite, 0, out opened, out _, transaction, 0) is not ErrorSuccess)
            {
                return null;
            }

            var key = new TransactedKey(transaction, RegistryKey.FromHandle(opened));

            transaction = null;
            opened = null;
            return key;
        }
        finally
        {
            opened?.Dispose();
            transaction?.Dispose();
        }
    }

    /// <summary>Whether a write through <see cref="Key"/> failed because somebody else wrote to the key.</summary>
    public static bool IsLost(IOException failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        return IsLost(failure.HResult);
    }

    /// <summary>Makes everything written through <see cref="Key"/> count, or answers <see langword="false"/> when somebody else wrote to the key.</summary>
    /// <exception cref="IOException">Windows refused for another reason, and nothing was written.</exception>
    public bool TryCommit()
    {
        if (CommitTransaction(_transaction))
        {
            return true;
        }

        var error = Marshal.GetLastPInvokeError();

        return IsLost(error) ? false : throw new IOException(new Win32Exception(error).Message, error);
    }

    /// <summary>Closes the key. A transaction that did not commit takes back what it wrote.</summary>
    public void Dispose()
    {
        Key.Dispose();
        _transaction.Dispose();
    }

    private static bool IsLost(int error) => error is ErrorTransactionNotActive or ErrorTransactionAlreadyAborted or ErrorTransactionalConflict;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ktmw32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateTransaction(
        nint lpTransactionAttributes,
        nint uow,
        uint createOptions,
        uint isolationLevel,
        uint isolationFlags,
        uint timeout,
        string? description);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ktmw32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CommitTransaction(SafeFileHandle transactionHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegCreateKeyTransactedW(
        SafeRegistryHandle hKey,
        string lpSubKey,
        uint reserved,
        nint lpClass,
        uint dwOptions,
        uint samDesired,
        nint lpSecurityAttributes,
        out SafeRegistryHandle phkResult,
        out uint lpdwDisposition,
        SafeFileHandle hTransaction,
        nint pExtendedParameter);
}
