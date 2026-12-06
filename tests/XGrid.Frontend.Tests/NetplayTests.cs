using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services.Netplay;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Unit coverage for the network-play framing, DHCP and lobby contract.</summary>
public sealed class NetplayTests
{
    private const ulong GuestMac = 0x00_50_F2_A4_F5_A8;

    [Fact]
    public void Framing_RoundTripsAnEthernetFrame()
    {
        byte[] frame = [0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB, 0x08, 0x00, 0x01];
        byte[] packet = new byte[NetplayFraming.HeaderLength + frame.Length];

        int length = NetplayFraming.Wrap(frame, packet);

        Assert.Equal(packet.Length, length);
        Assert.True(NetplayFraming.TryUnwrap(packet, out ReadOnlySpan<byte> unwrapped));
        Assert.Equal(frame, unwrapped.ToArray());
    }

    [Fact]
    public void Framing_RejectsAnUnknownMagic()
    {
        byte[] packet = [0x00, 0x00, 0x00, 0x00, NetplayFraming.Version, 0, 0x08, 0x00];

        Assert.False(NetplayFraming.TryUnwrap(packet, out _));
    }

    [Fact]
    public void LobbyDatagram_RoundTripsEndpointAndToken()
    {
        var peer = new IPEndPoint(IPAddress.Parse("203.0.113.9"), 45678);
        var token = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
        var datagram = new LobbyDatagram(
            LobbyDatagramType.Peer,
            1,
            0x0C47_6A35_B478_A9D0,
            token,
            0x1122_3344_5566_7788,
            peer,
            41000,
            LobbyTransportMode.Relay);
        byte[] buffer = new byte[LobbyDatagramCodec.Size];

        int length = LobbyDatagramCodec.Encode(buffer, datagram);

        Assert.Equal(LobbyDatagramCodec.Size, length);
        Assert.True(LobbyDatagramCodec.TryDecode(buffer, out LobbyDatagram decoded));
        Assert.Equal(datagram, decoded);
    }

    [Fact]
    public void DhcpServer_OffersTheConfiguredAddressAndOptions()
    {
        var server = new DhcpServer(
            IPAddress.Parse("10.77.0.1"),
            IPAddress.Parse("10.77.0.100"),
            NetplayEthernetBridge.ServerMac);
        byte[] request = BuildDhcpRequest();
        Assert.True(EthernetFrame.TryGetUdp(
            request,
            out _,
            out int payloadOffset,
            out int payloadLength,
            out _,
            out _,
            out _,
            out _));
        Assert.Equal(300, payloadLength);
        Assert.Equal(1, request[payloadOffset + 240 + 2]);

        Assert.True(server.TryHandleDhcp(request, out byte[] reply));

        Assert.True(EthernetFrame.TryGetUdp(
            reply,
            out _,
            out int replyOffset,
            out int replyLength,
            out _,
            out _,
            out ushort sourcePort,
            out ushort destinationPort));
        Assert.Equal(67, sourcePort);
        Assert.Equal(68, destinationPort);
        Assert.Equal(2, reply[replyOffset]);
        Assert.Equal(
            IPAddress.Parse("10.77.0.100").GetAddressBytes(),
            reply.AsSpan(replyOffset + 16, 4).ToArray());
        Assert.Equal(
            IPAddress.Parse("10.77.0.1").GetAddressBytes(),
            reply.AsSpan(replyOffset + 20, 4).ToArray());
        Assert.Equal(2, FindOption(reply.AsSpan(replyOffset, replyLength), 53));
        Assert.Equal(
            IPAddress.Parse("10.77.0.1").GetAddressBytes(),
            FindOptionBytes(reply.AsSpan(replyOffset, replyLength), 54));
        Assert.Equal(NetplayEthernetBridge.ServerMac, EthernetFrame.SourceMac(reply));
        Assert.True(EthernetFrame.IsBroadcast(EthernetFrame.DestinationMac(reply)));
    }

