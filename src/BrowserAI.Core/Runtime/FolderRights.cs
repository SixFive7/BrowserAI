// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using BrowserAI.Interop;

namespace BrowserAI.Runtime;

/// <summary>The rights BrowserAI gives a folder of its own, where those of the folder around it are too wide.</summary>
/// <remarks>
/// A new folder takes over the rights of the one it is made in, and a folder in the root of a drive lets every
/// account of the PC read and change what is in it. A session can be made anywhere, so its logins cannot depend
/// on that.
/// </remarks>
internal static class FolderRights
{
    /// <summary>
    /// Full control for this user, for Windows itself and for the administrators, for nobody else, and handed on
    /// to everything inside. Nothing comes from the folder around it.
    /// </summary>
    /// <remarks>
    /// The rights a user profile has on Windows 11, and so <c>%LOCALAPPDATA%</c>, where a browser keeps the
    /// profile of a person. A drive without rights, such as a FAT one, makes the folder and ignores them.
    /// </remarks>
    public static DirectorySecurity OfThisUserAlone()
    {
        var rights = new DirectorySecurity();

        rights.SetSecurityDescriptorSddlForm(
            $"D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;{NamedPipes.CurrentUserSid()})",
            AccessControlSections.Access);

        return rights;
    }
}
