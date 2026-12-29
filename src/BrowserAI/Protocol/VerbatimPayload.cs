// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Protocol;

/// <summary>The <c>result</c> or <c>error</c> member of one JSON-RPC response, as the exact bytes it arrived as.</summary>
/// <remarks>
/// A round trip through a <c>JsonNode</c> keeps the value and not the bytes: the writer escapes characters its own way. So
/// these bytes are copied from the child's frame into the caller's.
/// </remarks>
/// <param name="Json">The member's value, without the envelope around it.</param>
/// <param name="IsError">Whether those bytes came from <c>error</c> and not <c>result</c>.</param>
internal readonly record struct VerbatimPayload(byte[] Json, bool IsError);

/// <summary>Ties a <see cref="VerbatimPayload"/> to an outgoing message.</summary>
/// <remarks>
/// It is a table beside the message, because <c>JsonRpcMessage</c> (SDK 2.2.0) cannot be derived from. The table holds the
/// message weakly, so a response that is never sent takes its payload with it.
/// </remarks>
internal static class Verbatim
{
    private static readonly ConditionalWeakTable<JsonRpcMessage, byte[]> Payloads = [];

    /// <summary>Marks a message as one whose payload must be written unchanged.</summary>
    /// <param name="message">The outgoing response or error.</param>
    /// <param name="payload">The exact bytes to write as its <c>result</c> or <c>error</c>.</param>
    public static void Attach(JsonRpcMessage message, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(payload);

        Payloads.AddOrUpdate(message, payload);
    }

    /// <summary>Reads back what <see cref="Attach"/> recorded, if anything.</summary>
    public static bool TryGet(JsonRpcMessage message, [NotNullWhen(true)] out byte[]? payload)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Payloads.TryGetValue(message, out payload);
    }
}
