// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BrowserAI.Tests.Harness;

/// <summary>Answers <c>tools/list</c> in a rig that has no relay, with the list that a relay answers.</summary>
/// <remarks>
/// A relay never passes <c>tools/list</c> on, so the program behind it has no answer to one. The rigs without a relay need
/// the list, because their clients ask for it as real ones do.
/// </remarks>
internal static class RelayToolList
{
    /// <summary>Puts the answer in front of a proxy's own filter.</summary>
    /// <param name="options">The options of the proxy's server.</param>
    /// <param name="environment">What the sessions behind it are made with: upstream's tools and the verdicts.</param>
    /// <returns>The same options.</returns>
    public static McpServerOptions WithTheListOfARelay(this McpServerOptions options, SessionEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);

        options.Filters.Message.IncomingFilters.Insert(0, next => (context, cancellationToken) =>
            context.JsonRpcMessage is JsonRpcRequest { Method: RequestMethods.ToolsList } request
                ? context.Server.SendMessageAsync(
                    new JsonRpcResponse { Id = request.Id, Result = SessionToolSurface.Rewrite(environment.UpstreamTools.Result(), environment.Verdicts) },
                    cancellationToken)
                : next(context, cancellationToken));

        return options;
    }
}
