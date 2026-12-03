using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>Pins the separate core's line protocol and the client's parsing.</summary>
public sealed class CoreControlClientTests : IDisposable
{
    private readonly string _root;

    public CoreControlClientTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "xgrid-control-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }

    [Fact]
    public void ClientAuthenticatesAndParsesIntegerAndStringPayloads()
    {
        const string token = "0123456789abcdef";
        string portFile = Path.Combine(_root, "control.port");
        using var server = new FakeCoreServer(
            portFile,
            token,
            static line => line switch
            {
                "PAUSE 1" => "OK",
                "SNAPSHOT COUNT" => "OK 2",
                "SNAPSHOT NAME 0" => "OK " + CoreControlClient.Encode("slot one"),
                _ => "ERR -2",
            });
        using var client = new CoreControlClient(portFile, token);

        ControlResponse pause = client.Send("PAUSE 1");
        Assert.True(pause.Ok);
        Assert.Equal(0, pause.Status);

        Assert.True(client.TryGetInt("SNAPSHOT COUNT", out int count, out string problem), problem);
        Assert.Equal(2, count);

        Assert.True(client.TryGetString("SNAPSHOT NAME 0", out string name, out problem), problem);
        Assert.Equal("slot one", name);
    }

    [Fact]
    public void RemotePlayback_TogglesFullscreenThroughTheWindowCommand()
    {
        const string token = "0123456789abcdef";
        string portFile = Path.Combine(_root, "control.port");
        var received = new ConcurrentQueue<string>();
        using var server = new FakeCoreServer(
            portFile,
            token,
            line =>
            {
                received.Enqueue(line);
                return string.Equals(line, "WINDOW FULLSCREEN 0", StringComparison.Ordinal)
                    ? "OK"
                    : "ERR -2";
            });
        using var client = new CoreControlClient(portFile, token);
        var playback = new RemotePlayback(client);

        Assert.True(playback.TryToggleFullscreen(out string problem), problem);
        Assert.Equal("WINDOW FULLSCREEN 0", Assert.Single(received));
    }

    [Fact]
    public void RemoteMemoryCards_UsesTheSlotAndPathCommands()
    {
        const string token = "0123456789abcdef";
        const string cardPath = @"C:\cards\player.img";
        string portFile = Path.Combine(_root, "control.port");
        string encoded = CoreControlClient.Encode(cardPath);
        using var server = new FakeCoreServer(
            portFile,
            token,
            line =>
            {
                if (string.Equals(line, "XMU STATUS", StringComparison.Ordinal))
                {
                    return "OK 2";
                }

                if (string.Equals(line, "XMU ERROR", StringComparison.Ordinal))
                {
                    return "OK " + CoreControlClient.Encode("card busy");
                }

                if (string.Equals(line, "XMU ATTACH 1:0:" + encoded, StringComparison.Ordinal))
                {
                    return "OK";
                }

                if (string.Equals(line, "XMU DETACH 1:0", StringComparison.Ordinal))
                {
                    return "OK";
                }

                if (string.Equals(line, "XMU ATTACHED 1:0", StringComparison.Ordinal))
                {
                    return "OK 1";
                }

                return string.Equals(line, "XMU PATH 1:0", StringComparison.Ordinal)
                    ? "OK " + encoded
                    : "ERR -2";
            });
        using var client = new CoreControlClient(portFile, token);
        var cards = new RemoteMemoryCards(client);

        Assert.Equal(XemuMemoryCardStatus.Completed, cards.Status);
        Assert.Equal("card busy", cards.Error);
        Assert.True(cards.IsAttached(1, 0));
        Assert.Equal(cardPath, cards.GetPath(1, 0));
        Assert.True(cards.TryAttach(1, 0, cardPath, out string attachProblem), attachProblem);
        Assert.True(cards.TryDetach(1, 0, out string detachProblem), detachProblem);
    }

    [Fact]
    public void ClientExposesAnErrorStatusFromTheCore()
    {
        const string token = "0123456789abcdef";
        string portFile = Path.Combine(_root, "control.port");
        using var server = new FakeCoreServer(portFile, token, static _ => "ERR -3");
        using var client = new CoreControlClient(portFile, token);

        ControlResponse response = client.Send("SNAPSHOT SAVE eA==");

        Assert.False(response.Ok);
        Assert.Equal(-3, response.Status);
    }

    [Fact]
    public void ClientRejectsAConnectionWithTheWrongToken()
    {
        const string token = "0123456789abcdef";
        string portFile = Path.Combine(_root, "control.port");
        using var server = new FakeCoreServer(portFile, "fedcba9876543210", static _ => "OK");
        using var client = new CoreControlClient(portFile, token);

        ControlResponse response = client.Send("PING");

        Assert.False(response.Ok);
        Assert.Contains("token", response.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MissingPortFileIsReportedWithoutThrowing()
    {
        using var client = new CoreControlClient(Path.Combine(_root, "missing.port"), "token");

        ControlResponse response = client.Send("PING");

        Assert.False(response.Ok);
        Assert.Contains("not ready", response.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Base64RoundTripsPathsAndNames()
    {
        const string text = "save slot / é / 日本";

        Assert.Equal(text, CoreControlClient.Decode(CoreControlClient.Encode(text)));
        Assert.Equal(string.Empty, CoreControlClient.Decode("not base64!"));
    }

    private sealed class FakeCoreServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Task _task;

        public FakeCoreServer(string portFile, string token, Func<string, string> handler)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            File.WriteAllText(portFile, port.ToString(CultureInfo.InvariantCulture));
            _task = Task.Run(async () =>
            {
                using TcpClient client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                using NetworkStream stream = client.GetStream();
                using var reader = new StreamReader(stream, new UTF8Encoding(false));
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.NewLine = "\n";
                writer.AutoFlush = true;
                string? hello = await reader.ReadLineAsync().ConfigureAwait(false);
                writer.WriteLine(
                    string.Equals(hello, "HELLO " + token, StringComparison.Ordinal) ? "OK" : "ERR -1");
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    writer.WriteLine(handler(line));
                }
            });
        }

        public void Dispose()
        {
            _listener.Stop();
            try
            {
                _ = _task.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // The client closing the socket is the normal end of a test.
            }
        }
    }
}
