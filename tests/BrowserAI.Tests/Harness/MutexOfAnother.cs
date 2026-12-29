// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Security.Principal;

namespace BrowserAI.Tests.Harness;

/// <summary>A named mutex as another account of the PC leaves it, made by the one account a test has.</summary>
internal static class MutexOfAnother
{
    /// <summary>One that this user may not open, as the default rights of a mutex refuse every other account.</summary>
    public static Mutex ThatRefusesThisUser(string name) => Create(name, AccessControlType.Deny);

    /// <summary>
    /// One that this user may open and that names him as its owner, also in a run with administrator rights, where
    /// Windows would write down the Administrators group. A test that takes another SID for its own user's sees
    /// somebody else's.
    /// </summary>
    public static Mutex ThatLetsThisUserIn(string name) => Create(name, AccessControlType.Allow);

    private static Mutex Create(string name, AccessControlType access)
    {
        using var identity = WindowsIdentity.GetCurrent();

        var security = new MutexSecurity();

        security.SetOwner(identity.User!);
        security.AddAccessRule(new MutexAccessRule(identity.User!, MutexRights.FullControl, access));

        var mutex = MutexAcl.Create(initiallyOwned: false, name, out var created, security);

        if (!created)
        {
            mutex.Dispose();
            throw new InvalidOperationException($"There was a mutex '{name}' already, so this one has none of the rights it was given.");
        }

        return mutex;
    }
}