    [Fact]
    public void DhcpServer_AnswersArpForItsOwnAddress()
    {
        var server = new DhcpServer(
            IPAddress.Parse("10.77.0.1"),
            IPAddress.Parse("10.77.0.100"),
            NetplayEthernetBridge.ServerMac);
        byte[] request = BuildArpRequest();

        Assert.True(server.TryHandleArp(request, out byte[] reply));

        Assert.True(EthernetFrame.TryGetArp(reply, out ArpPacket arp));
        Assert.Equal(2, arp.Operation);
        Assert.Equal(NetplayEthernetBridge.ServerMac, arp.SenderMac);
        Assert.Equal(IPAddress.Parse("10.77.0.1").GetAddressBytes(), Bytes(arp.SenderAddress));
        Assert.Equal(GuestMac, arp.TargetMac);
    }

    [Fact]
    public void ContentId_UsesTheFileNameWhenTheTitleIdIsUnknown()
    {
        string directory = Path.Combine(Path.GetTempPath(), "xgrid-netplay-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "Halo 2 (USA).iso");
            File.WriteAllBytes(path, []);
            GameEntry? game = GameEntry.FromFile(path);
            Assert.NotNull(game);
            string content = NetplayContent.ForGame(game);
            Assert.Equal("file:HALO 2 (USA).ISO", content);
            Assert.True(NetplayContent.Matches(game, content));
            Assert.False(NetplayContent.Matches(game, "file:OTHER.ISO"));
            Assert.True(NetplayContent.Matches(game, string.Empty));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LobbyRelayConnectHeader_RoundTripsRoomTokenAndSlot()
    {
        var token = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
        byte[] header = new byte[LobbyRelayProtocol.ConnectSize];

        int length = LobbyRelayProtocol.EncodeConnect(header, 0x0C47_6A35_B478_A9D0, token, 1);

        Assert.Equal(LobbyRelayProtocol.ConnectSize, length);
        Assert.True(LobbyRelayProtocol.TryDecodeConnect(header, out ulong roomId, out Guid decoded, out byte slot));
        Assert.Equal(0x0C47_6A35_B478_A9D0UL, roomId);
        Assert.Equal(token, decoded);
        Assert.Equal(1, slot);
        Assert.True(LobbyRelayProtocol.IsPairedPreamble(LobbyRelayProtocol.PairedPreamble.Span));
    }

    [Fact]
    public void Settings_NormalizeTheLobbyAndTransport()
    {
        var settings = new NetplaySettings
        {
            LobbyUrl = "  https://lobby.example.com/  ",
            DisplayName = "  ",
            Transport = "RELAY",
        };

        settings.Normalize();

        Assert.Equal("https://lobby.example.com", settings.LobbyUrl);
        Assert.False(string.IsNullOrWhiteSpace(settings.DisplayName));
        Assert.Equal(NetplaySettings.TransportRelay, settings.Transport);

        settings.LobbyUrl = "file:///tmp/lobby";
        settings.Transport = "unknown";
        settings.Normalize();
        Assert.Equal(NetplaySettings.DefaultLobbyUrl, settings.LobbyUrl);
        Assert.Equal(NetplaySettings.TransportAuto, settings.Transport);
    }

    [Fact]
    public void RoomParsing_RejectsMalformedValues()
    {
        Assert.Equal(0x0C47_6A35_B478_A9D0UL, NetplayRoom.ParseRoomId("0c476a35b478a9d0"));
        Assert.Throws<FormatException>(() => NetplayRoom.ParseRoomId("not-hex"));
        Assert.NotEqual(Guid.Empty, NetplayRoom.ParseToken("00112233445566778899aabbccddeeff"));
        Assert.Throws<FormatException>(() => NetplayRoom.ParseToken("not-a-token"));
    }

    [Fact]
    public void RoomParsing_RejectsAnotherEmulator()
    {
        var lobbyUri = new Uri("https://lobby.example.com");
        var response = new CreateRoomResponse
        {
            Room = BuildRoom(emulator: "another-emulator"),
            HostToken = Guid.NewGuid().ToString("N"),
        };

        LobbyApiException exception = Assert.Throws<LobbyApiException>(
            () => NetplayRoom.FromHost(lobbyUri, response));

        Assert.Equal("emulator_mismatch", exception.Code);
        Assert.Contains("another-emulator", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RoomParsing_RejectsAnotherProtocolVersion()
    {
        var lobbyUri = new Uri("https://lobby.example.com");
        var response = new JoinRoomResponse
        {
            Room = BuildRoom(protocolVersion: LobbyProtocol.Version + 1),
            SlotToken = Guid.NewGuid().ToString("N"),
            Slot = 1,
        };

        LobbyApiException exception = Assert.Throws<LobbyApiException>(
            () => NetplayRoom.FromJoin(lobbyUri, response));

        Assert.Equal("protocol_mismatch", exception.Code);
        Assert.Contains(
            $"protocol {LobbyProtocol.Version + 1}",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"protocol {LobbyProtocol.Version}",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void RoomParsing_AcceptsALegacyRoomWithoutProtocolMetadata()
    {
        var lobbyUri = new Uri("https://lobby.example.com");
        var response = new CreateRoomResponse
        {
            Room = BuildRoom(emulator: string.Empty, protocolVersion: 0),
            HostToken = Guid.NewGuid().ToString("N"),
        };

        NetplayRoom room = NetplayRoom.FromHost(lobbyUri, response);

        Assert.Equal("ABC123", room.JoinCode);
        Assert.True(room.IsHost);
    }

    [Fact]
    public void RoomStatus_RejectsAnotherProtocolBeforeJoining()
    {
        var status = new RoomStatus
        {
            UdpRoomId = "0c476a35b478a9d0",
            JoinCode = "ABC123",
            Emulator = LobbyProtocol.Emulator,
            ProtocolVersion = LobbyProtocol.Version + 1,
            ContentId = "title:4D530064",
            MaxPlayers = LobbyProtocol.PlayerSlots,
        };

        LobbyApiException exception = Assert.Throws<LobbyApiException>(
            () => LobbyProtocol.EnsureCompatible(status));

        Assert.Equal("protocol_mismatch", exception.Code);
    }

    [Fact]
    public void RoomStatus_AcceptsTheCurrentProtocol()
    {
        var status = new RoomStatus
        {
            UdpRoomId = "0c476a35b478a9d0",
            JoinCode = "ABC123",
            Emulator = LobbyProtocol.Emulator,
            ProtocolVersion = LobbyProtocol.Version,
            ContentId = "title:4D530064",
            MaxPlayers = LobbyProtocol.PlayerSlots,
        };

        LobbyProtocol.EnsureCompatible(status);
    }

    [Fact]
    public async Task NetplaySession_BridgesEthernetAndDhcp_WhenTheLiveProbeIsEnabledAsync()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("XGRID_LOBBY_TEST"),
                "1",
                StringComparison.Ordinal))
        {
            return;
        }

        Uri lobbyUri = new("https://lobby.purelogiccode.com");
        using var api = new LobbyApiClient(lobbyUri);
        CreateRoomResponse hostRoom = await api.CreateRoomAsync(
            new CreateRoomRequest
            {
                ContentId = "xgrid:bridge-probe",
                DisplayName = "XGrid bridge host",
            },
            CancellationToken.None);
        NetplayRoom room = NetplayRoom.FromHost(lobbyUri, hostRoom);
        JoinRoomResponse joinRoom = await api.JoinRoomAsync(
            room.JoinCode,
            new JoinRoomRequest
            {
                ContentId = "xgrid:bridge-probe",
                DisplayName = "XGrid bridge join",
            },
            CancellationToken.None);
        NetplayRoom join = NetplayRoom.FromJoin(lobbyUri, joinRoom);
        using var hostSession = new NetplaySession(room, LobbyTransportMode.Auto);
        using var joinSession = new NetplaySession(join, LobbyTransportMode.Auto);
        hostSession.Start();
        joinSession.Start();
        using var hostCore = new FakeCore(hostSession.Tunnel.CorePort);
        using var joinCore = new FakeCore(joinSession.Tunnel.CorePort);

        Assert.True(
            await WaitAsync(() => hostSession.HasPeer && joinSession.HasPeer, 10),
            "The lobby did not exchange peer endpoints.");

        Assert.True(
            await SendCoreFrameUntilReceivedAsync(
                hostCore,
                hostSession.Tunnel.BridgePort,
                joinCore,
                10),
            "The host's Ethernet frame did not reach the join core.");

        byte[] dhcpRequest = BuildDhcpRequest();
        byte[] reply = new byte[2048];
        bool gotOffer = false;
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !gotOffer)
        {
            hostCore.Send(dhcpRequest, hostSession.Tunnel.BridgePort);
            if (hostCore.TryReceive(reply, out int length)
                && EthernetFrame.TryGetUdp(
                    reply.AsSpan(0, length),
                    out _,
                    out int payloadOffset,
                    out _,
                    out _,
                    out _,
                    out ushort sourcePort,
                    out ushort destinationPort)
                && sourcePort == 67
                && destinationPort == 68
                && reply[payloadOffset] == 2)
            {
                gotOffer = true;
            }

            await Task.Delay(50).ConfigureAwait(true);
        }

        Assert.True(gotOffer, "The bridge did not answer DHCP.");
    }

    [Fact]
    public async Task NetplaySession_BridgesEthernetAndDhcp_WithALocalDirectLobbyAsync()
    {
        using var lobby = new LocalLobbyServer();
        var room = new NetplayRoom
        {
            LobbyUri = new Uri("http://127.0.0.1/"),
            JoinCode = "LOCAL1",
            RoomId = 0x0C47_6A35_B478_A9D0,
            Token = Guid.NewGuid(),
            Slot = 0,
            IsHost = true,
            HostToken = null,
            ContentId = "xgrid:local-bridge",
            ControlRelayHost = "127.0.0.1",
            ControlRelayPort = 1,
            RendezvousHost = "127.0.0.1",
            RendezvousPort = lobby.Port,
            RelayHost = "127.0.0.1",
            RelayPort = 0,
        };
        NetplayRoom join = room with
        {
            Token = Guid.NewGuid(),
            Slot = 1,
            IsHost = false,
        };

        using var hostSession = new NetplaySession(room, LobbyTransportMode.Direct);
        using var joinSession = new NetplaySession(join, LobbyTransportMode.Direct);
        hostSession.Start();
        joinSession.Start();
        using var hostCore = new FakeCore(hostSession.Tunnel.CorePort);
        using var joinCore = new FakeCore(joinSession.Tunnel.CorePort);

        Assert.True(
            await WaitAsync(() => hostSession.HasPeer && joinSession.HasPeer, 10),
            "The local lobby did not exchange peer endpoints.");

        Assert.True(
            await SendCoreFrameUntilReceivedAsync(
                hostCore,
                hostSession.Tunnel.BridgePort,
                joinCore,
                10),
            "The host's Ethernet frame did not reach the join core.");

        Assert.True(
            await SendCoreFrameUntilReceivedAsync(
                joinCore,
                joinSession.Tunnel.BridgePort,
                hostCore,
                10),
            "The join's Ethernet frame did not reach the host core.");

        byte[] dhcpRequest = BuildDhcpRequest();
        byte[] reply = new byte[2048];
        bool gotOffer = false;
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !gotOffer)
        {
            hostCore.Send(dhcpRequest, hostSession.Tunnel.BridgePort);
            if (hostCore.TryReceive(reply, out int length)
                && EthernetFrame.TryGetUdp(
                    reply.AsSpan(0, length),
                    out _,
                    out int payloadOffset,
                    out _,
                    out _,
                    out _,
                    out ushort sourcePort,
                    out ushort destinationPort)
                && sourcePort == 67
                && destinationPort == 68
                && reply[payloadOffset] == 2)
            {
                gotOffer = true;
            }

            await Task.Delay(50).ConfigureAwait(true);
        }

        Assert.True(gotOffer, "The bridge did not answer DHCP through the local lobby.");
    }

    [Fact]
    public async Task ChihiroLink_CarriesBytes_WithALocalTcpRelayAsync()
    {
        using var relay = new LocalRelayServer();
        var room = new NetplayRoom
        {
            LobbyUri = new Uri("http://127.0.0.1/"),
            JoinCode = "LOCAL2",
            RoomId = 0x0C47_6A35_B478_A9D1,
            Token = Guid.NewGuid(),
            Slot = 0,
            IsHost = true,
            HostToken = null,
            ContentId = "xgrid:local-cabinet",
            ControlRelayHost = "127.0.0.1",
            ControlRelayPort = relay.Port,
            RendezvousHost = "127.0.0.1",
            RendezvousPort = 1,
            RelayHost = "127.0.0.1",
            RelayPort = 0,
        };
        NetplayRoom joinRoom = room with
        {
            Token = Guid.NewGuid(),
            Slot = 1,
            IsHost = false,
        };

        using var hostLink = new ChihiroLinkSession(room, isHost: true);
        using var joinLink = new ChihiroLinkSession(joinRoom, isHost: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var hostListener = new TcpListener(
            IPAddress.Loopback,
            hostLink.LaunchLink.Port + 2);
        hostListener.Start();
        try
        {
            hostLink.Start();
            joinLink.Start();
            using TcpClient hostCore = await hostListener
                .AcceptTcpClientAsync(timeout.Token)
                .ConfigureAwait(true);
            using var joinCore = new TcpClient();
            await joinCore
                .ConnectAsync(IPAddress.Loopback, joinLink.LaunchLink.Port + 2, timeout.Token)
                .ConfigureAwait(true);

            Assert.True(
                await WaitAsync(
                    () => hostLink.RelayConnected
                          && joinLink.RelayConnected
                          && hostLink.CoreConnected
                          && joinLink.CoreConnected,
                    10),
                "The local relay or the cabinet cores did not connect.");

            NetworkStream hostStream = hostCore.GetStream();
            NetworkStream joinStream = joinCore.GetStream();
            byte[] ping = [0x58, 0x47, 0x43, 0x48];
            await hostStream.WriteAsync(ping, timeout.Token).ConfigureAwait(true);
            byte[] received = new byte[ping.Length];
            await joinStream.ReadExactlyAsync(received, timeout.Token).ConfigureAwait(true);
            Assert.Equal(ping, received);

            byte[] pong = [0x43, 0x41, 0x42, 0x32];
            await joinStream.WriteAsync(pong, timeout.Token).ConfigureAwait(true);
            await hostStream.ReadExactlyAsync(received, timeout.Token).ConfigureAwait(true);
            Assert.Equal(pong, received);
        }
        finally
        {
            hostListener.Stop();
        }
    }

    [Fact]
    public async Task ChihiroLink_CarriesBytes_WhenTheLiveProbeIsEnabledAsync()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("XGRID_LOBBY_TEST"),
                "1",
                StringComparison.Ordinal))
        {
            return;
        }

