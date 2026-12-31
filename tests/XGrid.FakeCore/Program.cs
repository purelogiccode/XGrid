using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace XGrid.FakeCore;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.Error.WriteLine("fake-core-args: " + string.Join(' ', args));
        Console.Error.WriteLine(
            "fake-core-env: input=" + (Environment.GetEnvironmentVariable("XGRID_INPUT_SHM") ?? string.Empty));
        string? sleepText = Environment.GetEnvironmentVariable("XGRID_FAKE_SLEEP_MS");
        if (!string.IsNullOrEmpty(sleepText)
            && int.TryParse(sleepText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sleepMs)
            && sleepMs > 0)
        {
            Thread.Sleep(sleepMs);
            return 0;
        }

        string? controlFile = Environment.GetEnvironmentVariable("XGRID_CONTROL_FILE");
        string? token = Environment.GetEnvironmentVariable("XGRID_CONTROL_TOKEN");
        if (string.IsNullOrEmpty(controlFile) || string.IsNullOrEmpty(token))
        {
            Console.Error.WriteLine("fake core: missing control channel environment");
            return 2;
        }

        ScheduleCrash();

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            File.WriteAllText(controlFile, port.ToString(CultureInfo.InvariantCulture));
            var state = new FakeState();
            bool ignoreStop = ReadFlag("XGRID_FAKE_IGNORE_STOP");
            string refuse = Environment.GetEnvironmentVariable("XGRID_FAKE_REFUSE_COMMAND") ?? string.Empty;
            string fakeError = Environment.GetEnvironmentVariable("XGRID_FAKE_ERROR_TEXT")
                ?? "The fake core refused the request.";

            while (true)
            {
                using TcpClient client = listener.AcceptTcpClient();
                using NetworkStream stream = client.GetStream();
                using var reader = new StreamReader(stream, new UTF8Encoding(false));
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.NewLine = "\n";
                writer.AutoFlush = true;

                string? hello = reader.ReadLine();
                if (!string.Equals(hello, "HELLO " + token, StringComparison.Ordinal))
                {
                    writer.WriteLine("ERR -1");
                    continue;
                }

                writer.WriteLine("OK");
                bool exit = false;
                while (!exit && reader.ReadLine() is { } line)
                {
                    writer.WriteLine(Handle(line, state, ignoreStop, refuse, fakeError, out exit));
                }

                if (exit)
                {
                    break;
                }
            }
        }
        finally
        {
            listener.Stop();
        }

        try
        {
            File.Delete(controlFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next launch removes a stale port file.
        }

        return 0;
    }

    private static void ScheduleCrash()
    {
        string? afterText = Environment.GetEnvironmentVariable("XGRID_FAKE_EXIT_AFTER_MS");
        if (string.IsNullOrEmpty(afterText)
            || !int.TryParse(afterText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int afterMs)
            || afterMs <= 0)
        {
            return;
        }

        string? codeText = Environment.GetEnvironmentVariable("XGRID_FAKE_EXIT_CODE");
        int code = 42;
        if (!string.IsNullOrEmpty(codeText)
            && int.TryParse(codeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            code = parsed;
        }

        _ = new Timer(
            _ =>
            {
                Console.Error.WriteLine("fake core crash: scheduled abort");
                Console.Error.Flush();
                Environment.Exit(code);
            },
            null,
            afterMs,
            Timeout.Infinite);
    }

    private static bool ReadFlag(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.Equals(value, "1", StringComparison.Ordinal)
               || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static uint ReadUInt(string name, uint fallback)
    {
        string? text = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hex))
        {
            return hex;
        }

        return uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value)
            ? value
            : fallback;
    }

    private static string JsonString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (c < ' ')
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        return builder.Append('"').ToString();
    }

    private static string Handle(
        string line,
        FakeState state,
        bool ignoreStop,
        string refuse,
        string fakeError,
        out bool exit)
    {
        exit = false;
        if (refuse.Length > 0 && line.StartsWith(refuse, StringComparison.Ordinal))
        {
            state.Error = fakeError;
            return "ERR -2";
        }

        string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return "ERR -2";
        }

        switch (parts[0])
        {
            case "PING":
                return "OK 1";
            case "PAUSE":
            case "STEP":
            case "SCREENSHOT":
            case "STATS_SUBSCRIBE":
                return "OK";
            case "WINDOW":
                Console.Error.WriteLine("fake-core-window: " + line);
                Console.Error.Flush();
                return "OK";
            case "SPEED":
                if (parts.Length >= 2
                    && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int speed)
                    && speed is >= 1 and <= 8)
                {
                    state.Speed = speed;
                    return "OK";
                }

                return "OK " + state.Speed.ToString(CultureInfo.InvariantCulture);
            case "STOP":
            case "QUIT":
                if (!ignoreStop)
                {
                    exit = true;
                }

                return "OK";
            case "EVENTS":
                if (!state.EventSent)
                {
                    var events = new List<string>();
                    if (uint.TryParse(
                        Environment.GetEnvironmentVariable("XGRID_FAKE_EVENT_CODE"),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out uint eventCode))
                    {
                        int eventValue = unchecked((int)ReadUInt(
                            "XGRID_FAKE_EVENT_VALUE",
                            0));
                        string subsystem =
                            Environment.GetEnvironmentVariable("XGRID_FAKE_EVENT_SUBSYSTEM") ?? "disc";
                        string message =
                            Environment.GetEnvironmentVariable("XGRID_FAKE_EVENT_MESSAGE")
                            ?? "The game is waiting for the next disc.";
                        events.Add(
                            "{\"version\":1,\"type\":1,\"level\":0,\"sequence\":1,"
                            + "\"timestampMs\":1,\"value\":"
                            + eventValue.ToString(CultureInfo.InvariantCulture)
                            + ",\"code\":"
                            + eventCode.ToString(CultureInfo.InvariantCulture)
                            + ",\"subsystem\":"
                            + JsonString(subsystem)
                            + ",\"message\":"
                            + JsonString(message)
                            + "}");
                    }

                    if (ReadFlag("XGRID_FAKE_STATS_TICK"))
                    {
                        int sequence = events.Count + 1;
                        events.Add(
                            "{\"version\":1,\"type\":1,\"level\":0,\"sequence\":"
                            + sequence.ToString(CultureInfo.InvariantCulture)
                            + ",\"timestampMs\":100,\"value\":100,\"code\":11,"
                            + "\"subsystem\":\"stats\",\"message\":\"stats tick\"}");
                    }

                    if (events.Count > 0)
                    {
                        state.EventSent = true;
                        return "OK " + Encode("[" + string.Join(",", events) + "]");
                    }
                }

                return "OK " + Encode("[]");
            case "STATS":
                return "OK " + Convert.ToBase64String(FakeState.MakeStats());
            case "DIAGNOSTICS":
                state.Error = "Diagnostics are not implemented by the fake core.";
                return "ERR -2";
            case "AUDIO":
                return HandleAudio(parts, state);
            case "DISPLAY":
                Console.Error.WriteLine("fake-core-display: " + line);
                Console.Error.Flush();
                return "OK";
            case "CONFIG":
                Console.Error.WriteLine("fake-core-config: " + line);
                Console.Error.Flush();
                return "OK";
            case "MEMORY":
                if (parts.Length >= 2 && string.Equals(parts[1], "SIZE", StringComparison.Ordinal))
                {
                    return "OK 67108864";
                }

                if (parts.Length >= 4 && string.Equals(parts[1], "WRITE", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("fake-core-memory: " + line);
                    Console.Error.Flush();
                    return "OK";
                }

                state.Error = "Unknown memory command.";
                return "ERR -2";
            case "SNAPSHOT":
                return HandleSnapshot(parts, state);
            case "DISC":
                return HandleDisc(parts, state);
            case "XMU":
                return HandleXmu(parts, state);
            default:
                state.Error = "Unknown fake core command.";
                return "ERR -2";
        }
    }

    private static string HandleAudio(string[] parts, FakeState state)
    {
        if (parts.Length == 1)
        {
            return "OK " + Encode("sdl");
        }

        switch (parts[1])
        {
            case "BACKEND":
                if (parts.Length != 3)
                {
                    state.Error = "The audio backend name is invalid.";
                    return "ERR -2";
                }

                Console.Error.WriteLine("fake-core-audio: " + string.Join(' ', parts));
                Console.Error.Flush();
                return "OK 1";
            case "DEVICE":
                if (parts.Length < 2)
                {
                    state.Error = "The audio device name is invalid.";
                    return "ERR -2";
                }

                Console.Error.WriteLine("fake-core-audio: " + string.Join(' ', parts));
                Console.Error.Flush();
                return "OK 1";
            case "REOPEN":
                if (parts.Length != 2)
                {
                    state.Error = "Unknown audio command.";
                    return "ERR -2";
                }

                Console.Error.WriteLine("fake-core-audio: AUDIO REOPEN");
                Console.Error.Flush();
                string reopen = Environment.GetEnvironmentVariable("XGRID_FAKE_AUDIO_REOPEN") ?? "0";
                return string.Equals(reopen, "-1", StringComparison.Ordinal) ? "OK -1" : "OK 0";
            case "VOLUME":
                if (parts.Length != 3
                    || !double.TryParse(
                        parts[2],
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out double volume)
                    || !double.IsFinite(volume)
                    || volume < 0.0
                    || volume > 1.0)
                {
                    state.Error = "The audio volume is invalid.";
                    return "ERR -2";
                }

                Console.Error.WriteLine("fake-core-audio: " + string.Join(' ', parts));
                Console.Error.Flush();
                return "OK 1";
            default:
                state.Error = "Unknown audio command.";
                return "ERR -2";
        }
    }

    private static string HandleSnapshot(string[] parts, FakeState state)
    {
        if (parts.Length < 2)
        {
            return "ERR -2";
        }

        switch (parts[1])
        {
            case "REFRESH":
                state.SnapshotStatus = 2;
                state.Error = string.Empty;
                return "OK";
            case "STATUS":
                return "OK " + state.SnapshotStatus.ToString(CultureInfo.InvariantCulture);
            case "ERROR":
                return "OK " + Encode(state.Error);
            case "COUNT":
                return "OK " + state.Names.Count.ToString(CultureInfo.InvariantCulture);
            case "NAME":
            case "SIZE":
                if (parts.Length < 3
                    || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
                    || index < 0
                    || index >= state.Names.Count)
                {
                    state.Error = "The snapshot index is out of range.";
                    return "ERR -2";
                }

                return string.Equals(parts[1], "NAME", StringComparison.Ordinal)
                    ? "OK " + Encode(state.Names[index])
                    : "OK " + state.SnapshotSize.ToString(CultureInfo.InvariantCulture);
            case "SAVE":
                if (parts.Length < 3 || Decode(parts[2]) is not { Length: > 0 } saved)
                {
                    state.Error = "The snapshot name is invalid.";
                    return "ERR -2";
                }

                if (!state.Names.Contains(saved))
                {
                    state.Names.Add(saved);
                }

                state.SnapshotStatus = 2;
                state.Error = string.Empty;
                return "OK";
            case "LOAD":
                if (parts.Length < 3 || Decode(parts[2]) is not { Length: > 0 } loaded || !state.Names.Contains(loaded))
                {
                    state.Error = "The snapshot was not found.";
                    state.SnapshotStatus = 3;
                    return "ERR -2";
                }

                state.SnapshotStatus = 2;
                state.Error = string.Empty;
                return "OK";
            case "DELETE":
                if (parts.Length < 3 || Decode(parts[2]) is not { Length: > 0 } deleted || !state.Names.Remove(deleted))
                {
                    state.Error = "The snapshot was not found.";
                    state.SnapshotStatus = 3;
                    return "ERR -2";
                }

                state.SnapshotStatus = 2;
                state.Error = string.Empty;
                return "OK";
            default:
                state.Error = "Unknown snapshot command.";
                return "ERR -2";
        }
    }

    private static string HandleDisc(string[] parts, FakeState state)
    {
        if (parts.Length < 2)
        {
            return "ERR -2";
        }

        switch (parts[1])
        {
            case "STATUS":
                return "OK " + state.DiscStatus.ToString(CultureInfo.InvariantCulture);
            case "ERROR":
                return "OK " + Encode(state.DiscError);
            case "EJECT":
                state.DiscStatus = 2;
                state.DiscError = string.Empty;
                Console.Error.WriteLine("fake-core-disc-eject:");
                Console.Error.Flush();
                return "OK";
            case "LOAD":
                if (parts.Length < 3 || Decode(parts[2]) is not { Length: > 0 } discPath)
                {
                    state.DiscError = "The disc path is invalid.";
                    return "ERR -2";
                }

                state.DiscStatus = 2;
                state.DiscError = string.Empty;
                Console.Error.WriteLine("fake-core-disc-load: " + discPath);
                Console.Error.Flush();
                return "OK";
            default:
                state.DiscError = "Unknown disc command.";
                return "ERR -2";
        }
    }

    private static string HandleXmu(string[] parts, FakeState state)
    {
        if (parts.Length < 2)
        {
            return "ERR -2";
        }

        switch (parts[1])
        {
            case "STATUS":
                return "OK 2";
            case "ERROR":
                return "OK " + Encode(state.Error);
            case "ATTACH":
                if (parts.Length < 3)
                {
                    return "ERR -2";
                }

                string[] attach = parts[2].Split(':');
                if (attach.Length != 3 || Decode(attach[2]) is not { Length: > 0 } path)
                {
                    state.Error = "The memory-card path is invalid.";
                    return "ERR -2";
                }

                state.MemoryCards[attach[0] + ":" + attach[1]] = path;
                state.Error = string.Empty;
                return "OK";
            case "DETACH":
                if (parts.Length < 3 || !state.MemoryCards.Remove(parts[2]))
                {
                    state.Error = "No memory card is attached there.";
                    return "ERR -2";
                }

                state.Error = string.Empty;
                return "OK";
            case "ATTACHED":
                return parts.Length >= 3 && state.MemoryCards.ContainsKey(parts[2]) ? "OK 1" : "OK 0";
            case "PATH":
                if (parts.Length < 3 || !state.MemoryCards.TryGetValue(parts[2], out string? attached))
                {
                    return "OK " + Encode(string.Empty);
                }

                return "OK " + Encode(attached);
            default:
                state.Error = "Unknown memory-card command.";
                return "ERR -2";
        }
    }

    private static string Encode(string text)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
    }

    private static string? Decode(string text)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(text));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private sealed class FakeState
    {
        public string Error { get; set; } = string.Empty;

        public int DiscStatus { get; set; }

        public string DiscError { get; set; } = string.Empty;

        public bool EventSent { get; set; }

        public int SnapshotStatus { get; set; } = 2;

        public int SnapshotSize { get; } = 1024 * 1024;

        public int Speed { get; set; } = 1;

        public List<string> Names { get; } = [];

        public Dictionary<string, string> MemoryCards { get; } = new(StringComparer.Ordinal);

        public static byte[] MakeStats()
        {
            byte[] payload = new byte[264];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), (uint)payload.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), 11);
            BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(8), 123);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(16), 60);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(20), 16667);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(24), 42);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(28), 64u * 1024u * 1024u);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(32), ReadUInt("XGRID_FAKE_TITLE_ID", 0x4D530004u));
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(36), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(240), 12);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(244), 250);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(248), 600);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(252), 900);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(256), 1000);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(260), 320);
            return payload;
        }
    }
}
