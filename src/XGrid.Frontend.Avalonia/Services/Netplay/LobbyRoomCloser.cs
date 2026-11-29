using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>Best-effort room cleanup shared by the network and cabinet-link sessions.</summary>
internal static class LobbyRoomCloser
{
    /// <summary>Closes a hosted room, or does nothing for a joining slot.</summary>
    /// <param name="room">Room descriptor.</param>
    /// <returns>A task that completes when the close attempt finishes.</returns>
    public static async Task CloseHostedRoomAsync(NetplayRoom room)
    {
        ArgumentNullException.ThrowIfNull(room);
        if (!room.IsHost || string.IsNullOrWhiteSpace(room.HostToken))
        {
            return;
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new LobbyApiClient(room.LobbyUri);
        try
        {
            await client
                .CloseRoomAsync(room.JoinCode, room.HostToken, cancellation.Token)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is LobbyApiException
                                              or HttpRequestException
                                              or TaskCanceledException
                                              or OperationCanceledException)
        {
            // Closing the room is best-effort; the lobby expires it on its own.
            Log.Debug(exception, "The hosted room could not be closed: {JoinCode}", room.JoinCode);
        }
    }
}
