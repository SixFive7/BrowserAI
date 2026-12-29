// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>
/// Turns an answer written for MCP revision <c>2025-11-25</c> into the same answer at
/// <c>2026-07-28</c>, by adding what the later revision requires and moving nothing else.
/// </summary>
/// <remarks>
/// The revisions differ only in what stands around a result: every result says it is complete and
/// names its server, and the tool list says how long it may be kept and by whom. The result's own
/// bytes are spliced in as they are, and a member it has already is not added again, so no key
/// arrives twice. An error is the same at both revisions.
/// </remarks>
internal static class ModernResult
{
    private static readonly byte[] ServerKey = Text(MetaKeys.ServerInfo);

    private static readonly byte[] ServerMember =
        [.. Text($"\"{MetaKeys.ServerInfo}\":"), .. RelayWire.Json(JsonSerializer.SerializeToNode(BrowserProxy.CallerFacingOptions().ServerInfo!, McpJsonUtilities.DefaultOptions.GetTypeInfo<Implementation>())!)];

    private static readonly byte[] TypeMember = Text("\"resultType\":\"complete\"");

    private static readonly byte[] MetaMember = [.. Text("\"_meta\":{"), .. ServerMember, (byte)'}'];

    /// <summary>The tool list may be kept for no time, and by nobody but this client.</summary>
    /// <remarks>A list belongs to the build that answers it, and the next relay may be another build.</remarks>
    private static readonly byte[] CacheMembers = Text(string.Create(
        CultureInfo.InvariantCulture,
        $"\"ttlMs\":{(long)RelayConstants.ToolListTimeToLive.TotalMilliseconds},\"cacheScope\":\"private\""));

    /// <summary>The answer as the later revision has it; an error comes back as the same bytes.</summary>
    public static byte[] Of(RelayFrame answer, bool isToolList)
    {
        ArgumentNullException.ThrowIfNull(answer);

        if (answer.Kind is not FrameKind.Response || answer.IsError || Shape.Of(answer.Payload) is not { } shape)
        {
            return answer.Bytes;
        }

        var result = answer.Payload;
        List<byte> added = [(byte)'{'];

        if (!shape.HasType)
        {
            added.AddRange(TypeMember);
        }

        if (isToolList && !shape.HasCaching)
        {
            Separate(added);
            added.AddRange(CacheMembers);
        }

        if (!shape.HasMeta)
        {
            Separate(added);
            added.AddRange(MetaMember);
        }

        if (!shape.IsEmpty)
        {
            Separate(added);
        }

        if (shape.InsideMeta is { } inside)
        {
            // The child's own metadata stays, with the server's name in front of it.
            added.AddRange(result[1..inside]);
            added.AddRange(ServerMember);

            if (!shape.MetaIsEmpty)
            {
                added.Add((byte)',');
            }

            added.AddRange(result[inside..]);
        }
        else
        {
            added.AddRange(result[1..]);
        }

        return answer.WithPayload(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(added));
    }

    private static void Separate(List<byte> added)
    {
        if (added.Count > 1)
        {
            added.Add((byte)',');
        }
    }

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>Which of the members the later revision adds a result has already.</summary>
    /// <param name="IsEmpty">Whether it has no member at all.</param>
    /// <param name="HasType">Whether it has a <c>resultType</c>.</param>
    /// <param name="HasCaching">Whether it says how long it may be kept.</param>
    /// <param name="HasMeta">Whether it has a <c>_meta</c>, of whatever shape.</param>
    /// <param name="InsideMeta">Where the server's name goes in that <c>_meta</c>, or <see langword="null"/> when it is there already or has no place there.</param>
    /// <param name="MetaIsEmpty">Whether that <c>_meta</c> has no member.</param>
    private readonly record struct Shape(bool IsEmpty, bool HasType, bool HasCaching, bool HasMeta, int? InsideMeta, bool MetaIsEmpty)
    {
        /// <summary>Reads a result's shape, or gives <see langword="null"/> when it is no object.</summary>
        public static Shape? Of(ReadOnlySpan<byte> result)
        {
            var reader = new Utf8JsonReader(result);

            if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
            {
                return null;
            }

            var shape = new Shape(IsEmpty: true, false, false, false, null, false);

            while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
            {
                shape = shape with
                {
                    IsEmpty = false,
                    HasType = shape.HasType || WireJson.IsNamed(in reader, "resultType"u8),
                    HasCaching = shape.HasCaching || WireJson.IsNamed(in reader, "ttlMs"u8) || WireJson.IsNamed(in reader, "cacheScope"u8),
                };

                var isMeta = WireJson.IsNamed(in reader, "_meta"u8);

                _ = reader.Read();

                if (isMeta)
                {
                    shape = shape with { HasMeta = true };

                    if (reader.TokenType is JsonTokenType.StartObject)
                    {
                        shape = shape.WithMeta(ref reader);
                        continue;
                    }
                }

                reader.Skip();
            }

            return shape;
        }

        private Shape WithMeta(ref Utf8JsonReader reader)
        {
            int? inside = (int)reader.BytesConsumed;
            var empty = true;

            while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
            {
                empty = false;

                if (WireJson.IsNamed(in reader, ServerKey))
                {
                    inside = null;
                }

                _ = reader.Read();
                reader.Skip();
            }

            return this with { InsideMeta = inside, MetaIsEmpty = empty };
        }
    }
}
