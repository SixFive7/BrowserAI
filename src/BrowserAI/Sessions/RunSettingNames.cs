// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>The settings of one run that <c>browserai_init</c> and <c>browserai_resume</c> take, as a call spells them.</summary>
internal static class RunSettingNames
{
    /// <summary>Whether the browser has a window.</summary>
    public const string Headed = "headed";

    /// <summary>Whether Playwright writes <c>session.md</c>.</summary>
    public const string Transcript = "transcript";

    /// <summary>Whether the run writes an HTTP Archive.</summary>
    public const string CaptureNetwork = "captureNetwork";

    /// <summary>The window's size.</summary>
    public const string Viewport = "viewport";

    /// <summary>The device the session acts as, which brings a size of its own.</summary>
    public const string Device = "device";

    /// <summary>The locale the browser reports.</summary>
    public const string Locale = "locale";

    /// <summary>The time zone the browser reports.</summary>
    public const string TimeZone = "timezone";

    /// <summary>Whether TLS errors are passed over.</summary>
    public const string IgnoreHttpsErrors = "ignoreHTTPSErrors";

    /// <summary>Whether every line of the session's log is written, and not only its warnings.</summary>
    public const string Debug = "debug";

    /// <summary>The four settings every call has to state, because a person notices each of them.</summary>
    /// <remarks>The others stay optional: a model that must state them invents values, and those change what a site serves.</remarks>
    public static IReadOnlyList<string> Stated { get; } = [Headed, Transcript, CaptureNetwork, IdleSetting.ParameterName];

    /// <summary>Every setting of a run, in the order a held-back call lists its differences.</summary>
    public static IReadOnlyList<string> All { get; } =
        [Headed, Transcript, CaptureNetwork, IdleSetting.ParameterName, Viewport, Device, Locale, TimeZone, IgnoreHttpsErrors, Debug];
}
