// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Updates;

namespace BrowserAI.Registration;

/// <summary>
/// The hooks' step for the toasts' activator: registered at an install or an update, removed at an
/// uninstall. A hook never fails on a toast, so every outcome is a sentence.
/// </summary>
internal static class ToastActivatorStep
{
    /// <summary>Registers or removes the activator for one install, and says what happened, for the process log.</summary>
    public static string Apply(RegistrationIntent intent, string installRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);

        if (ToastInterop.CurrentAppUserModelId() is not { Length: > 0 } id)
        {
            return "Not changed: this process runs under no application id.";
        }

        try
        {
            using var classes = ToastActivatorRegistration.UserClasses();

            var executable = Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName);

            if (intent is RegistrationIntent.Uninstall)
            {
                // Another install of the same pack id owns a class that starts its own program: it is left.
                return ToastActivatorRegistration.Unregister(classes, id, executable)
                    ? $"Removed for '{id}'."
                    : $"Left for '{id}': it starts another install's program, not '{executable}'.";
            }

            ToastActivatorRegistration.Register(classes, id, executable);
            return $"Registered for '{id}', starting '{executable}'.";
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return $"Not changed for '{id}': {failure.Message}";
        }
    }
}
