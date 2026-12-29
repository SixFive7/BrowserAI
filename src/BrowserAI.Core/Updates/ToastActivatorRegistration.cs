// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace BrowserAI.Updates;

/// <summary>
/// The toast activator's registration: the COM class Windows starts BrowserAI for when one of its
/// toasts is clicked, named for the application id the toasts are raised under.
/// </summary>
/// <remarks>
/// Two values under the user's own classes: <c>AppUserModelId\&lt;id&gt;\CustomActivator</c> names
/// the class, and <c>CLSID\{class}\LocalServer32</c> the program COM starts, to which it adds
/// <c>-Embedding</c>. Nothing is needed on Velopack's shortcut. The class is derived from the
/// application id, so a test pack and a real install do not overwrite each other's. More in
/// <c>internals/facts/windows.md</c>.
/// </remarks>
internal static class ToastActivatorRegistration
{
    /// <summary>The argument COM starts the activator with, before the <c>-Embedding</c> it adds.</summary>
    public const string Argument = "-ToastActivated";

    /// <summary>The value under the application id's key that names the class.</summary>
    public const string CustomActivatorValue = "CustomActivator";

    /// <summary>The namespace the class is derived in. Never change it: that moves every install's class.</summary>
    private static readonly Guid Namespace = new("8C1E1B8D-5D86-4C47-9F2B-6A0F3B1D2E71");

    /// <summary>The user's own classes, where both values live. The caller disposes the key.</summary>
    public static RegistryKey UserClasses() => Registry.CurrentUser.CreateSubKey(@"Software\Classes", writable: true);

    /// <summary>
    /// The activator's class for one application id, always the same for the same id: a name-based
    /// identifier of RFC 9562's version 8, from the SHA-256 of the namespace and the id.
    /// </summary>
    public static Guid ClassFor(string appUserModelId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appUserModelId);

        var name = Encoding.UTF8.GetBytes(appUserModelId);
        var input = new byte[16 + name.Length];

        _ = Namespace.TryWriteBytes(input, bigEndian: true, out _);
        name.CopyTo(input, 16);

        var hash = SHA256.HashData(input);

        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);

        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    /// <summary>The command line COM is told to start.</summary>
    public static string CommandFor(string executable) => $"\"{executable}\" {Argument}";

    /// <summary>Registers the activator for one application id.</summary>
    public static void Register(RegistryKey classes, string appUserModelId, string executable)
    {
        ArgumentNullException.ThrowIfNull(classes);
        ArgumentException.ThrowIfNullOrWhiteSpace(appUserModelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);

        var activator = ClassFor(appUserModelId).ToString("B").ToUpperInvariant();

        using (var server = classes.CreateSubKey($@"CLSID\{activator}\LocalServer32", writable: true))
        {
            server.SetValue(string.Empty, CommandFor(executable), RegistryValueKind.String);
        }

        using var id = classes.CreateSubKey($@"AppUserModelId\{appUserModelId}", writable: true);

        id.SetValue(CustomActivatorValue, activator, RegistryValueKind.String);
    }

    /// <summary>
    /// Takes the registration back when the class still starts this install's program.
    /// </summary>
    /// <remarks>
    /// Two installs of one pack id share one class, and the one that registered last owns it. Taking it
    /// back for the other would leave the toasts of both starting nothing. The application id's key goes
    /// only when nothing else is left in it.
    /// </remarks>
    /// <param name="classes">The classes key.</param>
    /// <param name="appUserModelId">The application id.</param>
    /// <param name="executable">This install's program, the one its own registration named.</param>
    /// <returns>Whether the registration was this install's and is gone; <see langword="false"/> when another install's was left.</returns>
    public static bool Unregister(RegistryKey classes, string appUserModelId, string executable)
    {
        ArgumentNullException.ThrowIfNull(classes);
        ArgumentException.ThrowIfNullOrWhiteSpace(appUserModelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);

        var activator = ClassFor(appUserModelId).ToString("B").ToUpperInvariant();

        using (var server = classes.OpenSubKey($@"CLSID\{activator}\LocalServer32", writable: false))
        {
            if (server?.GetValue(string.Empty) is string command
                && !string.Equals(command, CommandFor(executable), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        classes.DeleteSubKeyTree($@"CLSID\{activator}", throwOnMissingSubKey: false);

        var path = $@"AppUserModelId\{appUserModelId}";
        bool empty;

        using (var id = classes.OpenSubKey(path, writable: true))
        {
            if (id is null)
            {
                return true;
            }

            if (id.GetValue(CustomActivatorValue) is string named && !string.Equals(named, activator, StringComparison.OrdinalIgnoreCase))
            {
                // Somebody else's class, which this registration never wrote.
                return true;
            }

            id.DeleteValue(CustomActivatorValue, throwOnMissingValue: false);
            empty = id.ValueCount is 0 && id.SubKeyCount is 0;
        }

        if (empty)
        {
            classes.DeleteSubKey(path, throwOnMissingSubKey: false);
        }

        return true;
    }
}
