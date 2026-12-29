// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>Another Windows account that has one of the names BrowserAI uses.</summary>
/// <param name="Name">
/// The account, such as <c>PC\bob</c>, or <see langword="null"/> when Windows does not say which it is.
/// </param>
/// <param name="ProcessId">The process that serves the name, where that can be asked.</param>
internal sealed record OtherAccount(string? Name, int? ProcessId = null)
{
    /// <summary>The account as the subject of a sentence.</summary>
    public string Said => (Name, ProcessId) switch
    {
        (null, _) => "another Windows account on this PC",
        (var name, null) => $"another Windows account on this PC, '{name}',",
        var (name, pid) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"another Windows account on this PC, '{name}' (pid {pid}),"),
    };
}

/// <summary>Whose an object of Windows is: this user's, or another account's.</summary>
/// <remarks>
/// <para>
/// Every account on the PC can work out the names of BrowserAI's pipe, locks and task, and Windows gives a
/// name to whoever asks for it first. So a process looks at the owner of what it finds under such a name
/// before it relies on it. Windows writes the owner down itself: an account without administrator rights
/// cannot make an object that belongs to somebody else.
/// </para>
/// <para>
/// The Administrators group and SYSTEM count as this user. What a program makes that runs as administrator
/// belongs to that group, this user's own programs included; and either of the two can read and change
/// everything of this account anyway, so refusing them would protect nothing.
/// </para>
/// </remarks>
internal static partial class ObjectOwner
{
    /// <summary>The Administrators group, in every language of Windows.</summary>
    private const string Administrators = "S-1-5-32-544";

    /// <summary>The account Windows itself runs as.</summary>
    private const string LocalSystem = "S-1-5-18";

    /// <summary>The right to read an object's owner, and nothing else.</summary>
    private const uint ReadControl = 0x00020000;

    private const uint OwnerSecurityInformation = 0x00000001;

    /// <summary>
    /// Room for a descriptor that holds an owner alone: a header of 20 bytes, and a SID of at most 68.
    /// </summary>
    private const int OwnerDescriptorBytes = 256;

    /// <summary>Longer than any account name and any domain name of Windows.</summary>
    private const int LongestName = 1024;

    /// <summary>
    /// The other account that an open object belongs to, or <see langword="null"/> when it is this user's.
    /// An owner that cannot be read counts as another account: this user can read that of his own objects.
    /// </summary>
    /// <param name="handle">The object, opened with a right that includes reading its owner.</param>
    /// <param name="user">The SID to take for this user's, for the tests, which have one account.</param>
    public static OtherAccount? OtherThanThisUser(SafeHandle handle, string? user = null)
    {
        ArgumentNullException.ThrowIfNull(handle);

        // Pinned, because the owner is a pointer into this same buffer.
        var descriptor = GC.AllocateArray<byte>(OwnerDescriptorBytes, pinned: true);

        if (!GetKernelObjectSecurity(handle, OwnerSecurityInformation, descriptor, (uint)descriptor.Length, out _))
        {
            return new OtherAccount(null);
        }

        var other = OwnerIn(Marshal.UnsafeAddrOfPinnedArrayElement(descriptor, 0), user);

        // The descriptor is read through its address, so nothing else refers to it by now.
        GC.KeepAlive(descriptor);
        return other;
    }

    /// <summary>
    /// The other account that a security descriptor in its text form names as the owner, or
    /// <see langword="null"/> when it is this user.
    /// </summary>
    /// <param name="descriptor">The text, such as <c>O:BA</c>.</param>
    /// <param name="user">The SID to take for this user's, for the tests.</param>
    public static OtherAccount? OtherThanThisUser(string descriptor, string? user = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        if (!NamedPipes.TryReadDescriptor(descriptor, out var read))
        {
            return new OtherAccount(null);
        }

        try
        {
            return OwnerIn(read, user);
        }
        finally
        {
            _ = NamedPipes.LocalFree(read);
        }
    }

    /// <summary>
    /// Whether a named mutex exists that did not let this process in, and whose it is: the other account, or
    /// <see langword="null"/> when a program of this user made it that has other rights than this one.
    /// </summary>
    public static bool HasAMutex(string name, out OtherAccount? other)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        using var handle = OpenMutexW(ReadControl, false, name);

        if (!handle.IsInvalid)
        {
            other = OtherThanThisUser(handle);
            return true;
        }

        // Any other failure than a refusal says that there is no mutex of that name.
        var refused = Marshal.GetLastPInvokeError() is NamedPipes.ErrorAccessDenied;

        other = refused ? new OtherAccount(null) : null;
        return refused;
    }

    /// <summary>Whether an object with this owner is this user's own to rely on.</summary>
    internal static bool IsThisUsers(string? owner, string user) =>
        owner is not null
        && (string.Equals(owner, user, StringComparison.OrdinalIgnoreCase)
            || owner is Administrators or LocalSystem);

    private static OtherAccount? OwnerIn(nint descriptor, string? user)
    {
        if (!GetSecurityDescriptorOwner(descriptor, out var owner, out _) || owner is 0)
        {
            return new OtherAccount(null);
        }

        var sid = NamedPipes.SpelledSid(owner);

        return IsThisUsers(sid, user ?? NamedPipes.CurrentUserSid()) ? null : new OtherAccount(NameOf(owner) ?? sid);
    }

    /// <summary>The name of an account, such as <c>PC\bob</c>, or <see langword="null"/> when Windows knows none.</summary>
    private static unsafe string? NameOf(nint sid)
    {
        var name = new char[LongestName];
        var domain = new char[LongestName];
        var nameLength = (uint)name.Length;
        var domainLength = (uint)domain.Length;

        fixed (char* nameStart = name, domainStart = domain)
        {
            if (!LookupAccountSidW(null, sid, nameStart, ref nameLength, domainStart, ref domainLength, out _))
            {
                return null;
            }
        }

        var account = new string(name, 0, (int)nameLength);

        return domainLength is 0 ? account : $@"{new string(domain, 0, (int)domainLength)}\{account}";
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetKernelObjectSecurity(
        SafeHandle handle,
        uint requestedInformation,
        [Out] byte[] securityDescriptor,
        uint length,
        out uint lengthNeeded);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSecurityDescriptorOwner(
        nint securityDescriptor,
        out nint owner,
        [MarshalAs(UnmanagedType.Bool)] out bool ownerDefaulted);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", EntryPoint = "LookupAccountSidW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool LookupAccountSidW(
        string? systemName,
        nint sid,
        char* name,
        ref uint nameLength,
        char* referencedDomainName,
        ref uint domainLength,
        out int use);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "OpenMutexW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeWaitHandle OpenMutexW(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        string name);
}