        Uri lobbyUri = new("https://lobby.purelogiccode.com");
        using var api = new LobbyApiClient(lobbyUri);
        CreateRoomResponse hostRoom = await api.CreateRoomAsync(
            new CreateRoomRequest
            {
                ContentId = "xgrid:chihiro-link-probe",
                DisplayName = "XGrid cabinet 1",
            },
            CancellationToken.None);
        NetplayRoom hostDescriptor = NetplayRoom.FromHost(lobbyUri, hostRoom);
        JoinRoomResponse joinRoom = await api.JoinRoomAsync(
            hostDescriptor.JoinCode,
            new JoinRoomRequest
            {
                ContentId = "xgrid:chihiro-link-probe",
                DisplayName = "XGrid cabinet 2",
            },
            CancellationToken.None);
        NetplayRoom joinDescriptor = NetplayRoom.FromJoin(lobbyUri, joinRoom);
        using var host = new ChihiroLinkSession(hostDescriptor, isHost: true);
        using var join = new ChihiroLinkSession(joinDescriptor, isHost: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var hostListener = new TcpListener(
            IPAddress.Loopback,
            host.LaunchLink.Port + 2);
        hostListener.Start();
        try
        {
            host.Start();
            join.Start();
            using TcpClient hostCore = await hostListener
                .AcceptTcpClientAsync(timeout.Token)
                .ConfigureAwait(true);
            using var joinCore = new TcpClient();
            await joinCore
                .ConnectAsync(IPAddress.Loopback, join.LaunchLink.Port + 2, timeout.Token)
                .ConfigureAwait(true);
            try
            {
                NetworkStream hostStream = hostCore.GetStream();
                NetworkStream joinStream = joinCore.GetStream();
                byte[] ping = [0x58, 0x47, 0x43, 0x48];
                await hostStream.WriteAsync(ping, timeout.Token).ConfigureAwait(true);
                byte[] received = new byte[ping.Length];
                await joinStream.ReadExactlyAsync(received, timeout.Token).ConfigureAwait(true);
                Assert.Equal(ping, received);

                byte[] pong = [0x43, 0x41, 0x42, 0x32];
                await joinStream.WriteAsync(pong, timeout.Token).ConfigureAwait(true);
                await hostStream.ReadExactlyAsync(received, timeout.Token).ConfigureAwait(true);
                Assert.Equal(pong, received);
            }
            finally
            {
                hostListener.Stop();
            }
        }
        finally
        {
            await api.CloseRoomAsync(
                hostRoom.Room.JoinCode,
                hostRoom.HostToken,
                CancellationToken.None).ConfigureAwait(true);
        }
    }

