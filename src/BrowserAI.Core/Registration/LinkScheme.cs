// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using Microsoft.Win32;

namespace BrowserAI.Registration;

/// <summary>
/// The scheme of the page's folder links: its name for a pack, what Windows starts for it, and its
/// registration under the user's own classes.
/// </summary>
/// <remarks>
/// <para>
/// A folder button on the page is such a link, because Windows lets the process it starts for a
/// link bring its own window to the front, and does not let the background do that
/// (<c>internals/facts/windows.md</c>).
/// </para>
/// <para>
/// Only the shipping pack uses <see cref="ShippingScheme"/>. A test install that wrote or removed
/// that key would break the links of the real install beside it.
/// </para>
/// </remarks>
internal static class LinkScheme
{
    /// <summary>The shipping install's scheme.</summary>
    public const string ShippingScheme = "browserai";

    /// <summary>The argument Windows starts BrowserAI with for a link. The link follows it.</summary>
    public const string LinkArgument = "--link";

    /// <summary>The default value of the scheme's key, which names it as a URL protocol.</summary>
    public const string Description = "URL:BrowserAI";

    /// <summary>The value whose presence makes a key under the user's classes a URL protocol.</summary>
    public const string UrlProtocolValue = "URL Protocol";

    /// <summary>Where the command Windows starts is kept, under the scheme's key.</summary>
    public const string CommandKey = @"shell\open\command";

    /// <summary>The longest link that is read, far above any link the page draws.</summary>
    public const int LongestLink = 512;

    /// <summary>The scheme for a pack, or <see langword="null"/> where there is no pack.</summary>
    /// <remarks>
    /// Any pack but the shipping one gets <see cref="ShippingScheme"/>, a hyphen and what its id adds
    /// to the shipping id, or its whole id: <c>BrowserAI.app.test</c> gets <c>browserai-test</c>. Only
    /// letters and digits are kept, so that a browser accepts the name.
    /// </remarks>
    public static string? NameFor(string? packId)
    {
        if (packId is not { Length: > 0 })
        {
            return null;
        }

        if (StandardLocation.IsShipping(packId))
        {
            return ShippingScheme;
        }

        var added = packId.StartsWith(StandardLocation.ShippingPackId, StringComparison.OrdinalIgnoreCase)
            ? packId[StandardLocation.ShippingPackId.Length..]
            : packId;

        var kept = new string([.. added.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant)]);

