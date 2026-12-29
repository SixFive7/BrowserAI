// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Proxy;

/// <summary>A call that goes on to its session's browser server: what is sent, and what its answer becomes.</summary>
internal sealed partial class BrowserProxy
{
    /// <summary>What the SDK puts in front of every message it takes out of a child's JSON-RPC error.</summary>
    /// <remarks>Only met when the raw error frame was not captured.</remarks>
    private const string RemoteErrorPrefix = "Request failed (remote): ";

    /// <summary>Takes off a call what it says of itself at revision <c>2026-07-28</c>, before it goes to a child.</summary>
    /// <remarks>
    /// Those keys name the caller's revision and client, and the child was opened by BrowserAI at another revision.
    /// Everything else in <c>_meta</c> goes on, a progress token included.
    /// </remarks>
    /// <param name="parameters">The call's parameters, already BrowserAI's own copy.</param>
    private static void WithoutTheCallersEnvelope(JsonObject? parameters)
    {
        if (parameters?["_meta"] is not JsonObject meta)
        {
            return;
        }

        var removed = false;

        foreach (var key in Relay.RequestEnvelope.Keys)
        {
            removed |= meta.Remove(key);
        }

        if (removed && meta.Count is 0)
        {
            _ = parameters.Remove("_meta");
        }
    }

    /// <summary>How a forwarded call ended, and what the session's record keeps of it: nothing of a call that worked, the whole failure otherwise.</summary>
    /// <remarks>
    /// Upstream answers a tool's error inside an ordinary result, so <c>isError</c> has to be read, or every timeout would be
    /// recorded as a success.
    /// </remarks>
    private static (string Outcome, byte[]? Payload) Judge(ChildAnswer answer)
    {
        if (answer.Response is { } response)
        {
            if ((response.Result as JsonObject)?["isError"]?.GetValueKind() is not JsonValueKind.True)
            {
                return (SessionStore.Successful, null);
            }

            return (
                SessionStore.Failed,
                answer.Payload is { } captured
                    ? captured.Json
                    : Encoding.UTF8.GetBytes(response.Result?.ToJsonString() ?? "the child answered with an error and no content"));
        }

        if (answer.ProtocolFailure is { } protocolFailure)
        {
            return (
                SessionStore.Failed,
                answer.Payload is { } captured ? captured.Json : Encoding.UTF8.GetBytes(protocolFailure.ToString()));
        }

        return (
            SessionStore.Failed,
            Encoding.UTF8.GetBytes(
                answer.TransportFailure?.ToString() ?? "The child answered with neither a result nor an error."));
    }

    /// <summary>Replaces upstream's install advice in a child's answer, or returns <see langword="null"/> when there is none.</summary>
    /// <remarks>
    /// Only an answer with <c>isError</c> is read, because a page that shows the same sentence must pass unchanged. An error
    /// answer can hold text of a page too; <see cref="ProvisioningRemediation"/> then replaces nothing but upstream's exact
    /// sentence.
    /// </remarks>
    private JsonObject? Remediate(JsonRpcResponse response)
    {
        // `GetValueKind()` and WireJson, because the plain reads throw on a wrong type or on half a character.
        if (response.Result is not JsonObject result
            || result["content"] is not JsonArray
            || result["isError"]?.GetValueKind() is not JsonValueKind.True)
        {
            return null;
        }

        var copy = (JsonObject)result.DeepClone();
        var rewritten = false;

        foreach (var block in (JsonArray)copy["content"]!)
        {
            if (block is not JsonObject text
                || WireJson.Text(text["text"]) is not { } original
                || ProvisioningRemediation.Rewrite(original, _sessions.BrowsersDirectory) is not { } replacement)
            {
                continue;
            }

            text["text"] = replacement;
            rewritten = true;
        }

        return rewritten ? copy : null;
    }

    private static Task AnswerFailureAsync(ILogger log, CallInHand call, JsonRpcRequest request, ChildAnswer answer, string ended) =>
        answer.ProtocolFailure is { } protocolFailure
            ? AnswerChildErrorAsync(log, call, request.Id, protocolFailure, answer.Payload)
            : AnswerTransportFailureAsync(
                log,
                call,
                request.Id,
                request.Method,
                answer.TransportFailure ?? new InvalidOperationException("The child answered with neither a result nor an error."),
                ended);

    /// <summary>Answers a caller with the child's result, in the child's own bytes.</summary>
    /// <remarks>When the bytes were not captured, the answer is right but escaped by BrowserAI, and that is logged.</remarks>
    /// <param name="live">The session the call was made in.</param>
    /// <param name="call">The call to answer.</param>
    /// <param name="callerId">The caller's own request id.</param>
    /// <param name="response">The child's response.</param>
    /// <param name="payload">The child's frame as captured bytes, when the transport kept it.</param>
    /// <returns>The send task.</returns>
    private Task AnswerChildResultAsync(LiveSession live, CallInHand call, RequestId callerId, JsonRpcResponse response, VerbatimPayload? payload)
    {
        if (payload is null)
        {
            ProxyLog.VerbatimPayloadMissing(live.Logger, callerId.ToString());
        }

        return call.AnswerAsync(new CallAnswer { Result = response.Result, Bytes = payload?.Json, WindowIsUp = WindowOf(live) });
    }

    /// <summary>Answers a caller with the child's own JSON-RPC error, in its own bytes when they were captured.</summary>
    private static Task AnswerChildErrorAsync(ILogger log, CallInHand call, RequestId callerId, McpProtocolException exception, VerbatimPayload? payload)
    {
        if (payload is { } captured)
        {
            return call.AnswerAsync(new CallAnswer { Error = DetailFrom(captured), Bytes = captured.Json });
        }

        ProxyLog.VerbatimPayloadMissing(log, callerId.ToString());

        return call.AnswerAsync(new CallAnswer
        {
            Error = new JsonRpcErrorDetail
            {
                Code = (int)exception.ErrorCode,
                Message = exception.Message.StartsWith(RemoteErrorPrefix, StringComparison.Ordinal)
                    ? exception.Message[RemoteErrorPrefix.Length..]
                    : exception.Message,
            },
        });
    }

    /// <summary>A typed error detail from the child's own error bytes. The caller normally gets the bytes themselves.</summary>
    private static JsonRpcErrorDetail DetailFrom(VerbatimPayload payload)
    {
        var error = JsonNode.Parse(payload.Json)?.AsObject();

        return new JsonRpcErrorDetail
        {
            Code = error?["code"]?.GetValue<int>() ?? (int)McpErrorCode.InternalError,
            Message = error?["message"]?.GetValue<string>() ?? "The browser child reported an error carrying no message.",
            Data = error?["data"],
        };
    }

    /// <summary>Answers a caller whose call the child never completed.</summary>
    /// <remarks>As a JSON-RPC error and not a tool result: the transport failed, and the message says how to bring the session back.</remarks>
    private static Task AnswerTransportFailureAsync(ILogger log, CallInHand call, RequestId callerId, string method, Exception cause, string ended)
    {
        ProxyLog.ChildDidNotAnswer(log, method, callerId.ToString(), cause);

        return call.AnswerAsync(new CallAnswer
        {
            Error = new JsonRpcErrorDetail
            {
                Code = (int)McpErrorCode.InternalError,
                Message = ended,
            },
        });
    }
}
