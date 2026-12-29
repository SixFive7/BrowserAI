// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.Protocol;

namespace BrowserAI.Sessions;

/// <summary>One close of a session's browser: why it was closed, and what is known about who or what closed it.</summary>
/// <remarks>A cause this build does not know reads as <see cref="SessionCloseCause.Unknown"/> and keeps its words, because a later build may have written it.</remarks>
/// <param name="Cause">Why it was closed.</param>
/// <param name="By">The client whose call closed it, when a call did.</param>
/// <param name="Why">What that call gave as its reason, when a call did.</param>
/// <param name="ExitCode">The browser's exit code, when the browser ended without BrowserAI closing it.</param>
/// <param name="OpenedAt">For <see cref="SessionCloseCause.Unrecorded"/>: when the opening that no close followed was made.</param>
/// <param name="Detail">A clause of BrowserAI's own about this close, for a cause that has one.</param>
/// <param name="Unconfirmed">Whether the browser was asked to close and did not say that it had. A close is recorded so before the browser is asked, in case BrowserAI ends before the answer. The answer brings a second statement without it, which is the newest and so the one that holds.</param>
internal sealed record RecordedClose(
    SessionCloseCause Cause,
    string? By = null,
    string? Why = null,
    int? ExitCode = null,
    DateTimeOffset? OpenedAt = null,
    string? Detail = null,
    bool Unconfirmed = false)
{
    /// <summary>A close nobody recorded, after the opening at <paramref name="openedAt"/>.</summary>
    public static RecordedClose Unrecorded(DateTimeOffset openedAt) => new(SessionCloseCause.Unrecorded, OpenedAt: openedAt);

    /// <summary>The JSON one <c>closed</c> statement carries.</summary>
    public string Write()
    {
        var value = new System.Text.Json.Nodes.JsonObject { ["cause"] = Cause.ToString() };

        if (By is not null)
        {
            value["by"] = By;
        }

        if (Why is not null)
        {
            value["why"] = Why;
        }

        if (ExitCode is { } code)
        {
            value["exitCode"] = code;
        }

        if (OpenedAt is { } opened)
        {
            value["openedAt"] = SessionRecordReader.Stamp(opened);
        }

        if (Detail is not null)
        {
            value["detail"] = Detail;
        }

        if (Unconfirmed)
        {
            value["unconfirmed"] = true;
        }

        return value.ToJsonString();
    }

    /// <summary>A <c>closed</c> statement back out of its value. Unreadable text becomes a close of unknown cause, because refusing it would cost the session.</summary>
    public static RecordedClose Read(string value)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(value) is not System.Text.Json.Nodes.JsonObject read)
            {
                return new RecordedClose(SessionCloseCause.Unknown, Detail: RecordText.OneLine(value));
            }

            var cause = Enum.TryParse<SessionCloseCause>(WireJson.TextMember(read, "cause"), ignoreCase: false, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : SessionCloseCause.Unknown;

            return new RecordedClose(
                cause,
                line(read, "by"),
                line(read, "why"),
                WireJson.Value<int>(read["exitCode"]),
                WireJson.TextMember(read, "openedAt") is { } stamp ? SessionRecordReader.Moment(stamp) : null,
                line(read, "detail") ?? (cause is SessionCloseCause.Unknown ? line(read, "cause") : null),
                WireJson.Value<bool>(read["unconfirmed"]) is true);
        }
        catch (JsonException)
        {
            return new RecordedClose(SessionCloseCause.Unknown, Detail: RecordText.OneLine(value));
        }

        // Each stands inside a sentence of BrowserAI's own.
        static string? line(System.Text.Json.Nodes.JsonObject read, string name) =>
            WireJson.TextMember(read, name) is { } text ? RecordText.OneLine(text) : null;
    }
}
