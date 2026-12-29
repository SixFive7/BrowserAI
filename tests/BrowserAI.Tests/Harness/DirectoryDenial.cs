// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Security.Principal;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Denies the current user one right on a directory, so that Windows refuses something the product
/// has to report.
/// </summary>
/// <remarks>
/// <para>
/// Dispose it before the folder is removed. A folder with a denial on it cannot be listed, so one
/// that stays makes a later test fail.
/// </para>
/// <para>
/// Which right to deny follows from what the product asks for. A record is written to a new file
/// that is opened for writing only and renamed into place, and every open that keeps the file asks
/// to read it. So denying <c>ReadData</c> on the files refuses those opens and not the write, and
/// denying <c>CreateFiles</c> on the folder refuses the write.
/// </para>
/// </remarks>
internal sealed class DirectoryDenial : IDisposable
{
    private readonly DirectoryInfo _directory;
    private readonly FileSystemAccessRule _rule;
    private int _disposed;

    private DirectoryDenial(DirectoryInfo directory, FileSystemAccessRule rule)
    {
        _directory = directory;
        _rule = rule;
    }

    /// <summary>Denies one right until the returned handle is disposed.</summary>
    public static DirectoryDenial Apply(
        string directory,
        FileSystemRights right,
        InheritanceFlags inheritance,
        PropagationFlags propagation)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var info = new DirectoryInfo(directory);
        var security = info.GetAccessControl();
        var rule = new FileSystemAccessRule(identity.User!, right, inheritance, propagation, AccessControlType.Deny);

        security.AddAccessRule(rule);
        info.SetAccessControl(security);

        return new DirectoryDenial(info, rule);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // A directory the test had deleted took its denial with it.
        if (!Directory.Exists(_directory.FullName))
        {
            return;
        }

        var security = _directory.GetAccessControl();

        _ = security.RemoveAccessRule(_rule);
        _directory.SetAccessControl(security);
    }
}
