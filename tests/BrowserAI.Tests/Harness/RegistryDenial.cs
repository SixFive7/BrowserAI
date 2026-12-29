// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Denies the current user the reading of one key under <c>HKCU</c>, for a test of a read
/// that fails: <see cref="DirectoryDenial"/> for a key. Dispose it before the key is removed,
/// because a key that cannot be read cannot be removed with its tree. The owner may always
/// change the access list, so the denial can be taken back.
/// </summary>
internal sealed class RegistryDenial : IDisposable
{
    private const RegistryRights Denied = RegistryRights.QueryValues | RegistryRights.EnumerateSubKeys;

    private readonly RegistryKey _key;
    private readonly RegistryAccessRule _rule;
    private int _disposed;

    private RegistryDenial(RegistryKey key, RegistryAccessRule rule)
    {
        _key = key;
        _rule = rule;
    }

    /// <summary>Creates the key when it is not there, and denies the reading of it.</summary>
    public static RegistryDenial Apply(string path)
    {
        using (Registry.CurrentUser.CreateSubKey(path, writable: true))
        {
        }

        using var identity = WindowsIdentity.GetCurrent();
        var key = Registry.CurrentUser.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadPermissions | RegistryRights.ChangePermissions)
            ?? throw new InvalidOperationException($@"HKCU\{path} was made and is not there.");
        var rule = new RegistryAccessRule(identity.User!, Denied, AccessControlType.Deny);
        var security = key.GetAccessControl(AccessControlSections.Access);

        security.AddAccessRule(rule);
        key.SetAccessControl(security);

        return new RegistryDenial(key, rule);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        var security = _key.GetAccessControl(AccessControlSections.Access);

        _ = security.RemoveAccessRule(_rule);
        _key.SetAccessControl(security);
        _key.Dispose();
    }
}