    [Fact]
    public async Task LobbyTransport_RoundTripsFrames_WhenTheLiveProbeIsEnabledAsync()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("XGRID_LOBBY_TEST"),
                "1",
                StringComparison.Ordinal))
        {
            return;
        }

        Uri lobbyUri = new("https://lobby.purelogiccode.com");
        using var api = new LobbyApiClient(lobbyUri);
        CreateRoomResponse hostRoom = await api.CreateRoomAsync(
            new CreateRoomRequest
            {
                ContentId = "xgrid:probe",
                DisplayName = "XGrid test host",
            },
            CancellationToken.None);
        try
        {
            JoinRoomResponse joinRoom = await api.JoinRoomAsync(
                hostRoom.Room.JoinCode,
                new JoinRoomRequest
                {
                    ContentId = "xgrid:probe",
                    DisplayName = "XGrid test join",
                },
                CancellationToken.None);
            NetplayRoom host = NetplayRoom.FromHost(lobbyUri, hostRoom);
            NetplayRoom join = NetplayRoom.FromJoin(lobbyUri, joinRoom);
            using var hostTransport = new LobbyUdpTransport(new LobbyTransportOptions
            {
                Host = host.RendezvousHost,
                RendezvousPort = host.RendezvousPort,
                RelayPort = host.RelayPort,
                RoomId = host.RoomId,
                Token = host.Token,
                Slot = host.Slot,
                Mode = LobbyTransportMode.Auto,
            });
            using var joinTransport = new LobbyUdpTransport(new LobbyTransportOptions
            {
                Host = join.RendezvousHost,
                RendezvousPort = join.RendezvousPort,
                RelayPort = join.RelayPort,
                RoomId = join.RoomId,
                Token = join.Token,
                Slot = join.Slot,
                Mode = LobbyTransportMode.Auto,
            });

            byte[] pump = new byte[2048];
            bool ready = await WaitAsync(
                () =>
                {
                    _ = hostTransport.TryReceive(pump, out _);
                    _ = joinTransport.TryReceive(pump, out _);
                    return hostTransport.HasPeer && joinTransport.HasPeer;
                },
                10);
            Assert.True(
                ready,
                $"host acks={hostTransport.RegisterAcks} peers={hostTransport.PeerUpdates} "
                + $"hex={hostTransport.LastRegisterHex} err={hostTransport.LastSendError}; "
                + $"join acks={joinTransport.RegisterAcks} peers={joinTransport.PeerUpdates} "
                + $"hex={joinTransport.LastRegisterHex} err={joinTransport.LastSendError}");
            byte[] outbound = BuildProbeFrame(hostTransport.Slot);
            Assert.True(await SendUntilReceivedAsync(hostTransport, joinTransport, outbound, 10));
            byte[] back = BuildProbeFrame(joinTransport.Slot);
            Assert.True(await SendUntilReceivedAsync(joinTransport, hostTransport, back, 10));
        }
        finally
        {
            await api.CloseRoomAsync(
                hostRoom.Room.JoinCode,
                hostRoom.HostToken,
                CancellationToken.None);
        }
    }

    private static async Task<bool> SendUntilReceivedAsync(
        LobbyUdpTransport sender,
        LobbyUdpTransport receiver,
        byte[] frame,
        int seconds)
    {
        byte[] buffer = new byte[2048];
        DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            _ = sender.TrySend(frame);
            if (receiver.TryReceive(buffer, out int length))
            {
                return buffer.AsSpan(0, length).SequenceEqual(frame);
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        return false;
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, int seconds)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        return false;
    }

    private static byte[] BuildProbeFrame(byte slot)
    {
        byte[] frame = new byte[60];
        frame[0] = 0xFF;
        frame[1] = 0xFF;
        frame[2] = 0xFF;
        frame[3] = 0xFF;
        frame[4] = 0xFF;
        frame[5] = 0xFF;
        frame[6] = 0x02;
        frame[11] = slot;
        frame[12] = 0x88;
        frame[13] = 0xB5;
        return frame;
    }

    private static RoomConnectionInfo BuildRoom(
        string emulator = LobbyProtocol.Emulator,
        int protocolVersion = LobbyProtocol.Version)
    {
        return new RoomConnectionInfo
        {
            UdpRoomId = "0c476a35b478a9d0",
            JoinCode = "ABC123",
            Emulator = emulator,
            ProtocolVersion = protocolVersion,
            ContentId = "title:4D530064",
            MaxPlayers = LobbyProtocol.PlayerSlots,
            Signal = new LobbyEndpoint("lobby.example.com", 443),
            SignalPath = "/v1/rooms/ABC123/signal",
            ControlRelay = new LobbyEndpoint("relay.example.com", 40000),
            UdpRendezvous = new LobbyEndpoint("rendezvous.example.com", 5700),
            UdpRelay = new LobbyEndpoint("relay.example.com", 41000),
        };
    }

    private static byte[] BuildDhcpRequest()
    {
        byte[] payload = new byte[300];
        payload[0] = 1;
        payload[1] = 1;
        payload[2] = 6;
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), 0x1234_5678);
        payload[28] = 0x00;
        payload[29] = 0x50;
        payload[30] = 0xF2;
        payload[31] = 0xA4;
        payload[32] = 0xF5;
        payload[33] = 0xA8;
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(236, 4), 0x6382_5363);
        int offset = 240;
        payload[offset++] = 53;
        payload[offset++] = 1;
        payload[offset++] = 1;
        payload[offset++] = 55;
        payload[offset++] = 3;
        payload[offset++] = 1;
        payload[offset++] = 3;
        payload[offset++] = 6;
        payload[offset] = 255;
        return EthernetFrame.BuildUdpFrame(
            GuestMac,
            0xFFFF_FFFF_FFFF,
            0,
            0xFFFF_FFFF,
            68,
            67,
            payload);
    }

    private static byte[] BuildArpRequest()
    {
        byte[] frame = new byte[42];
        frame[0] = 0xFF;
        frame[1] = 0xFF;
        frame[2] = 0xFF;
        frame[3] = 0xFF;
        frame[4] = 0xFF;
        frame[5] = 0xFF;
        frame[6] = 0x00;
        frame[7] = 0x50;
        frame[8] = 0xF2;
        frame[9] = 0xA4;
        frame[10] = 0xF5;
        frame[11] = 0xA8;
        frame[12] = 0x08;
        frame[13] = 0x06;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(14, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(16, 2), 0x0800);
        frame[18] = 6;
        frame[19] = 4;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(20, 2), 1);
        frame[22] = 0x00;
        frame[23] = 0x50;
        frame[24] = 0xF2;
        frame[25] = 0xA4;
        frame[26] = 0xF5;
        frame[27] = 0xA8;
        ReadOnlySpan<byte> target = IPAddress.Parse("10.77.0.1").GetAddressBytes();
        target.CopyTo(frame.AsSpan(38, 4));
        return frame;
    }

    private static byte FindOption(ReadOnlySpan<byte> payload, byte code)
    {
        ReadOnlySpan<byte> bytes = FindOptionBytes(payload, code);
        return bytes.IsEmpty ? (byte)0 : bytes[0];
    }

    private static byte[] FindOptionBytes(ReadOnlySpan<byte> payload, byte code)
    {
        int offset = 240;
        while (offset < payload.Length)
        {
            byte current = payload[offset];
            if (current == 255)
            {
                break;
            }

            if (current == 0)
            {
                offset++;
                continue;
            }

            if (offset + 1 >= payload.Length)
            {
                break;
            }

            int length = payload[offset + 1];
            if (offset + 2 + length > payload.Length)
            {
                break;
            }

            if (current == code)
            {
                return payload.Slice(offset + 2, length).ToArray();
            }

            offset += 2 + length;
        }

        return [];
    }

    private static byte[] Bytes(uint address)
    {
        return
        [
            (byte)(address >> 24),
            (byte)(address >> 16),
            (byte)(address >> 8),
            (byte)address,
        ];
    }

    private static async Task<bool> SendCoreFrameUntilReceivedAsync(
        FakeCore sender,
        int bridgePort,
        FakeCore receiver,
        int seconds)
    {
        byte[] frame = BuildProbeFrame(1);
        byte[] buffer = new byte[2048];
        DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            sender.Send(frame, bridgePort);
            if (receiver.TryReceive(buffer, out int length)
                && buffer.AsSpan(0, length).SequenceEqual(frame))
            {
                return true;
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        return false;
    }

    private sealed class FakeCore : IDisposable
    {
        private readonly Socket _socket;

        public FakeCore(int port)
        {
            _socket = new Socket(
                AddressFamily.InterNetwork,
                SocketType.Dgram,
                ProtocolType.Udp);
            _socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
            _socket.ReceiveTimeout = 1;
        }

        public void Send(byte[] frame, int bridgePort)
        {
            _ = _socket.SendTo(frame, new IPEndPoint(IPAddress.Loopback, bridgePort));
        }

        public bool TryReceive(byte[] destination, out int length)
        {
            length = 0;
            if (!_socket.Poll(0, SelectMode.SelectRead))
            {
                return false;
            }

            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            length = _socket.ReceiveFrom(destination, ref from);
            return length > 0;
        }

        public void Dispose()
        {
            _socket.Dispose();
        }
    }
}
