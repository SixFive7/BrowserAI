// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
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

    /// <summary>Passes a call that met every check on to its session's browser server, and answers it.</summary>
    /// <param name="live">The session, which this caller drives.</param>
    /// <param name="call">The call to answer.</param>
    /// <param name="request">Its request, which is not changed.</param>
    /// <param name="arguments">The arguments in it.</param>
    /// <param name="tool">The tool it names.</param>
    /// <param name="why">What the caller said it is for.</param>
    /// <param name="behind">The person's switch that the tool waits for, or <see langword="null"/>.</param>
    /// <param name="alsoNeeds">The program it needs besides the browser, or <see langword="null"/>.</param>
    /// <param name="waitsForItsBrowser">Whether one of the two is still being installed.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>A task that completes once the call is answered and its row is settled.</returns>
    private async Task ForwardAsync(
        LiveSession live,
        CallInHand call,
        JsonRpcRequest request,
        JsonObject? arguments,
        string tool,
        string why,
        ToolSwitch? behind,
        string? alsoNeeds,
        bool waitsForItsBrowser,
        CancellationToken cancellationToken)
    {
        // Logged before the call goes out, so that a call that never returns has left its reason.
        SessionToolLog.Why(live.Logger, tool, why);

        // The row is written before the call, and a call that cannot be recorded is not forwarded: a gap in the
        // session's record that nobody is told about is worse than a refusal. From here until the row is
        // settled the call counts as running on the session, also when its client has gone.
        using var running = live.Running(onlyWaits: waitsForItsBrowser);
        long row;

        // The calls to one session go into its record and to its browser in the order they came. One that waits for a
        // download takes its turn after that, so that the calls behind it can say what they wait for.
        if (!waitsForItsBrowser)
        {
            await call.ItsTurnAsync(cancellationToken).ConfigureAwait(false);

            if (alsoNeeds is not null)
            {
                await call.LetsThoseAsideGoFirstAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        try
        {
            row = await live.Lock.AppendAsync(tool, why).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
        {
            ProxyLog.LogEntryRefused(live.Logger, tool, live.Location.FullPath, failure);

            await RefuseAsync(live, call, SessionErrors.SessionLogCouldNotBeWritten(tool, live.Lock.Location.DataFile, failure.Message)).ConfigureAwait(false);
            return;
        }

        var outcome = SessionStore.InFlight;
        byte[]? payload = null;

        // The row's outcome comes before the answer goes out, so that an answer that cannot be sent does not change it.
        Task failAsync(string refusal)
        {
            outcome = SessionStore.Failed;
            payload = Encoding.UTF8.GetBytes(refusal);

            return RefuseAsync(live, call, refusal);
        }

        // The arguments and the answer pass unchanged, apart from `session` and `why`, which BrowserAI added.
        // They are removed from a clone, because the request object is the SDK's and may be read again. The
        // child's allowUnrestrictedFileAccess is false, which is what keeps its files inside output\.
        var isPageTool = string.Equals(tool, SessionToolSurface.PageTool, StringComparison.Ordinal);

        var forwarded = request.Params?.DeepClone() as JsonObject;

        if (forwarded?["arguments"] is JsonObject cloned)
        {
            _ = cloned.Remove(SessionToolSurface.SessionParameter);
            _ = cloned.Remove(SessionToolSurface.WhyParameter);
        }

        WithoutTheCallersEnvelope(forwarded);

        try
        {
            // Holds the session's countdown while the call runs, or a slow call would have its browser closed.
            using var driving = live.Driving(tool, arguments);

            // Released as soon as nobody can want the call any more; its client may go while it runs.
            call.Drives(driving);

            // A call whose browser is still being installed waits here and then runs. Its caller gets
            // `still_running` meanwhile, with how far the download is.
            if (waitsForItsBrowser)
            {
                if (await WaitForTheDownloadsAsync(call, live, tool, alsoNeeds, cancellationToken).ConfigureAwait(false) is { } whyNot)
                {
                    await failAsync(whyNot).ConfigureAwait(false);
                    return;
                }

                running.GoesOn();

                await call.ItsTurnAsync(cancellationToken).ConfigureAwait(false);
            }

            // Read again, because a call can wait minutes for its browser, and the person can have switched the
            // tool off meanwhile. From here on the call runs, and is left to end.
            if (behind is not null && await behind.RefusalAsync(tool, _host.OwnCode).ConfigureAwait(false) is { } offByNow)
            {
                ProxyLog.ToolSwitchedOff(live.Logger, tool, live.Location.FullPath);

                await failAsync(offByNow).ConfigureAwait(false);
                return;
            }

            // From here on an earlier tab close no longer explains why the browser ends.
            live.NoteTheCall();

            // The name that goes out is upstream's own name for the page's tool. It is looked up in the live tab at
            // every call, because after a navigation the same name is another page's code.
            PageToolResolution? resolved = null;

            if (isPageTool)
            {
                resolved = await PageTools.ResolvePageToolAsync(live, arguments, _host.SlowCalls.Time, cancellationToken).ConfigureAwait(false);

                if (resolved.Refusal is { } unresolved)
                {
                    await failAsync(unresolved).ConfigureAwait(false);
                    return;
                }

                forwarded = resolved.Call;
            }

            // A page's own tool can run for ever. Upstream ends it after 30 s (playwright-core 1.66), which cannot
            // be set from here; this limit is shorter, so that the model gets BrowserAI's explanation. The other
            // tools are left alone: browser_evaluate and browser_run_code_unsafe run as long as their script does.
            using var budget = isPageTool ? new CancellationTokenSource(SessionToolSurface.PageToolBudget, _host.SlowCalls.Time) : null;
            using var either = budget is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);

            ChildAnswer answer;

            try
            {
                answer = await live.Child.AskInTurnAsync(request.Method, forwarded, call.PassesItsTurn, either?.Token ?? cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (budget is { IsCancellationRequested: true } && !cancellationToken.IsCancellationRequested)
            {
                // BrowserAI's own limit and not the caller's cancellation, so the caller gets an answer. The child
                // cannot stop the page's code, and the text says so.
                var abandoned = SessionErrors.PageToolDidNotAnswer(
                    resolved!.Name,
                    resolved.WireName,
                    SessionToolSurface.PageToolBudget);

                ProxyLog.PageToolAbandoned(live.Logger, tool, live.Location.FullPath);

                await failAsync(abandoned).ConfigureAwait(false);
                return;
            }

            if (answer.WasNotSent)
            {
                // The child ended after the check that asks for it. The answer is the same, because nothing reached it.
                await live.RecordTheServerEndedAsync().ConfigureAwait(false);

                var gone = SessionErrors.BrowserServerHasGone(tool, live.Location.FullPath);

                ProxyLog.ChildHasGone(live.Logger, tool, live.Location.FullPath);

                await failAsync(gone).ConfigureAwait(false);
                return;
            }

            // What the caller and the session's record get when the child never answered. The exception goes to the log.
            var ended = SessionErrors.BrowserServerEndedDuringTheCall(tool, live.Location.FullPath);

            (outcome, payload) = Judge(tool, answer, ended);

            // Whether this call closed the last tab decides how the browser's end after it is described.
            if (outcome is SessionStore.Successful)
            {
                live.NoteWhatATabCloseLeft(tool, arguments, answer.Response?.Result);
            }

            // Before the caller hears the answer: the browser can end right after it, and an end that nobody
            // watched lets the next call start a new browser.
            live.WatchTheBrowser();

            // The answer comes from a page with other logins than the session's, so it is not handed over.
            if (live.ProfileElsewhere() is { } elsewhere)
            {
                var other = SessionErrors.BrowserRunsOnAnotherProfile(tool, live.Location.FullPath, elsewhere, reached: true);

                ProxyLog.BrowserRunsOnAnotherProfile(live.Logger, tool, live.Location.FullPath, elsewhere);

                await failAsync(other).ConfigureAwait(false);
                return;
            }

            // The one successful answer BrowserAI reads: Chromium repeats a screenshot past 16,384 px on a side and
            // still reports success. Firefox reports an error of its own past its limit. See ScreenshotLimit.
            if (outcome is SessionStore.Successful
                && string.Equals(tool, ScreenshotLimit.ScreenshotTool, StringComparison.Ordinal)
                && !BrowserConfiguration.IsFirefox(live.Config.Browser)
                && await ScreenshotLimit.RefusalAsync(answer.Response?.Result, Path.Combine(live.Location.FullPath, SessionLayout.OutputFolderName)).ConfigureAwait(false) is { } repeated)
            {
                ProxyLog.ScreenshotPastChromiumsLimit(live.Logger, tool, live.Location.FullPath);

                await failAsync(repeated).ConfigureAwait(false);
                return;
            }

            if (answer.Response is { } response)
            {
                // The one answer BrowserAI rewrites: upstream's advice to install a browser with npx, which a model
                // would run. It installs another browser in a folder BrowserAI never uses.
                if (Remediate(response) is { } corrected)
                {
                    ProxyLog.RemediationRewritten(live.Logger, tool, live.Location.FullPath);

                    await call.AnswerAsync(new CallAnswer { Result = corrected }).ConfigureAwait(false);
                    return;
                }

                // While the session's window is on the person's screen, a line of BrowserAI's follows in a text block of
                // its own. See VisibleWindowReminder.
                await AnswerChildResultAsync(live, call, tool, request.Id, response, answer.Payload).ConfigureAwait(false);
                return;
            }

            await AnswerFailureAsync(live.Logger, call, request, answer, ended).ConfigureAwait(false);
        }
        finally
        {
            // In a finally, so that every way out settles the row, a cancelled call too. A row that stays
            // `in-flight` then means that the call really never came back.
            await live.Lock.SettleAsync(
                row,
                outcome is SessionStore.InFlight ? SessionStore.Failed : outcome,
                outcome is SessionStore.InFlight
                    ? Encoding.UTF8.GetBytes("The call did not reach the child, or the caller cancelled it before an answer arrived. BrowserAI never saw a result.")
                    : payload).ConfigureAwait(false);

            // Watched above for an answered call; this is for every other way out.
            live.WatchTheBrowser();
        }
    }

    /// <summary>Waits until the session's browser is there, and after that until what this call alone needs beside it is.</summary>
    /// <remarks>
    /// The calls behind this one wait for the browser too, so it keeps its place for that. They do not need the recorder,
    /// which can be minutes later, so for that one it steps aside. A recorder that is there by the time of its turn costs
    /// it nothing: a page that was to be recorded would otherwise be opened before the recording begins.
    /// </remarks>
    /// <param name="call">The call.</param>
    /// <param name="live">The session it named.</param>
    /// <param name="tool">The tool it named.</param>
    /// <param name="alsoNeeds">The shared component it needs beside the browser, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The call's own token.</param>
    /// <returns>Why the call cannot run after all, or <see langword="null"/> when it goes on in its turn.</returns>
    private async Task<string?> WaitForTheDownloadsAsync(CallInHand call, LiveSession live, string tool, string? alsoNeeds, CancellationToken cancellationToken)
    {
        var theBrowserIsThere = alsoNeeds is not null
            && await _sessions.Browsers.LookForTheBrowserAsync(tool, alsoNeeds: null, live).ConfigureAwait(false) is (null, null);

        if (!theBrowserIsThere
            && await _sessions.Browsers.WaitForTheBrowserAsync(tool, alsoNeeds: null, live, Connection, call.WaitsFor, cancellationToken).ConfigureAwait(false) is { } noBrowser)
        {
            return noBrowser;
        }

        if (alsoNeeds is null)
        {
            return null;
        }

        // By its turn every earlier call has gone or stands aside.
        await call.ItsTurnAsync(cancellationToken).ConfigureAwait(false);

        if (!call.OneStoodAsideBefore)
        {
            var (waitsFor, noRecorder) = await _sessions.Browsers.LookForTheBrowserAsync(tool, alsoNeeds, live).ConfigureAwait(false);

            if (waitsFor is null)
            {
                return noRecorder;
            }
        }

        await call.StepsAsideAsync(cancellationToken).ConfigureAwait(false);

        if (await _sessions.Browsers.WaitForTheBrowserAsync(tool, alsoNeeds, live, Connection, call.WaitsFor, cancellationToken).ConfigureAwait(false) is { } incomplete)
        {
            return incomplete;
        }

        await call.StepsBackAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }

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
    /// recorded as a success. The note that the caller gets behind an action which may have been done stands ahead of the
    /// failure here: another conversation decides from this row whether to do it again, and it reads a long failure only
    /// in part.
    /// </remarks>
    /// <param name="tool">The tool that was called.</param>
    /// <param name="answer">What came back from the child.</param>
    /// <param name="ended">What a call is told that the child never answered.</param>
    private static (string Outcome, byte[]? Payload) Judge(string tool, ChildAnswer answer, string ended)
    {
        if (answer.Response is { } response)
        {
            if (WireJson.Value<bool>((response.Result as JsonObject)?["isError"]) is not true)
            {
                return (SessionStore.Successful, null);
            }

            var failure = answer.Payload is { } captured
                ? captured.Json
                : Encoding.UTF8.GetBytes(response.Result?.ToJsonString() ?? "the child answered with an error and no content");

            return (
                SessionStore.Failed,
                UnfinishedAction.NoteBehind(tool, response.Result) is { } note ? [.. Encoding.UTF8.GetBytes(note + "\n"), .. failure] : failure);
        }

        if (answer.ProtocolFailure is { } protocolFailure)
        {
            return (
                SessionStore.Failed,
                answer.Payload is { } captured ? captured.Json : Encoding.UTF8.GetBytes(ChildsOwnWords(protocolFailure)));
        }

        return (SessionStore.Failed, Encoding.UTF8.GetBytes(ended));
    }

    /// <summary>Replaces upstream's install advice in a child's answer, or returns <see langword="null"/> when there is none.</summary>
    /// <remarks>
    /// Only an answer with <c>isError</c> is read, because a page that shows the same sentence must pass unchanged. An error
    /// answer can hold text of a page too; <see cref="ProvisioningRemediation"/> then replaces nothing but upstream's exact
    /// sentence.
    /// </remarks>
    private JsonObject? Remediate(JsonRpcResponse response)
    {
        // Through WireJson, because the plain reads throw on a wrong type or on half a character.
        if (response.Result is not JsonObject result
            || result["content"] is not JsonArray
            || WireJson.Value<bool>(result["isError"]) is not true)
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
    /// <param name="tool">The tool it named.</param>
    /// <param name="callerId">The caller's own request id.</param>
    /// <param name="response">The child's response.</param>
    /// <param name="payload">The child's frame as captured bytes, when the transport kept it.</param>
    /// <returns>The send task.</returns>
    private Task AnswerChildResultAsync(LiveSession live, CallInHand call, string tool, RequestId callerId, JsonRpcResponse response, VerbatimPayload? payload)
    {
        if (payload is null)
        {
            ProxyLog.VerbatimPayloadMissing(live.Logger, callerId.ToString(), exception: null);
        }

        return call.AnswerAsync(new CallAnswer { Result = response.Result, Bytes = payload?.Json, Note = UnfinishedAction.NoteBehind(tool, response.Result), WindowIsUp = WindowOf(live) });
    }

    /// <summary>Answers a caller with the child's own JSON-RPC error, in its own bytes when they were captured.</summary>
    /// <remarks>
    /// Without the bytes the error's <c>data</c> is lost, because the SDK's exception does not hold it as it was. That takes a
    /// frame with a <c>result</c> in front of its <c>error</c>, or a <c>result</c> that asks for input, after which the SDK
    /// (2.5.0) sends the call again under an id that nobody watches. Playwright's server (0.0.88) writes neither.
    /// </remarks>
    private static Task AnswerChildErrorAsync(ILogger log, CallInHand call, RequestId callerId, McpProtocolException exception, VerbatimPayload? payload)
    {
        if (payload is { } captured)
        {
            return call.AnswerAsync(new CallAnswer { Error = DetailFrom(captured), Bytes = captured.Json });
        }

        ProxyLog.VerbatimPayloadMissing(log, callerId.ToString(), exception);

        return call.AnswerAsync(new CallAnswer
        {
            Error = new JsonRpcErrorDetail
            {
                Code = (int)exception.ErrorCode,
                Message = ChildsOwnWords(exception),
            },
        });
    }

    /// <summary>The message of the child's error, taken out of the exception that the SDK made of it.</summary>
    private static string ChildsOwnWords(McpProtocolException exception) =>
        exception.Message.StartsWith(RemoteErrorPrefix, StringComparison.Ordinal)
            ? exception.Message[RemoteErrorPrefix.Length..]
            : exception.Message;

    /// <summary>A typed error detail from the child's own error bytes. The caller gets the bytes themselves, unless a line has to go with them.</summary>
    /// <remarks>So a part that .NET cannot read costs the call nothing.</remarks>
    private static JsonRpcErrorDetail DetailFrom(VerbatimPayload payload)
    {
        var error = JsonNode.Parse(payload.Json);

        return new JsonRpcErrorDetail
        {
            Code = WireJson.Value<int>(WireJson.Member(error, "code")) ?? (int)McpErrorCode.InternalError,
            Message = WireJson.Text(WireJson.Member(error, "message")) ?? "The browser child reported an error without a message that can be read.",
            Data = WireJson.Member(error, "data"),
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
