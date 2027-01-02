using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace XGrid.Core.Xemu;

/// <summary>One response from the separate core's control channel.</summary>
internal readonly record struct ControlResponse(bool Ok, int Status, string Payload, string Problem);

/// <summary>
/// Client for the loopback control channel that the standalone core opens for
/// pause/step, snapshots and disc changes. The core writes its bound port to a
/// session file; this client authenticates with the per-launch token and sends
/// one command per line.
/// </summary>
internal sealed class CoreControlClient : IDisposable
{
    private readonly Lock _gate = new();
    private readonly string _portFile;
    private readonly string _token;
    private TcpClient? _client;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private bool _disposed;

    /// <summary>Creates a client for one core launch.</summary>
    /// <param name="portFile">Session file that receives the bound port.</param>
    /// <param name="token">Per-launch token also passed to the core.</param>
    public CoreControlClient(string portFile, string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portFile);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        _portFile = portFile;
        _token = token;
    }

    /// <summary>Gets the session file the core writes after binding.</summary>
    public string PortFile => _portFile;

    /// <summary>Sends one command and returns its response.</summary>
    /// <param name="command">Command text without the trailing line break.</param>
    public ControlResponse Send(string command)
    {
        lock (_gate)
        {
            /*
             * A session stop disposes the client while the UI tick may still
             * poll recording state. Report the closed channel instead of
             * throwing from a background dispatcher operation.
             */
            if (_disposed)
            {
                return new ControlResponse(
                    false,
                    -1,
                    string.Empty,
                    "The core control channel is closed.");
            }

            if (!EnsureConnectedLocked(out string problem))
            {
                return new ControlResponse(false, -1, string.Empty, problem);
            }

            try
            {
                _writer!.WriteLine(command);
                string? line = ReadLineWithTimeout(_reader!);
                if (line is null)
                {
                    CloseLocked();
                    return new ControlResponse(
                        false,
                        -1,
                        string.Empty,
                        "The core closed the control channel.");
                }

                if (string.Equals(line, "OK", StringComparison.Ordinal))
                {
                    return new ControlResponse(true, 0, string.Empty, string.Empty);
                }

                if (line.StartsWith("OK ", StringComparison.Ordinal))
                {
                    return new ControlResponse(true, 0, line[3..], string.Empty);
                }

                if (line.StartsWith("ERR ", StringComparison.Ordinal))
                {
                    int status = int.TryParse(
                        line.AsSpan(4),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out int parsed)
                        ? parsed
                        : -1;
                    return new ControlResponse(
                        false,
                        status,
                        string.Empty,
                        $"The core refused the control request (status {status}).");
                }

                return new ControlResponse(
                    false,
                    -1,
                    string.Empty,
                    "The core sent an unexpected control response.");
            }
            catch (Exception exception) when (exception is IOException
                                                  or SocketException
                                                  or ObjectDisposedException
                                                  or InvalidOperationException
                                                  or OperationCanceledException)
            {
                CloseLocked();
                return new ControlResponse(
                    false,
                    -1,
                    string.Empty,
                    exception is OperationCanceledException
                        ? "The core control channel did not respond in time."
                        : "The core control channel is unavailable: " + exception.Message);
            }
        }
    }

    /// <summary>Sends a command and parses its integer payload.</summary>
    public bool TryGetInt(string command, out int value, out string problem)
    {
        ControlResponse response = Send(command);
        if (!response.Ok)
        {
            value = 0;
            problem = response.Problem;
            return false;
        }

        if (!int.TryParse(
                response.Payload,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out value))
        {
            problem = "The core sent an invalid integer control response.";
            return false;
        }

        problem = string.Empty;
        return true;
    }

    /// <summary>Sends a command and decodes its base64 string payload.</summary>
    public bool TryGetString(string command, out string value, out string problem)
    {
        ControlResponse response = Send(command);
        if (!response.Ok)
        {
            value = string.Empty;
            problem = response.Problem;
            return false;
        }

        value = Decode(response.Payload);
        problem = string.Empty;
        return true;
    }

    /// <summary>Sends a command and decodes its base64 binary payload.</summary>
    public bool TryGetBytes(string command, out byte[] value, out string problem)
    {
        ControlResponse response = Send(command);
        if (!response.Ok)
        {
            value = [];
            problem = response.Problem;
            return false;
        }

        try
        {
            value = Convert.FromBase64String(response.Payload);
            problem = string.Empty;
            return true;
        }
        catch (FormatException)
        {
            value = [];
            problem = "The core sent an invalid binary control response.";
            return false;
        }
    }

    /// <summary>Reads the events newer than @p after from the core ring.</summary>
    public bool TryGetEvents(uint after, out IReadOnlyList<CoreEvent> events,
                             out string problem)
    {
        events = [];
        if (!TryGetBytes(
                "EVENTS " + after.ToString(CultureInfo.InvariantCulture),
                out byte[] payload,
                out problem))
        {
            return false;
        }

        try
        {
            events = CoreEventJson.Parse(Encoding.UTF8.GetString(payload));
            problem = string.Empty;
            return true;
        }
        catch (JsonException)
        {
            problem = "The core sent an invalid event payload.";
            return false;
        }
    }

    /// <summary>Encodes one string argument for the control protocol.</summary>
    public static string Encode(string text)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>Decodes one base64 string argument from the control protocol.</summary>
    public static string Decode(string payload)
    {
        if (payload.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(payload));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseLocked();
        }
    }

    private bool EnsureConnectedLocked(out string problem)
    {
        if (_client is not null && _reader is not null && _writer is not null)
        {
            problem = string.Empty;
            return true;
        }

        if (!File.Exists(_portFile))
        {
            problem = "The core control channel is not ready yet.";
            return false;
        }

        string text;
        try
        {
            text = File.ReadAllText(_portFile).Trim();
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            problem = "The core control port could not be read: " + exception.Message;
            return false;
        }

        if (!int.TryParse(
                text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int port)
            || port is < 1 or > 65535)
        {
            problem = "The core control port is invalid.";
            return false;
        }

        var client = new TcpClient();
        try
        {
            /*
             * Await the connect with a cancellation token instead of disposing
             * a timed-out Task. The old Wait/Dispose path left the aborted
             * socket operation unobserved, so its SocketException surfaced on
             * the finalizer thread as an AggregateException.
             */
            using var connectTimeout = new CancellationTokenSource(
                TimeSpan.FromMilliseconds(750));
            try
            {
                client.ConnectAsync(IPAddress.Loopback, port, connectTimeout.Token)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
            }
            catch (OperationCanceledException)
            {
                client.Dispose();
                problem = "The core control channel did not accept the connection.";
                return false;
            }

            client.ReceiveTimeout = 2000;
            client.SendTimeout = 2000;
            NetworkStream stream = client.GetStream();
            var reader = new StreamReader(
                stream,
                new UTF8Encoding(false),
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 1024,
                leaveOpen: true);
            var writer = new StreamWriter(
                stream,
                new UTF8Encoding(false),
                bufferSize: 1024,
                leaveOpen: true)
            {
                NewLine = "\n",
                AutoFlush = true,
            };

            writer.WriteLine("HELLO " + _token);
            string? hello = ReadLineWithTimeout(reader);
            if (!string.Equals(hello, "OK", StringComparison.Ordinal))
            {
                reader.Dispose();
                writer.Dispose();
                client.Dispose();
                problem = "The core rejected the control channel token.";
                return false;
            }

            _client = client;
            _reader = reader;
            _writer = writer;
            problem = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or SocketException
                                              or AggregateException
                                              or InvalidOperationException
                                              or OperationCanceledException)
        {
            client.Dispose();
            problem = exception is OperationCanceledException
                ? "The core control channel did not respond in time."
                : "The core control channel could not connect: " + exception.Message;
            return false;
        }
    }

    private static string? ReadLineWithTimeout(StreamReader reader)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        return reader.ReadLineAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
    }

    private void CloseLocked()
    {
        _reader?.Dispose();
        _writer?.Dispose();
        _client?.Dispose();
        _reader = null;
        _writer = null;
        _client = null;
    }
}
