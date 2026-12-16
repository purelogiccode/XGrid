using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>The local state XGrid publishes to Discord Rich Presence.</summary>
/// <param name="Title">Game display title; never a file path.</param>
/// <param name="TitleId">XBE title id, or 0 when unknown.</param>
/// <param name="Paused">True while the console is paused.</param>
/// <param name="StartedUtc">When the current session started.</param>
public sealed record DiscordActivity(string Title, uint TitleId, bool Paused, DateTimeOffset StartedUtc);

/// <summary>
/// Builds the public Discord IPC payloads. Only the title, title id, elapsed
/// time and pause state are sent; paths, settings and guest data never enter
/// the payload.
/// </summary>
public static class DiscordPresencePayload
{
    /// <summary>Discord's maximum detail/state string length.</summary>
    public const int MaxTextLength = 128;

    /// <summary>Builds the SET_ACTIVITY payload for a running session.</summary>
    /// <param name="pid">Shell process id.</param>
    /// <param name="nonce">Request nonce.</param>
    /// <param name="activity">Running activity.</param>
    /// <returns>Compact JSON for the IPC frame body.</returns>
    public static string BuildActivity(int pid, string nonce, DiscordActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);
        var builder = new StringBuilder(256);
        using (var stream = new MemoryStream())
        {
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("cmd", "SET_ACTIVITY");
                writer.WritePropertyName("args");
                writer.WriteStartObject();
                writer.WriteNumber("pid", pid);
                writer.WritePropertyName("activity");
                writer.WriteStartObject();
                writer.WriteString("details", ClampText(activity.Title, "Xbox Dashboard"));
                writer.WriteString("state", BuildState(activity));
                writer.WritePropertyName("timestamps");
                writer.WriteStartObject();
                writer.WriteNumber("start", activity.StartedUtc.ToUnixTimeSeconds());
                writer.WriteEndObject();
                writer.WritePropertyName("assets");
                writer.WriteStartObject();
                writer.WriteString("large_image", "xgrid");
                writer.WriteString("large_text", "XGrid");
                writer.WriteEndObject();
                writer.WriteBoolean("instance", true);
                writer.WriteEndObject();
                writer.WriteEndObject();
                writer.WriteString("nonce", nonce);
                writer.WriteEndObject();
            }

