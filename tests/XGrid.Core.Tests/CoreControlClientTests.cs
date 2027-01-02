using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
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
    public void ClientTimesOutWhenTheCoreDoesNotAnswer()
    {
        const string token = "0123456789abcdef";
        string portFile = Path.Combine(_root, "slow-control.port");
        using var server = new FakeCoreServer(
            portFile,
            token,
            static line =>
            {
                Thread.Sleep(2500);
                return "OK";
            });
        using var client = new CoreControlClient(portFile, token);

        ControlResponse response = client.Send("PAUSE 1");

        Assert.False(response.Ok);
        Assert.Contains("did not respond", response.Problem, StringComparison.Ordinal);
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
                return line is "WINDOW FULLSCREEN 0" or "WINDOW EXCLUSIVE 1" or "WINDOW EXCLUSIVE 0"
                    ? "OK"
                    : "ERR -2";
            });
        using var client = new CoreControlClient(portFile, token);
        var playback = new RemotePlayback(client);

        Assert.True(playback.TryToggleFullscreen(out string problem), problem);
        Assert.True(playback.TrySetFullscreenExclusive(true, out problem), problem);
        Assert.True(playback.TrySetFullscreenExclusive(false, out problem), problem);
        Assert.Equal(
            ["WINDOW FULLSCREEN 0", "WINDOW EXCLUSIVE 1", "WINDOW EXCLUSIVE 0"],
            received.ToArray());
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
    public void RemoteMedia_ProbesAndBrowsesThroughTheControlChannel()
    {
        const string token = "0123456789abcdef";
        const string imagePath = @"C:\games\Halo.iso";
        const string probeJson =
            "{\"version\":1,\"ok\":true,\"format\":\"iso\",\"streamSize\":7340032000,"
            + "\"partitionOffset\":1835008,\"leadingPartition\":true,"
            + "\"titleId\":1263882244,\"titleName\":\"Halo\",\"gameRegion\":1,"
            + "\"certificateVersion\":1,\"discNumber\":0,\"multiDisc\":false,"
            + "\"allowedMedia\":2,\"imageTimestamp\":287454020,\"imageSize\":65536}";
        const string browseJson =
            "{\"version\":1,\"ok\":true,\"format\":\"fatx\",\"fileSystem\":\"fatx\","
            + "\"streamSize\":8388608,\"partitionOffset\":0,\"leadingPartition\":false,"
            + "\"count\":1,\"truncated\":false,\"entries\":["
            + "{\"name\":\"UDATA\",\"attributes\":16,\"size\":4096,\"start\":3,"
            + "\"directory\":true}]}";
        string portFile = Path.Combine(_root, "control.port");
        string encoded = CoreControlClient.Encode(imagePath);
        var received = new ConcurrentQueue<string>();
        using var server = new FakeCoreServer(
            portFile,
            token,
            line =>
            {
                received.Enqueue(line);
                if (string.Equals(line, "MEDIA PROBE " + encoded, StringComparison.Ordinal))
                {
                    return "OK " + Convert.ToBase64String(Encoding.UTF8.GetBytes(probeJson));
                }

                return string.Equals(
                        line,
                        "MEDIA BROWSE " + encoded + " 2 3",
                        StringComparison.Ordinal)
                    ? "OK " + Convert.ToBase64String(Encoding.UTF8.GetBytes(browseJson))
                    : "ERR -2";
            });
        using var client = new CoreControlClient(portFile, token);
        var media = new RemoteMedia(client);

        Assert.True(media.TryProbe(imagePath, out CoreMediaInfo? info, out string problem), problem);
        Assert.NotNull(info);
        Assert.Equal(1263882244u, info.TitleId);
        Assert.Equal("Halo", info.TitleName);

        Assert.True(
            media.TryBrowse(imagePath, [2, 3], out CoreMediaListing? listing, out problem),
            problem);
        Assert.NotNull(listing);
        Assert.Equal("fatx", listing.FileSystem);
        Assert.Equal("UDATA", Assert.Single(listing.Entries).Name);

        Assert.False(media.TryProbe(imagePath + ".missing", out _, out problem));
        Assert.NotEmpty(problem);
        Assert.False(
            media.TryBrowse(imagePath, [0, 1, 2, 3, 4], out _, out problem));
        Assert.NotEmpty(problem);
        Assert.Contains("MEDIA BROWSE " + encoded + " 2 3", received, StringComparer.Ordinal);
    }

    [Fact]
    public void RemoteRecorder_UsesRecordCommands()
    {
        const string token = "0123456789abcdef";
        const string recordPath = @"C:\captures\game.mp4";
        string portFile = Path.Combine(_root, "control.port");
        var received = new ConcurrentQueue<string>();
        using var server = new FakeCoreServer(
            portFile,
            token,
            line =>
            {
                received.Enqueue(line);
                if (string.Equals(line, "RECORD EXTENSION", StringComparison.Ordinal))
                {
                    return "OK " + CoreControlClient.Encode("mp4");
                }

                if (string.Equals(line, "RECORD STATUS", StringComparison.Ordinal))
                {
                    return "OK 1";
                }

                if (string.Equals(line, "RECORD ERROR", StringComparison.Ordinal))
                {
                    return "OK " + CoreControlClient.Encode(string.Empty);
                }

                if (string.Equals(line, "RECORD ENCODER", StringComparison.Ordinal))
                {
                    return "OK " + CoreControlClient.Encode("h264_nvenc");
                }

                if (string.Equals(
                        line,
                        "RECORD START " + CoreControlClient.Encode(recordPath) + " 30 80 auto",
                        StringComparison.Ordinal)
                    || string.Equals(
                        line,
                        "RECORD START " + CoreControlClient.Encode(recordPath) + " 30 80 hardware",
                        StringComparison.Ordinal)
                    || string.Equals(line, "RECORD STOP", StringComparison.Ordinal))
                {
                    return "OK";
                }

                return "ERR -2";
            });
        using var client = new CoreControlClient(portFile, token);
        var recorder = new RemoteRecorder(client);

        Assert.Equal("mp4", recorder.FileExtension);
        Assert.Equal("h264_nvenc", recorder.ActiveEncoder);
        Assert.True(recorder.IsRecording);
        Assert.True(recorder.TryStart(recordPath, 30, 80, "auto", out string startProblem), startProblem);
        Assert.True(recorder.TryStart(recordPath, 30, 80, "hardware", out startProblem), startProblem);
        Assert.False(recorder.TryStart(recordPath, 30, 80, "unknown", out string invalidProblem));
        Assert.Contains("encoder", invalidProblem, StringComparison.OrdinalIgnoreCase);
        recorder.Stop();
        Assert.Contains(
            "RECORD START " + CoreControlClient.Encode(recordPath) + " 30 80 auto",
            received,
            StringComparer.Ordinal);
        Assert.Contains(
            "RECORD START " + CoreControlClient.Encode(recordPath) + " 30 80 hardware",
            received,
            StringComparer.Ordinal);
    }

    [Fact]
    public void RemoteInputRecording_UsesInputCommands()
    {
        const string token = "0123456789abcdef";
        const string inputPath = @"C:\captures\input.xgin";
        string portFile = Path.Combine(_root, "control.port");
        var received = new ConcurrentQueue<string>();
        using var server = new FakeCoreServer(
            portFile,
            token,
            line =>
            {
                received.Enqueue(line);
                if (string.Equals(line, "INPUT RECORD STATE", StringComparison.Ordinal))
                {
                    return "OK 1";
                }

                if (string.Equals(line, "INPUT ERROR", StringComparison.Ordinal))
                {
                    return "OK " + CoreControlClient.Encode(string.Empty);
                }

                if (string.Equals(line, "INPUT PLAY STATE", StringComparison.Ordinal))
                {
                    return "OK 2";
                }

                if (string.Equals(line, "INPUT INFO", StringComparison.Ordinal))
                {
                    byte[] status = new byte[40];
                    BitConverter.TryWriteBytes(status.AsSpan(0), 1u);
                    BitConverter.TryWriteBytes(status.AsSpan(4), 1u);
                    BitConverter.TryWriteBytes(status.AsSpan(8), 250UL);
                    BitConverter.TryWriteBytes(status.AsSpan(16), 42UL);
                    BitConverter.TryWriteBytes(status.AsSpan(24), 100UL);
                    BitConverter.TryWriteBytes(status.AsSpan(32), 7UL);
                    return "OK " + Convert.ToBase64String(status);
                }

                const string tailPath = @"C:\captures\tail.xgin";
                if (string.Equals(
                        line,
                        "INPUT RECORD START " + CoreControlClient.Encode(inputPath),
                        StringComparison.Ordinal)
                    || string.Equals(line, "INPUT RECORD STOP", StringComparison.Ordinal)
                    || string.Equals(
                        line,
                        "INPUT PLAY START " + CoreControlClient.Encode(inputPath),
                        StringComparison.Ordinal)
                    || string.Equals(line, "INPUT PLAY STOP", StringComparison.Ordinal)
                    || string.Equals(
                        line,
                        "INPUT RERECORD START "
                        + CoreControlClient.Encode(inputPath + "\n" + tailPath)
                        + " 0 1000",
                        StringComparison.Ordinal)
                    || string.Equals(
                        line,
                        "INPUT PLAY UNTIL "
                        + CoreControlClient.Encode(inputPath)
                        + " 0 2000",
                        StringComparison.Ordinal))
                {
                    return "OK";
                }

                return "ERR -2";
            });
        using var client = new CoreControlClient(portFile, token);
        var input = new RemoteInputRecording(client);

        Assert.True(input.IsRecording);
        Assert.True(input.IsPlaying);
        Assert.True(input.IsFinished);
        Assert.True(input.TryGetInfo(out CoreInputInfo info, out string infoProblem), infoProblem);
        Assert.Equal(CoreInputPlayState.Playing, info.PlayState);
        Assert.True(info.IsRecording);
        Assert.Equal(250ul, info.PlayElapsedNanoseconds);
        Assert.Equal(42ul, info.PlayFrame);
        Assert.Equal(100ul, info.PlayOffsetNanoseconds);
        Assert.Equal(7ul, info.RecordEntries);
        Assert.True(
            input.TryStartRecording(inputPath, out string recordProblem),
            recordProblem);
        input.StopRecording();
        Assert.True(
            input.TryStartPlayback(inputPath, out string playProblem),
            playProblem);
        input.StopPlayback();
        Assert.True(
            input.TryStartRerecord(inputPath, @"C:\captures\tail.xgin", 1000, out string rerecordProblem),
            rerecordProblem);
        Assert.True(
            input.TryStartPlaybackUntil(inputPath, 2000, out string untilProblem),
            untilProblem);
        Assert.Contains(
            "INPUT RECORD START " + CoreControlClient.Encode(inputPath),
            received,
            StringComparer.Ordinal);
    }

    [Fact]
    public void RemoteFrameHash_UsesFrameHashCommand()
    {
        const string token = "0123456789abcdef";
        string portFile = Path.Combine(_root, "control.port");
        byte[] payload = new byte[24];
        BitConverter.TryWriteBytes(payload.AsSpan(0), 1234UL);
        BitConverter.TryWriteBytes(payload.AsSpan(8), 0xAABBCCDDu);
        BitConverter.TryWriteBytes(payload.AsSpan(12), 640u);
        BitConverter.TryWriteBytes(payload.AsSpan(16), 480u);
        using var server = new FakeCoreServer(
            portFile,
            token,
            line => string.Equals(line, "FRAME HASH", StringComparison.Ordinal)
                ? "OK " + Convert.ToBase64String(payload)
                : "ERR -2");
        using var client = new CoreControlClient(portFile, token);
        var frameHash = new RemoteFrameHash(client);

        Assert.True(frameHash.TryGetFrameHash(out CoreFrameHash frame, out string problem), problem);
        Assert.Equal(1234ul, frame.FrameCount);
        Assert.Equal(0xAABBCCDDu, frame.Hash);
        Assert.Equal(640u, frame.Width);
        Assert.Equal(480u, frame.Height);
    }

    [Fact]
    public void RemoteMemory_UsesChunkedReadWriteAndHashCommands()
    {
        const string token = "0123456789abcdef";
        const uint address = 0x00100000;
        string portFile = Path.Combine(_root, "control.port");
        byte[] payload = [1, 2, 3, 4, 5, 6, 7, 8];
        byte[] hash = BitConverter.GetBytes(0x12345678u);
        using var server = new FakeCoreServer(
            portFile,
            token,
            line =>
            {
                if (string.Equals(line, "MEMORY SIZE", StringComparison.Ordinal))
                {
                    return "OK 67108864";
                }

                if (string.Equals(
                        line,
                        "MEMORY READ " + address + " " + payload.Length,
                        StringComparison.Ordinal))
                {
                    return "OK " + Convert.ToBase64String(payload);
                }

                if (string.Equals(
                        line,
                        "MEMORY WRITE " + address + " " + Convert.ToBase64String(payload),
                        StringComparison.Ordinal)
                    || string.Equals(line, "MEMORY HASH " + address + " 8", StringComparison.Ordinal))
                {
                    return string.Equals(line, "MEMORY HASH " + address + " 8", StringComparison.Ordinal)
                        ? "OK " + Convert.ToBase64String(hash)
                        : "OK";
                }

                return "ERR -2";
            });
        using var client = new CoreControlClient(portFile, token);
        var memory = new RemoteMemory(client);

        Assert.Equal(67108864u, memory.RamSize);
        byte[] destination = new byte[payload.Length];
        Assert.True(memory.TryRead(address, destination, out string readProblem), readProblem);
        Assert.Equal(payload, destination);
        Assert.True(memory.TryWrite(address, payload, out string writeProblem), writeProblem);
        Assert.True(memory.TryHash(address, 8, out uint value, out string hashProblem), hashProblem);
        Assert.Equal(0x12345678u, value);
    }

    [Fact]
    public void RemotePresentation_UsesDisplayCommands()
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
                return line.StartsWith("DISPLAY ", StringComparison.Ordinal)
                    ? "OK"
                    : "ERR -2";
            });
        using var client = new CoreControlClient(portFile, token);
        var presentation = new RemotePresentation(client);

        Assert.True(presentation.TrySetFilter(XemuPresentationFilter.Crt));
        Assert.True(presentation.TrySetFpsOverlay(true));
        Assert.True(presentation.TrySetDiagnosticOverlay(false));
        Assert.True(presentation.TrySetStatsOverlay(true));
        Assert.True(presentation.TrySetInputOverlay(true));
        Assert.True(presentation.TrySetFrameRateLimit(60));
        Assert.True(presentation.TrySetFrameRateLimit(-1));
        Assert.False(presentation.TrySetFrameRateLimit(-2));
        Assert.False(presentation.TrySetFrameRateLimit(1001));
        Assert.True(presentation.TrySetFrameSkip(true));
        Assert.True(presentation.TrySetColorAdjust(10, 20, 30, 40));
        Assert.True(presentation.TrySetGeometry(true, -5));
        Assert.False(presentation.TrySetGeometry(true, 21));
        Assert.True(presentation.TrySetAspectFit("4x3", "center"));
        Assert.True(presentation.TrySetAspectFit("16x9", "stretch"));
        Assert.True(presentation.TrySetAspectFit(null, null));
        Assert.True(presentation.TrySetCrop(8, 12, 4, 6));
        Assert.False(presentation.TrySetCrop(97, 0, 0, 0));
        Assert.True(presentation.TrySetAnisotropy(16));
        Assert.False(presentation.TrySetAnisotropy(3));
        Assert.True(presentation.TrySetFxaa(true));
        Assert.True(presentation.TrySetDownsample(4));
        Assert.False(presentation.TrySetDownsample(3));
        Assert.True(presentation.TrySetShaderPreset("crt/crt-lottes.slangp"));
        Assert.False(presentation.TrySetShaderPreset(new string('a', 512)));
        Assert.True(presentation.TrySetShaderPreset(""));
        Assert.True(presentation.TrySetShaderPresetParams("shadowMask=1.5;maskstr=0.5"));
        Assert.False(presentation.TrySetShaderPresetParams(new string('b', 4096)));
        Assert.True(presentation.TrySetShaderPresetParams(""));

        Assert.Contains("DISPLAY FILTER 3", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY OVERLAY 1", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY DIAGNOSTIC 0", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY STATS-OVERLAY 1", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY INPUT-OVERLAY 1", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY FPS 60", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY FPS -1", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY FRAMESKIP 1", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY COLOR 10 20 30 40", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY GEOMETRY 1 -5", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY ASPECT 4x3 center", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY ASPECT 16x9 stretch", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY ASPECT auto scale", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY CROP 8 12 4 6", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY ANISOTROPY 16", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY FXAA 1", received, StringComparer.Ordinal);
        Assert.Contains("DISPLAY DOWNSAMPLE 4", received, StringComparer.Ordinal);
        Assert.Contains(
            "DISPLAY PRESET " + Convert.ToBase64String(Encoding.UTF8.GetBytes("crt/crt-lottes.slangp")),
            received,
            StringComparer.Ordinal);
        Assert.Contains("DISPLAY PRESET", received, StringComparer.Ordinal);
        Assert.Contains(
            "DISPLAY PRESET-PARAMS "
                + Convert.ToBase64String(Encoding.UTF8.GetBytes("shadowMask=1.5;maskstr=0.5")),
            received,
            StringComparer.Ordinal);
        Assert.Contains("DISPLAY PRESET-PARAMS", received, StringComparer.Ordinal);
    }

    [Fact]
    public void RemotePresentation_SetsPresentModeAndHdrThroughConfig()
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
                return line.StartsWith("CONFIG SET ", StringComparison.Ordinal)
                    ? "OK"
                    : "ERR -2";
            });
        using var client = new CoreControlClient(portFile, token);
        var presentation = new RemotePresentation(client);

        Assert.True(presentation.TrySetPresentMode("mailbox"));
        Assert.False(presentation.TrySetPresentMode("bogus"));
        Assert.True(presentation.TrySetHdr(true, "scrg", 350, 1200, "soft"));
        Assert.True(presentation.TrySetHdr(false, "hdr10", 200, 1000, "clip"));
        Assert.False(presentation.TrySetHdr(true, "hdr10", 50, 1000, "clip"));
        Assert.False(presentation.TrySetHdr(true, "hdr10", 500, 450, "clip"));

        Assert.Contains("CONFIG SET present.mode=mailbox", received, StringComparer.Ordinal);
        Assert.Contains("CONFIG SET present.hdr-mode=scrg", received, StringComparer.Ordinal);
        Assert.Contains("CONFIG SET present.paper-white=350", received, StringComparer.Ordinal);
        Assert.Contains("CONFIG SET present.peak-white=1200", received, StringComparer.Ordinal);
        Assert.Contains("CONFIG SET present.tone-map=soft", received, StringComparer.Ordinal);
        Assert.Contains("CONFIG SET present.hdr=1", received, StringComparer.Ordinal);
        Assert.Contains("CONFIG SET present.hdr=0", received, StringComparer.Ordinal);
        Assert.DoesNotContain("CONFIG SET present.mode=bogus", received, StringComparer.Ordinal);
    }

    [Fact]
    public void RemoteAudio_UsesAudioCommands()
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
                if (string.Equals(line, "AUDIO", StringComparison.Ordinal))
                {
                    return "OK " + Convert.ToBase64String(Encoding.UTF8.GetBytes("wasapi"));
                }

                return line switch
                {
                    "AUDIO REOPEN" => "OK 0",
                    _ when line.StartsWith("AUDIO ", StringComparison.Ordinal) => "OK 1",
                    _ => "ERR -2",
                };
            });
        using var client = new CoreControlClient(portFile, token);
        var audio = new RemoteAudio(client);

        Assert.Equal("wasapi", audio.GetBackendName());
        Assert.True(audio.TrySetBackend("wasapi"));
        Assert.True(audio.TrySetDevice("Speakers (Realtek)"));
        Assert.True(audio.TrySetDevice(string.Empty));
        Assert.True(audio.TryReopen());
        Assert.True(audio.TrySetVolume(0.5));
        Assert.False(audio.TrySetVolume(1.5));
        Assert.False(audio.TrySetVolume(double.NaN));

        Assert.Contains("AUDIO", received, StringComparer.Ordinal);
        Assert.Contains("AUDIO BACKEND wasapi", received, StringComparer.Ordinal);
        Assert.Contains("AUDIO DEVICE Speakers (Realtek)", received, StringComparer.Ordinal);
        Assert.Contains("AUDIO DEVICE", received, StringComparer.Ordinal);
        Assert.Contains("AUDIO REOPEN", received, StringComparer.Ordinal);
        Assert.Contains("AUDIO VOLUME 0.5", received, StringComparer.Ordinal);
        Assert.DoesNotContain("AUDIO VOLUME 1.5", received, StringComparer.Ordinal);
        Assert.DoesNotContain("AUDIO VOLUME NaN", received, StringComparer.Ordinal);
    }

    [Fact]
    public void RemoteAudio_RejectsAFailedReopen()
    {
        const string token = "0123456789abcdef";
        string portFile = Path.Combine(_root, "control.port");
        using var server = new FakeCoreServer(
            portFile,
            token,
            line => string.Equals(line, "AUDIO REOPEN", StringComparison.Ordinal)
                ? "OK -1"
                : "ERR -2");
        using var client = new CoreControlClient(portFile, token);
        var audio = new RemoteAudio(client);

        Assert.False(audio.TryReopen());
        Assert.False(audio.TrySetDevice("USB Headset"));
        Assert.False(audio.TrySetVolume(0.5));
    }

    [Fact]
    public void RemoteCheats_RejectsANegativeToggleResult()
    {
        const string token = "0123456789abcdef";
        string portFile = Path.Combine(_root, "control.port");
        using var server = new FakeCoreServer(
            portFile,
            token,
            line => line switch
            {
                "CHEAT CLEAR" => "OK",
                "CHEAT ADD 0 0 QW1tbw==" => "OK 3",
                "CHEAT LINE 3 dzMyIDB4MTAwMCAx" => "OK " + CoreControlClient.Encode(string.Empty),
                "CHEAT SET 0 1" => "OK",
                "CHEAT SET 2 1" => "OK 0",
                "CHEAT SET 1 1" => "OK -2",
                _ => "ERR -2",
            });
        using var client = new CoreControlClient(portFile, token);
        var cheats = new RemoteCheats(client);

        Assert.True(cheats.TryClear(out string problem), problem);
        int index = cheats.Add("Ammo", once: false, enabled: false, out problem);
        Assert.Equal(3, index);
        Assert.True(cheats.TryAddLine(index, "w32 0x1000 1", out problem), problem);
        Assert.True(cheats.TrySetEnabled(0, true, out problem), problem);
        Assert.True(cheats.TrySetEnabled(2, true, out problem), problem);
        Assert.False(cheats.TrySetEnabled(1, true, out problem));
        Assert.Contains("refused", problem, StringComparison.Ordinal);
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
    public void SendingAfterDisposeReturnsAClosedChannelResponse()
    {
        var client = new CoreControlClient(Path.Combine(_root, "missing.port"), "token");
        client.Dispose();

        ControlResponse response = client.Send("PING");

        Assert.False(response.Ok);
        Assert.Equal(-1, response.Status);
        Assert.Contains("closed", response.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ChannelFailuresAreNotReportedAsRecordingErrors()
    {
        using var client = new CoreControlClient(Path.Combine(_root, "missing.port"), "token");
        var recorder = new RemoteRecorder(client);
        var input = new RemoteInputRecording(client);

        Assert.Equal(string.Empty, recorder.Error);
        Assert.Equal(string.Empty, input.Error);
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
