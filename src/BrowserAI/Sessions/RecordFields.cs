// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>The names of the fields a row of <c>statements</c> can be about. Writers and readers both use these.</summary>
internal static class RecordFields
{
    /// <summary>Every absolute path this session has been written at.</summary>
    public const string Directory = "directory";

    /// <summary>Every browser family this profile has belonged to. In practice there is one.</summary>
    public const string Browser = "browser";

    /// <summary>Everything the session has been for, oldest first.</summary>
    public const string Purpose = "purpose";

    /// <summary>Every BrowserAI build that has written this record.</summary>
    public const string BrowserAiVersion = "browserAiVersion";

    /// <summary>Who has held the directory, one row per acquisition.</summary>
    public const string Holder = "holder";

    /// <summary>
    /// Every time a BrowserAI opened the session and started its browser server: the tool that opened it. An
    /// opening that no <see cref="Closed"/> follows is what a killed or crashed BrowserAI leaves.
    /// </summary>
    public const string Opened = "opened";

    /// <summary>Every time the session's browser was closed, and why, as the JSON of <see cref="RecordedClose"/>.</summary>
    public const string Closed = "closed";

    /// <summary>Every time a <c>browserai_destroy</c> began to delete the session: the reason it gave.</summary>
    /// <remarks>
    /// It is written before the first file is deleted, and a destroy that finishes takes the record with it. So
    /// a record that has one belongs to a destroy that still runs or was cut off. On a full volume it is missing.
    /// </remarks>
    public const string DestroyBegun = "destroyBegun";

    /// <summary>
    /// The settings a run of the session used, one row each time they change, as the JSON of
    /// <see cref="SessionRunSettings"/>, defaults included. A resume compares its own settings with the newest
    /// row; without a row it compares with nothing.
    /// </summary>
    public const string Settings = "settings";

    /// <summary>
    /// The clock was behind the newest statement when a call was made, or when it ended. It says nothing else, and its
    /// time is that moment's: the statements are read in their order, so the session counts as last used by a call after
    /// all of them, also where only the times could tell the two tables apart.
    /// </summary>
    public const string ClockSetBack = "clockSetBack";
}
