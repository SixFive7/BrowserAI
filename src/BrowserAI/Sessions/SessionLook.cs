// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json;

namespace BrowserAI.Sessions;

/// <summary>
/// One look into a session: who called <c>browserai_catch_up</c>, who had the session open, and what the
/// call read. It is stored as JSON in the log row's <c>look</c> column; when and why are the row's own.
/// </summary>
/// <param name="By">Who looked, as BrowserAI names a chat.</param>
/// <param name="State">Who had the session open.</param>
/// <param name="HeldBy">For <see cref="SessionLookState.AnotherChat"/>, that chat; <see langword="null"/> when its app gave no name.</param>
/// <param name="Page">The page that was asked for, or <see langword="null"/> when what was asked for was no page number.</param>
/// <param name="From">The first entry the answer held, or <see langword="null"/> for a refused call.</param>
/// <param name="To">The last entry the answer held, which is below <paramref name="From"/> when it held none.</param>
internal sealed record SessionLook(string By, SessionLookState State, string? HeldBy = null, long? Page = null, long? From = null, long? To = null)
{
    private const string Nameless = "whose app gave no name";

    /// <summary>A chat, as a look names it: <c>Codex in OutlookAI</c>, or <c>a chat in OutlookAI whose app gave no name</c>.</summary>
    /// <remarks>Always one line: the name comes from the client, and a line break in it would add a line of its own to a log another model reads.</remarks>
    public static string Naming(Proxy.CallerConnection chat)
    {
        ArgumentNullException.ThrowIfNull(chat);

        return NameOf(chat)
            ?? (Updates.ClientFolder.NameOf(chat.Folder) is { } folder ? OneLine($"a chat in {folder} {Nameless}") : $"a chat {Nameless}");
    }

    /// <summary>A chat's app and folder on one line, or <see langword="null"/> when its app gave no name.</summary>
    public static string? NameOf(Proxy.CallerConnection chat)
    {
        ArgumentNullException.ThrowIfNull(chat);

        return chat.ClientName is { Length: > 0 } ? OneLine(chat.Conversation()) : null;
    }

    /// <summary>The JSON for the row's <c>look</c> column.</summary>
    public string Write()
    {
        var value = new System.Text.Json.Nodes.JsonObject { ["by"] = By, ["state"] = State.ToString() };

        if (HeldBy is not null)
        {
            value["heldBy"] = HeldBy;
        }

        if (Page is { } page)
        {
            value["page"] = page;
        }

        if ((From, To) is ({ } from, { } to))
        {
            value["from"] = from;
            value["to"] = to;
        }

        return value.ToJsonString();
    }

    /// <summary>A look back out of its row, or <see langword="null"/> when the text is unreadable or names nobody.</summary>
    public static SessionLook? Read(string value)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(value) is not System.Text.Json.Nodes.JsonObject read || textOf(read, "by") is not { } by)
            {
                return null;
            }

            var state = Enum.TryParse<SessionLookState>(textOf(read, "state"), ignoreCase: false, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : SessionLookState.Unknown;

            return new SessionLook(by, state, textOf(read, "heldBy"), numberOf(read, "page"), numberOf(read, "from"), numberOf(read, "to"));
        }
        catch (JsonException)
        {
            return null;
        }

        static string? textOf(System.Text.Json.Nodes.JsonObject node, string name) =>
            node[name] is System.Text.Json.Nodes.JsonValue text && text.TryGetValue<string>(out var said) ? said : null;

        static long? numberOf(System.Text.Json.Nodes.JsonObject node, string name) =>
            node[name] is System.Text.Json.Nodes.JsonValue number && number.TryGetValue<long>(out var said) ? said : null;
    }

    /// <summary>The look as a reader of the log meets it: <c>by Codex in OutlookAI while it was closed (page 1, entries 1 to 40)</c>.</summary>
    public string Describe()
    {
        var state = State switch
        {
            SessionLookState.Closed => " while it was closed",
            SessionLookState.SameChat => ", the chat that had it open",
            SessionLookState.AnotherChat => $" while another chat, {HeldBy ?? Nameless}, had it open",
            SessionLookState.NoChat => " while it was open with no chat using it",
            SessionLookState.AnotherBrowserAi => " while another copy of BrowserAI had it open",
            SessionLookState.OpeningOrClosing => " while BrowserAI was opening or closing it",
            _ => "; BrowserAI could not tell whether anybody had it open",
        };

        var page = Page?.ToString(CultureInfo.InvariantCulture);

        var read = (page, From, To) switch
        {
            (null, _, _) => "refused",
            (_, null, _) or (_, _, null) => $"asked for page {page} and was refused",
            (_, { } from, { } to) when from > to => $"page {page}, no entries",
            (_, { } from, { } to) when from == to => string.Create(CultureInfo.InvariantCulture, $"page {page}, entry {from}"),
            (_, { } from, { } to) => string.Create(CultureInfo.InvariantCulture, $"page {page}, entries {from} to {to}"),
        };

        return $"by {By}{state} ({read})";
    }

    private static string OneLine(string text) => RecordText.Sanitise(text).Replace('\n', ' ');
}
