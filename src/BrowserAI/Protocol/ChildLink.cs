// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Protocol;

/// <summary>Wraps a client transport and keeps hold of the live transport the SDK client connects through.</summary>
/// <remarks>
/// <c>McpClient.CreateAsync</c> connects the transport itself and keeps it private, while the proxy needs it for the
/// raw bytes of the child's results. A transport without raw bytes is refused, because a re-serialised result
/// would be a silent change of what the child sent.
/// </remarks>
/// <param name="inner">The transport that starts and speaks to the child.</param>
internal sealed class ChildLink(IClientTransport inner) : IClientTransport
{
    /// <inheritdoc />
    public string Name => inner.Name;

    /// <summary>The live transport, once the client has connected through it.</summary>
    /// <exception cref="InvalidOperationException">Nothing has connected yet.</exception>
    public JsonLinesTransport Session =>
        Connected ?? throw new InvalidOperationException("The child transport has not been connected yet.");

    private JsonLinesTransport? Connected { get; set; }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The inner transport is not one whose bytes the proxy can keep.</exception>
    public async Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default)
    {
        var transport = await inner.ConnectAsync(cancellationToken).ConfigureAwait(false);

        if (transport is not JsonLinesTransport session)
        {
            await transport.DisposeAsync().ConfigureAwait(false);

            throw new InvalidOperationException(
                $"'{inner.Name}' connected a {transport.GetType().Name}, which BrowserAI cannot read raw frames from. Byte-identical passthrough needs a {nameof(JsonLinesTransport)}, and answering with a re-serialised result instead would be a silent loss.");
        }

        Connected = session;
        return transport;
    }
}