        return ShippingScheme + "-" + (kept.Length > 0 ? kept : "pack");
    }

    /// <summary>
    /// The user's own classes, <c>HKCU\Software\Classes</c>, open for writing. The caller disposes the
    /// key.
    /// </summary>
    public static RegistryKey UserClasses() => Registry.CurrentUser.CreateSubKey(@"Software\Classes", writable: true);

    /// <summary>
    /// The command Windows starts for a link of this install. Windows puts the link in place of
    /// <c>%1</c>.
    /// </summary>
    public static string CommandFor(string executable, InstallerSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(settings);

        var command = $"\"{executable}\" {LinkArgument} \"%1\"";

        return settings.DataRoot is { Length: > 0 } root
            ? $"{command} {SignInTask.DataRootArgument} \"{root}\""
            : command;
    }

    /// <summary>
    /// Registers a scheme for one install, over another BrowserAI's. <see langword="false"/> when the scheme
    /// is another program's, which is left as it is.
    /// </summary>
    public static bool Register(RegistryKey classes, string scheme, string command)
    {
        ArgumentNullException.ThrowIfNull(classes);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        if (IsAnotherPrograms(classes, scheme))
        {
            return false;
        }

        using (var key = classes.CreateSubKey(scheme, writable: true))
        {
            key.SetValue(string.Empty, Description, RegistryValueKind.String);
            key.SetValue(UrlProtocolValue, string.Empty, RegistryValueKind.String);
        }

        using var open = classes.CreateSubKey($@"{scheme}\{CommandKey}", writable: true);

        open.SetValue(string.Empty, command, RegistryValueKind.String);
        return true;
    }

    /// <summary>Takes a scheme's registration back, when its command starts this install's program.</summary>
    /// <remarks>
    /// Two installs of one pack id share one scheme, and the one that registered last owns it. Only the values
    /// <see cref="Register"/> writes are removed, and only the keys that are empty then: another program can
    /// have put a verb of its own under the scheme.
    /// </remarks>
    /// <returns><see langword="false"/> when another program's command was left alone.</returns>
    public static bool Unregister(RegistryKey classes, string scheme, string executable)
    {
        ArgumentNullException.ThrowIfNull(classes);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);

        if (CommandOf(classes, scheme) is { } command
            && !command.StartsWith($"\"{executable}\" ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        using (var open = classes.OpenSubKey($@"{scheme}\{CommandKey}", writable: true))
        {
            open?.DeleteValue(string.Empty, throwOnMissingValue: false);
        }

        using (var key = classes.OpenSubKey(scheme, writable: true))
        {
            if (key?.GetValue(string.Empty) is Description)
            {
                key.DeleteValue(string.Empty, throwOnMissingValue: false);
                key.DeleteValue(UrlProtocolValue, throwOnMissingValue: false);
            }
        }

        for (var path = $@"{scheme}\{CommandKey}"; path is not null; path = Path.GetDirectoryName(path) is { Length: > 0 } parent ? parent : null)
        {
            if (!DeleteWhenEmpty(classes, path))
            {
                break;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether a scheme's key is another program's: its command starts something else than a BrowserAI, or it
    /// has none and does not carry <see cref="Description"/>.
    /// </summary>
    private static bool IsAnotherPrograms(RegistryKey classes, string scheme)
    {
        if (CommandOf(classes, scheme) is { Length: > 0 } command)
        {
            return !command.Contains($@"\{RegistrationTarget.AppFileName}"" {LinkArgument} ", StringComparison.OrdinalIgnoreCase);
        }

        using var key = classes.OpenSubKey(scheme, writable: false);

        return key is not null
            && key.GetValue(string.Empty) is not Description
            && (key.ValueCount > 0 || key.SubKeyCount > 0);
    }

    /// <summary>Deletes a key that holds nothing, and answers whether it is gone.</summary>
    private static bool DeleteWhenEmpty(RegistryKey classes, string path)
    {
        using (var key = classes.OpenSubKey(path, writable: false))
        {
            if (key is null)
            {
                return true;
            }

            if (key.ValueCount > 0 || key.SubKeyCount > 0)
            {
                return false;
            }
        }

        classes.DeleteSubKey(path, throwOnMissingSubKey: false);
        return true;
    }

    /// <summary>The command a scheme's registration starts, or <see langword="null"/> when it has none.</summary>
    public static string? CommandOf(RegistryKey classes, string scheme)
    {
        ArgumentNullException.ThrowIfNull(classes);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);

        using var open = classes.OpenSubKey($@"{scheme}\{CommandKey}", writable: false);

        return open?.GetValue(string.Empty) as string;
    }
}

/// <summary>
/// The hooks' step for the folder links' scheme: it registers it at an install or an update, and
/// removes it at an uninstall.
/// </summary>
/// <remarks>
/// Every outcome is a sentence for the log, because a hook never fails on a link: the page still
/// shows every folder's path.
/// </remarks>
internal static class LinkSchemeStep
{
    /// <summary>
    /// Registers or removes this install's scheme under the user's own classes, and answers a sentence
    /// for the log.
    /// </summary>
    public static string Apply(RegistrationIntent intent, string installRoot, string? packId, InstallerSettings settings)
    {
        try
        {
            using var classes = LinkScheme.UserClasses();

            return ApplyTo(classes, intent, installRoot, packId, settings);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return $"Not changed: {failure.Message}";
        }
    }

    /// <summary>The step over a given classes key, so that a test can hand it a scratch key.</summary>
    internal static string ApplyTo(RegistryKey classes, RegistrationIntent intent, string installRoot, string? packId, InstallerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(classes);
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);
        ArgumentNullException.ThrowIfNull(settings);

        if (LinkScheme.NameFor(packId) is not { } scheme)
        {
            return "Not changed: this install names no pack id.";
        }

        try
        {
            var executable = Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName);

            if (intent is RegistrationIntent.Uninstall)
            {
                return LinkScheme.Unregister(classes, scheme, executable)
                    ? $"Removed '{scheme}:'."
                    : $"Left '{scheme}:': it starts another install's program, not '{executable}'.";
            }

            var command = LinkScheme.CommandFor(executable, settings);

            return LinkScheme.Register(classes, scheme, command)
                ? $"Registered '{scheme}:', starting {command}."
                : $"Left '{scheme}:': it is another program's, so a folder button on BrowserAI's page opens nothing.";
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return $"Not changed for '{scheme}:': {failure.Message}";
        }
    }
}
