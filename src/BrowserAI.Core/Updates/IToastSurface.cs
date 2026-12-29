// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>What Windows answered an update of a toast's bound fields: the values of <c>Windows.UI.Notifications.NotificationUpdateResult</c>.</summary>
internal enum ToastUpdateResult
{
    /// <summary>The toast took the values.</summary>
    Succeeded = 0,

    /// <summary>The update failed for a reason Windows does not name.</summary>
    Failed = 1,

    /// <summary>There is no such toast: the person acted on it or dismissed it, or it expired.</summary>
    NotificationNotFound = 2,
}

/// <summary>
/// What shows, updates and removes BrowserAI's toasts: <see cref="WindowsToastSurface"/> in the
/// product, and a recording in the tests, so that no test puts a toast on the screen.
/// </summary>
internal interface IToastSurface
{
    /// <summary>Shows a toast under a tag and group, replacing any toast that has both.</summary>
    /// <param name="tag">Its tag.</param>
    /// <param name="group">Its group.</param>
    /// <param name="toast">What to show.</param>
    /// <param name="sequence">The sequence number of its first values, when it binds any.</param>
    Task ShowAsync(string tag, string group, ToastRequest toast, uint sequence);

    /// <summary>Gives a shown toast's bound fields new values.</summary>
    /// <param name="tag">Its tag.</param>
    /// <param name="group">Its group.</param>
    /// <param name="values">The values.</param>
    /// <param name="sequence">Higher than every sequence number before it, so Windows shows the newest.</param>
    Task<ToastUpdateResult> UpdateAsync(string tag, string group, IReadOnlyDictionary<string, string> values, uint sequence);

    /// <summary>Removes a toast from the screen and from the Notification Centre.</summary>
    Task RemoveAsync(string tag, string group);
}
