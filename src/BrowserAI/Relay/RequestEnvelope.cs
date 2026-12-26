// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using BrowserAI.Proxy;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>
/// What a request at MCP revision <c>2026-07-28</c> says of itself in its <c>_meta</c>:
/// the revision it is written for, who sent it and what that client can do.
/// </summary>
/// <remarks>
/// <para>
/// <b>The revision has no handshake</b>, so what <c>initialize</c> said once every request
/// says again, and a server may take nothing from an earlier one. The relay reads the
/// client's name here, which is all it needs of it, and holds the rest to the shape the
/// revision requires.
/// </para>
/// <para>
/// <b>The shape is judged with the SDK's own types</b>, the ones its server reads the same
/// members into, so a request the relay takes is one that server would have taken, and the
/// refusal of any other is the SDK's to write (<see cref="IHandshake.RefuseAsync"/>).
/// </para>
/// <para>
/// <b>The log level a request may ask for is not read.</b> The revision deprecates it, and
/// BrowserAI sends a client no log messages at any level, so on a tool list or a call it is
/// passed over; for what the SDK's server answers itself that server judges it.
/// </para>
/// </remarks>
internal sealed class RequestEnvelope
{
    private RequestEnvelope(bool wellFormed, JsonObject? client, RequestId? progressToken)
    {
        IsWellFormed = wellFormed;
        Client = client;
        ProgressToken = progressToken;
    }

    /// <summary>Whether it names the revision BrowserAI serves this way, and carries every member that revision requires in the shape it requires.</summary>
    public bool IsWellFormed { get; }

    /// <summary>The client's <c>clientInfo</c> as it wrote it, or <see langword="null"/> when it sent none, which the revision allows.</summary>
    public JsonObject? Client { get; }

    /// <summary>The token the client gave for progress on this request, or <see langword="null"/> when it wants none.</summary>
    public RequestId? ProgressToken { get; }

    /// <summary>Whether a request names a revision that has no <c>initialize</c>, known to this build or not.</summary>
    /// <remarks>
    /// <b>By the date the revision is named after</b>: <c>2026-07-28</c> is the first with
    /// no handshake and every later one is without it as well. A request that names an
    /// earlier revision, or whose version cannot be read, is not one of these and is
    /// answered as it always was.
    /// </remarks>
    /// <param name="parameters">The request's <c>params</c>.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool NamesAModernRevision(ReadOnlySpan<byte> parameters) =>
        Revision(RelayFrame.ValueOf(parameters, "_meta"u8)) is { } revision
        && string.CompareOrdinal(revision, BrowserProxy.ModernCallerProtocolVersion) >= 0;

    /// <summary>Reads what a request says of itself.</summary>
    /// <param name="parameters">The request's <c>params</c>.</param>
    /// <returns>What it says, and whether that is what the revision requires.</returns>
    public static RequestEnvelope Read(ReadOnlySpan<byte> parameters)
    {
        var meta = RelayFrame.ValueOf(parameters, "_meta"u8);
        var token = RelayFrame.IdMember(meta, "progressToken"u8);

        try
        {
            if (Revision(meta) is not BrowserProxy.ModernCallerProtocolVersion
                || RelayFrame.Node(meta) is not JsonObject members
                || !Reads(members, MetaKeys.ClientCapabilities, required: true, McpJsonUtilities.DefaultOptions.GetTypeInfo<ClientCapabilities>())
                || !Reads(members, MetaKeys.ClientInfo, required: false, McpJsonUtilities.DefaultOptions.GetTypeInfo<Implementation>()))
            {
                return new RequestEnvelope(wellFormed: false, client: null, token);
            }

            return new RequestEnvelope(wellFormed: true, members[MetaKeys.ClientInfo] as JsonObject, token);
        }
        catch (Exception unreadable) when (unreadable is JsonException or ArgumentException or InvalidOperationException)
        {
            // A value of the wrong shape, a key written twice, or a string that is no text.
            return new RequestEnvelope(wellFormed: false, client: null, token);
        }
    }

    /// <summary>What a <c>subscriptions/listen</c> asks to hear of.</summary>
    /// <param name="parameters">The request's <c>params</c>.</param>
    /// <returns>The filter, or <see langword="null"/> when it carries none the SDK could read.</returns>
    public static SubscriptionsListenNotifications? Subscriptions(ReadOnlySpan<byte> parameters)
    {
        try
        {
            return RelayFrame.Node(RelayFrame.ValueOf(parameters, "notifications"u8)) is JsonObject asked
                ? asked.Deserialize(McpJsonUtilities.DefaultOptions.GetTypeInfo<SubscriptionsListenNotifications>())
                : null;
        }
        catch (Exception unreadable) when (unreadable is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? Revision(ReadOnlySpan<byte> meta)
    {
        try
        {
            return RelayFrame.StringMember(meta, "io.modelcontextprotocol/protocolVersion"u8);
        }
        catch (InvalidOperationException)
        {
            // A string that is no text names no revision.
            return null;
        }
    }

    private static bool Reads<T>(JsonObject members, string key, bool required, JsonTypeInfo<T> type)
        where T : class =>
        members.TryGetPropertyValue(key, out var value) && value is not null
            ? value.Deserialize(type) is not null
            : !required;
}