            builder.Append(Encoding.UTF8.GetString(stream.ToArray()));
        }

        return builder.ToString();
    }

    /// <summary>Builds the payload that clears the activity.</summary>
    /// <param name="pid">Shell process id.</param>
    /// <param name="nonce">Request nonce.</param>
    /// <returns>Compact JSON for the IPC frame body.</returns>
    public static string BuildClear(int pid, string nonce)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("cmd", "SET_ACTIVITY");
            writer.WritePropertyName("args");
            writer.WriteStartObject();
            writer.WriteNumber("pid", pid);
            writer.WriteNull("activity");
            writer.WriteEndObject();
            writer.WriteString("nonce", nonce);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Returns true when the value is a numeric Discord application id.</summary>
    /// <param name="clientId">Configured client id.</param>
    /// <returns>True when the id is non-empty decimal digits.</returns>
    internal static bool IsValidClientId(string? clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 20)
        {
            return false;
        }

        foreach (char character in clientId)
        {
            if (character < '0' || character > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Builds the IPC v1 handshake payload.</summary>
    /// <param name="clientId">Discord application id.</param>
    /// <returns>Compact JSON for the IPC frame body.</returns>
    public static string BuildHandshake(string clientId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        if (!IsValidClientId(clientId))
        {
            throw new ArgumentException("The Discord client id must be numeric.", nameof(clientId));
        }

        return "{\"v\":1,\"client_id\":\"" + clientId + "\"}";
    }

    /// <summary>Builds the Discord state line with pause state and title id.</summary>
    /// <param name="activity">Activity to describe.</param>
    /// <returns>The state text.</returns>
    public static string BuildState(DiscordActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        string status = activity.Paused ? "Paused" : "Running";
        string state = activity.TitleId != 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{status} - Title ID {activity.TitleId:X8}")
            : status;
        return ClampText(state, status);
    }

    private static string ClampText(string? value, string fallback)
    {
        string text = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        var builder = new StringBuilder(Math.Min(text.Length, MaxTextLength));
        foreach (char character in text)
        {
            if (!char.IsControl(character))
            {
                _ = builder.Append(character);
            }

            if (builder.Length >= MaxTextLength)
            {
                break;
            }
        }

        return builder.Length == 0 ? fallback : builder.ToString();
    }
}

/// <summary>
/// Optional local Discord Rich Presence client. It speaks the Discord IPC
/// protocol over a named pipe on Windows or a Unix domain socket on Linux and
/// macOS, so it adds no native dependency. All network work runs off the UI
/// thread and every failure is a quiet debug log.
/// </summary>
public sealed class DiscordPresence : IDisposable
{
    private const string ClientIdEnvironmentVariable = "XGRID_DISCORD_CLIENT_ID";
    private const int OpcodeHandshake = 0;
    private const int OpcodeFrame = 1;
    private const int OpcodePing = 3;
    private const int OpcodePong = 4;
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(20);

    private readonly Lock _gate = new();
    private Stream? _stream;
    private int _processId = Environment.ProcessId;
    private string _lastPayload = string.Empty;
    private string _sentPayload = string.Empty;
    private bool _wantActive;
    private bool _pumping;
    private bool _disposed;
    private bool _missingClientIdLogged;
    private long _lastConnectAttempt;

    /// <summary>
    /// Gets the configured numeric Discord application id, or null when
    /// <c>XGRID_DISCORD_CLIENT_ID</c> is missing or not numeric.
    /// </summary>
    public static string? ClientId
    {
        get
        {
            string? configured = Environment.GetEnvironmentVariable(ClientIdEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(configured))
            {
                return null;
            }

            string trimmed = configured.Trim();
            return DiscordPresencePayload.IsValidClientId(trimmed) ? trimmed : null;
        }
    }

    /// <summary>
    /// Updates the desired presence. Call on the UI thread; the actual IPC
    /// connect and write happen on a worker task.
    /// </summary>
    /// <param name="enabled">True when the opt-in setting is on.</param>
    /// <param name="running">True while a console session is active.</param>
    /// <param name="activity">Running activity, or null when no game is active.</param>
    public void Update(bool enabled, bool running, DiscordActivity? activity)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            bool active = enabled && running;
            string payload;
            if (!active)
            {
                payload = _sentPayload.Length > 0
                    ? DiscordPresencePayload.BuildClear(_processId, "xgrid-clear")
                    : string.Empty;
            }
            else
            {
                payload = DiscordPresencePayload.BuildActivity(
                    _processId,
                    "xgrid-activity",
                    activity ?? new DiscordActivity(
                        "Xbox Dashboard",
                        0,
                        false,
                        DateTimeOffset.UtcNow));
            }

            _wantActive = active;
            _lastPayload = payload;
            if (_pumping)
            {
                return;
            }

            if (active)
            {
                if (_stream is not null && string.Equals(_sentPayload, payload, StringComparison.Ordinal))
                {
                    return;
                }

                long now = Environment.TickCount64;
                if (_stream is null && _lastConnectAttempt != 0
                    && now - _lastConnectAttempt < RetryInterval.TotalMilliseconds)
                {
                    return;
                }
            }
            else if (_stream is null && _sentPayload.Length == 0)
            {
                return;
            }

            _pumping = true;
        }

        _ = Task.Run(PumpAsync);
    }

    /// <summary>Clears the activity and closes the local connection.</summary>
    public void Dispose()
    {
        Stream? stream;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _wantActive = false;
            stream = _stream;
            _stream = null;
            _lastPayload = string.Empty;
        }

        if (stream is not null)
        {
            try
            {
                if (_sentPayload.Length > 0)
                {
                    WriteFrame(stream, OpcodeFrame, DiscordPresencePayload.BuildClear(_processId, "xgrid-quit"));
                }
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or ObjectDisposedException
                                                  or SocketException)
            {
                Log.Debug(exception, "Could not clear Discord Rich Presence while closing");
            }
            finally
            {
                stream.Dispose();
            }
        }
    }

    private async Task PumpAsync()
    {
        try
        {
            while (true)
            {
                string payload;
                bool active;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        _pumping = false;
                        return;
                    }

                    payload = _lastPayload;
                    active = _wantActive;
                    if (!active && _stream is null && _sentPayload.Length == 0)
                    {
                        _pumping = false;
                        return;
                    }

                    if (active && _stream is not null
                        && string.Equals(payload, _sentPayload, StringComparison.Ordinal))
                    {
                        _pumping = false;
                        return;
                    }
                }

                if (!active)
                {
                    Stream? closing;
                    lock (_gate)
                    {
                        closing = _stream;
                        _stream = null;
                    }

                    if (closing is not null)
                    {
                        try
                        {
                            if (_sentPayload.Length > 0)
                            {
                                WriteFrame(
                                    closing,
                                    OpcodeFrame,
                                    DiscordPresencePayload.BuildClear(_processId, "xgrid-clear"));
                            }
                        }
                        catch (Exception exception) when (exception is IOException
                                                              or UnauthorizedAccessException
                                                              or ObjectDisposedException
                                                              or SocketException)
                        {
                            Log.Debug(exception, "Could not clear Discord Rich Presence");
                        }
                        finally
                        {
                            closing.Dispose();
                        }
                    }

                    lock (_gate)
                    {
                        _sentPayload = string.Empty;
                        if (!_wantActive)
                        {
                            _pumping = false;
                            return;
                        }
                    }

                    continue;
                }

                Stream? stream;
                lock (_gate)
                {
                    stream = _stream;
                }

                if (stream is null)
                {
                    bool connected = await EnsureConnectedAsync().ConfigureAwait(false);
                    if (!connected)
                    {
                        lock (_gate)
                        {
                            _pumping = false;
                        }

                        return;
                    }

                    lock (_gate)
                    {
                        stream = _stream;
                    }
                }

                if (stream is null || payload.Length == 0)
                {
                    lock (_gate)
                    {
                        _pumping = false;
                    }

                    return;
                }

                try
                {
                    WriteFrame(stream, OpcodeFrame, payload);
                    lock (_gate)
                    {
                        _sentPayload = payload;
                        if (!_wantActive || string.Equals(_lastPayload, payload, StringComparison.Ordinal))
                        {
                            _pumping = false;
                            return;
                        }
                    }
                }
                catch (Exception exception) when (exception is IOException
                                                      or UnauthorizedAccessException
                                                      or ObjectDisposedException
                                                      or SocketException)
                {
                    Log.Debug(exception, "The Discord IPC connection dropped");
                    Disconnect();
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Debug(exception, "Discord Rich Presence update failed");
            Disconnect();
            lock (_gate)
            {
                _pumping = false;
            }
        }
    }

    private async Task<bool> EnsureConnectedAsync()
    {
        Stream? existing;
        lock (_gate)
        {
            existing = _stream;
            if (existing is not null)
            {
                return true;
            }
        }

        string? clientId = ClientId;
        if (clientId is null)
        {
            bool shouldLog;
            lock (_gate)
            {
                shouldLog = !_missingClientIdLogged;
                _missingClientIdLogged = true;
                _lastConnectAttempt = Environment.TickCount64;
            }

            if (shouldLog)
            {
                Log.Warning(
                    "Discord Rich Presence is enabled but {Variable} is not set to a numeric Discord application id; presence is inactive.",
                    ClientIdEnvironmentVariable);
            }

            return false;
        }

        lock (_gate)
        {
            _missingClientIdLogged = false;
            long now = Environment.TickCount64;
            if (now - _lastConnectAttempt < RetryInterval.TotalMilliseconds
                && _lastConnectAttempt != 0)
            {
                return false;
            }

            _lastConnectAttempt = now;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
            Stream? stream = await ConnectAsync(timeout.Token).ConfigureAwait(false);
            if (stream is null)
            {
                return false;
            }

            WriteFrame(stream, OpcodeHandshake, DiscordPresencePayload.BuildHandshake(clientId));
            bool ready = await TryReadReadyAsync(stream, timeout.Token).ConfigureAwait(false);
            if (!ready)
            {
                stream.Dispose();
                return false;
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    stream.Dispose();
                    return false;
                }

                _stream = stream;
                _sentPayload = string.Empty;
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or SocketException
                                              or OperationCanceledException
                                              or TimeoutException)
        {
            Log.Debug(exception, "Discord IPC endpoint is not available");
            return false;
        }
    }

    private static async Task<Stream?> ConnectAsync(CancellationToken cancellationToken)
    {
        for (int index = 0; index < 10; index++)
        {
            string endpoint = "discord-ipc-" + index.ToString(CultureInfo.InvariantCulture);
            if (OperatingSystem.IsWindows())
            {
                var pipe = new NamedPipeClientStream(
                    ".",
                    endpoint,
                    PipeDirection.InOut,
                    PipeOptions.Asynchronous);
                try
                {
                    await pipe.ConnectAsync(250, cancellationToken).ConfigureAwait(false);
                    return pipe;
                }
                catch (Exception exception) when (exception is IOException
                                                      or TimeoutException
                                                      or OperationCanceledException
                                                      or UnauthorizedAccessException)
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                }
            }
            else
            {
                string? directory = ResolveUnixSocketDirectory();
                if (string.IsNullOrWhiteSpace(directory))
                {
                    return null;
                }

                string path = Path.Combine(directory, endpoint);
                if (!File.Exists(path))
                {
                    continue;
                }

                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(
                        new UnixDomainSocketEndPoint(path),
                        cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (Exception exception) when (exception is SocketException
                                                      or OperationCanceledException
                                                      or IOException)
                {
                    socket.Dispose();
                }
            }
        }

        return null;
    }

    private static string? ResolveUnixSocketDirectory()
    {
        foreach (string variable in new[]
                 {
                     "XDG_RUNTIME_DIR",
                     "TMPDIR",
                     "TMP",
                     "TEMP",
                 })
        {
            string? value = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(value) && Directory.Exists(value))
            {
                return value;
            }
        }

        return Directory.Exists("/tmp") ? "/tmp" : null;
    }

    private static async Task<bool> TryReadReadyAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] header = new byte[8];
        int read = 0;
        while (read < header.Length)
        {
            int count = await stream.ReadAsync(
                header.AsMemory(read, header.Length - read),
                cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                return false;
            }

            read += count;
        }

        int opcode = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0, 4));
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4, 4));
        if (length is < 0 or > 65536)
        {
            return false;
        }

        if (length > 0)
        {
            byte[] body = new byte[length];
            read = 0;
            while (read < body.Length)
            {
                int count = await stream.ReadAsync(
                    body.AsMemory(read, body.Length - read),
                    cancellationToken).ConfigureAwait(false);
                if (count == 0)
                {
                    return false;
                }

                read += count;
            }
        }

        return opcode is OpcodeFrame or OpcodeHandshake or OpcodePong || opcode == OpcodePing;
    }

    private static void WriteFrame(Stream stream, int opcode, string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        byte[] header = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0, 4), opcode);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4, 4), body.Length);
        stream.Write(header);
        stream.Write(body);
        stream.Flush();
    }

    private void Disconnect()
    {
        Stream? stream;
        lock (_gate)
        {
            stream = _stream;
            _stream = null;
            _sentPayload = string.Empty;
            _pumping = false;
        }

        stream?.Dispose();
    }
}
