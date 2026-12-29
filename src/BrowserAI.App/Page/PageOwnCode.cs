// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>The person's switch for code of an agent's own, as the page shows it, and the click on it.</summary>
/// <remarks>
/// A click does not take the turn that changes of the apps' settings take, because those run RegisterAI, and
/// switching this off has to work at once.
/// </remarks>
/// <param name="setting">The switch itself, one file under the data root.</param>
/// <param name="patience">How long a page waits for the read.</param>
/// <param name="writes">The writes of the page's own records.</param>
/// <param name="logger">The page's log.</param>
/// <param name="say">Puts a sentence above the setup page, where every change on that page says what came of it.</param>
/// <param name="push">Sends every tab a new state.</param>
internal sealed partial class PageOwnCode(OwnCodeSwitch setting, PagePatience patience, WritesInTurn writes, ILogger logger, Action<PageNote> say, Action push)
{
    private readonly Lock _gate = new();

    /// <summary>The switch as it was last read, or <see langword="null"/> before the first time.</summary>
    public OwnCodeReading? Last
    {
        get
        {
            lock (_gate)
            {
                return field;
            }
        }

        private set
        {
            lock (_gate)
            {
                field = value;
            }
        }
    }

    /// <summary>
    /// Reads the switch for the page that shows it, before that page is drawn. Without this a state that is sent
    /// first would show the page without the switch.
    /// </summary>
    public async Task ReadForAsync(PageKind page)
    {
        if (page is PageKind.Setup)
        {
            _ = await patience.EndsInTimeAsync(ReadAsync()).ConfigureAwait(false);
        }
    }

    /// <summary>Turns the switch, after a click before this one. A state that is neither <c>true</c> nor <c>false</c> is refused like an unknown action.</summary>
    public bool Press(string? on)
    {
        if (!bool.TryParse(on, out var turnedOn))
        {
            return false;
        }

        _ = writes.Add(() => ChangeAsync(turnedOn));
        return true;
    }

    private async Task<OwnCodeReading> ReadAsync()
    {
        var read = await setting.ReadAsync().ConfigureAwait(false);

        Last = read;
        return read;
    }

    private async Task ChangeAsync(bool on)
    {
        string? failure = null;

        try
        {
            await setting.SwitchAsync(on).ConfigureAwait(false);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            failure = refused.Message;
        }

        var read = await ReadAsync().ConfigureAwait(false);

        OwnCodeLog.Switched(logger, on ? "on" : "off", read.On ? "on" : "off");
        say(OwnCodeContent.Note(on, read, failure));
        push();
    }

    private static partial class OwnCodeLog
    {
        [LoggerMessage(EventId = 7025, Level = LogLevel.Information, Message = "The person asked on the page for agents' own code on this PC to be {Asked}, and it is {Now}.")]
        public static partial void Switched(ILogger logger, string asked, string now);
    }
}
