using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>
/// Opens the lobby's per-room TCP control relay. The client proves its slot
/// token against the relay's fresh challenge and receives the paired preamble;
/// after that the relay is byte-transparent, so the Chihiro cabinet link can
/// use it as a normal stream.
/// </summary>
internal static class LobbyTcpRelay
{
    /// <summary>Connects and waits until the relay pairs the host and join.</summary>
    /// <param name="host">Relay host.</param>
    /// <param name="port">Relay port.</param>
    /// <param name="roomId">Opaque room id.</param>
    /// <param name="token">Slot token.</param>
    /// <param name="slot">Player slot (host zero, join one).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The connected, paired client.</returns>
    /// <exception cref="InvalidDataException">Thrown when the paired preamble is invalid.</exception>
    public static async Task<TcpClient> ConnectAsync(
        string host,
        int port,
        ulong roomId,
        Guid token,
        byte slot,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, ushort.MaxValue);
        if (slot >= LobbyProtocol.PlayerSlots)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }

        var client = new TcpClient
        {
            NoDelay = true,
        };
        try
        {
            await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            NetworkStream stream = client.GetStream();
            byte[] challenge = new byte[LobbyRelayProtocol.ChallengeSize];
            await stream.ReadExactlyAsync(challenge, cancellationToken).ConfigureAwait(false);
            if (!LobbyRelayProtocol.TryDecodeChallenge(challenge, out ReadOnlyMemory<byte> nonce))
            {
                throw new InvalidDataException("The lobby TCP relay challenge is not recognized.");
            }

            byte[] connect = new byte[LobbyRelayProtocol.ConnectSize];
            _ = LobbyRelayProtocol.EncodeConnectProof(connect, roomId, slot, token, nonce.Span);
            await stream.WriteAsync(connect, cancellationToken).ConfigureAwait(false);
            byte[] paired = new byte[LobbyRelayProtocol.PairedSize];
            await stream.ReadExactlyAsync(paired, cancellationToken).ConfigureAwait(false);
            if (!LobbyRelayProtocol.TryDecodePaired(paired, out byte localSlot, out byte peerSlot)
                || localSlot != slot
                || (slot == 0
                    ? peerSlot == 0 || !LobbyProtocol.IsValidPlayerSlot(peerSlot)
                    : peerSlot != 0))
            {
                throw new InvalidDataException("The lobby TCP relay preamble is not recognized.");
            }

            return client;
        }
        catch (Exception exception)
        {
            Log.Debug(exception, "The lobby TCP relay connection failed");
            client.Dispose();
            throw;
        }
    }
}
