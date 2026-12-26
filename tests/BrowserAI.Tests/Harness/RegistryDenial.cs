// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Denies the current user the reading of one key under <c>HKCU</c>, so that a reading which
/// fails can be had without a seam in what reads it: <see cref="DirectoryDenial"/> for a key.
/// </summary>
/// <remarks>
/// <b>Every denial must be taken back off before the key is removed</b>, which is why this
/// hands back a disposable: a key that cannot be read cannot be removed with its tree either.
/// The owner of a key may always change its access list, so the denial can never lock the
/// suite out of taking it back.
/// </remarks>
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

    /// <summary>Creates a key under <c>HKCU</c> if it is not there, and denies the reading of it.</summary>
    /// <param name="path">The key, below <c>HKCU</c>.</param>
    /// <returns>The denial, to dispose.</returns>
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
