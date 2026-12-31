// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Net;
using System.Net.Sockets;

namespace BrowserAI.Tests.Harness;

/// <summary>A connection of a test to a listener on this PC.</summary>
internal static class LoopbackSocket
{
    /// <summary>Connects to a listener on this PC, and tries again when Windows lets the connection time out.</summary>
    /// <remarks>
    /// Windows takes a connection in by itself, whether or not the listener's program asks for it yet. So a connection
    /// that times out, which takes 21 seconds, says that Windows lost it and nothing about that program. It is rare, and
    /// what brings it about is not known. A listener that is not there refuses, and that is the answer at once.
    /// </remarks>
    /// <param name="address">The address of the listener.</param>
    /// <param name="port">Its port.</param>
    /// <param name="cancellationToken">Ends the tries.</param>
    public static async Task<Socket> ConnectAsync(IPAddress address, int port, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);

        while (true)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);

            try
            {
                await socket.ConnectAsync(address, port, cancellationToken);
                return socket;
            }
            catch (SocketException lost) when (lost.SocketErrorCode is SocketError.TimedOut)
            {
                Patience.AskedAgain("a connection on this PC", "Windows' own limit");
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }
}
