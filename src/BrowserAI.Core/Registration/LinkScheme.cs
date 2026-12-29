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
/// link bring a window to the front, and does not let the background do that (Firefox 157,
/// <c>internals/kb/windows/loopback-page.md</c>).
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

    /// <summary>Registers a scheme for one install, over whatever stood there before.</summary>
    public static void Register(RegistryKey classes, string scheme, string command)
    {
        ArgumentNullException.ThrowIfNull(classes);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        using (var key = classes.CreateSubKey(scheme, writable: true))
        {
            key.SetValue(string.Empty, Description, RegistryValueKind.String);
            key.SetValue(UrlProtocolValue, string.Empty, RegistryValueKind.String);
        }

        using var open = classes.CreateSubKey($@"{scheme}\{CommandKey}", writable: true);

        open.SetValue(string.Empty, command, RegistryValueKind.String);
    }

    /// <summary>Takes a scheme's registration back, when its command starts this install's program.</summary>
    /// <remarks>
    /// Two installs of one pack id share one scheme, and the one that registered last owns it.
    /// <see langword="false"/> when another program's command was left alone.
    /// </remarks>
    public static bool Unregister(RegistryKey classes, string scheme, string executable)
    {
        ArgumentNullException.ThrowIfNull(classes);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);

        using (var open = classes.OpenSubKey($@"{scheme}\{CommandKey}", writable: false))
        {
            if (open?.GetValue(string.Empty) is string command
                && !command.StartsWith($"\"{executable}\" ", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        classes.DeleteSubKeyTree(scheme, throwOnMissingSubKey: false);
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

            LinkScheme.Register(classes, scheme, command);
            return $"Registered '{scheme}:', starting {command}.";
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return $"Not changed for '{scheme}:': {failure.Message}";
        }
    }
}
