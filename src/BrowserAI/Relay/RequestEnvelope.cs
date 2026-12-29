// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>What a request at MCP revision <c>2026-07-28</c> says of itself in its <c>_meta</c>: its revision, who sent it and what that client can do.</summary>
/// <remarks>
/// <para>
/// The revision has no handshake, so every request says it again, and a server may take nothing from an earlier
/// one.
/// </para>
/// <para>
/// The shape is judged with the SDK's own types, so a request the relay takes is one the SDK's server would have
/// taken, and the SDK writes the refusal of any other (<see cref="IHandshake.RefuseAsync"/>). The log level a
/// request may ask for is not read, because BrowserAI sends no log messages.
/// </para>
/// </remarks>
internal sealed class RequestEnvelope
{
    /// <summary>The metadata keys that MCP keeps for what a request says of itself.</summary>
    public static IReadOnlyList<string> Keys { get; } = [MetaKeys.ProtocolVersion, MetaKeys.ClientInfo, MetaKeys.ClientCapabilities, MetaKeys.LogLevel];

    /// <summary>Every revision of MCP that <c>initialize</c> opens. The list is closed: the revision after these has no <c>initialize</c>.</summary>
    private static readonly string[] OpenedByInitialize = ["2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25"];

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

    /// <summary>Whether a request that comes before any opening is written for a revision that has no <c>initialize</c>.</summary>
    /// <remarks>
    /// Any of <see cref="Keys"/> says so, whatever its value, so a request with an unknown or missing revision is
    /// refused by the rules it is written for. The exception is one that names a revision <c>initialize</c> opens. The
    /// MCP SDK 2.5.0 judges a request before the opening by the same list.
    /// </remarks>
    /// <param name="parameters">The request's <c>params</c>.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsCarriedBy(ReadOnlySpan<byte> parameters)
    {
        var meta = RelayFrame.ValueOf(parameters, "_meta"u8);

        if (Revision(meta) is { } revision && OpenedByInitialize.Contains(revision, StringComparer.Ordinal))
        {
            return false;
        }

        foreach (var key in Keys)
        {
            if (!RelayFrame.ValueOf(meta, Encoding.UTF8.GetBytes(key)).IsEmpty)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads what a request says of itself out of its <c>params</c>.</summary>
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
        catch (Exception unreadable) when (WireJson.IsUnreadable(unreadable))
        {
            // A value of the wrong shape, a key written twice, or a string that is no text.
            return new RequestEnvelope(wellFormed: false, client: null, token);
        }
    }

    /// <summary>What a <c>subscriptions/listen</c> asks to hear of, or <see langword="null"/> when it carries nothing the SDK could read.</summary>
    public static SubscriptionsListenNotifications? Subscriptions(ReadOnlySpan<byte> parameters)
    {
        try
        {
            return RelayFrame.Node(RelayFrame.ValueOf(parameters, "notifications"u8)) is JsonObject asked
                ? asked.Deserialize(McpJsonUtilities.DefaultOptions.GetTypeInfo<SubscriptionsListenNotifications>())
                : null;
        }
        catch (Exception unreadable) when (WireJson.IsUnreadable(unreadable))
        {
            return null;
        }
    }

    private static string? Revision(ReadOnlySpan<byte> meta) =>
        RelayFrame.StringMember(meta, "io.modelcontextprotocol/protocolVersion"u8);

    private static bool Reads<T>(JsonObject members, string key, bool required, JsonTypeInfo<T> type)
        where T : class =>
        members.TryGetPropertyValue(key, out var value) && value is not null
            ? value.Deserialize(type) is not null
            : !required;
}
