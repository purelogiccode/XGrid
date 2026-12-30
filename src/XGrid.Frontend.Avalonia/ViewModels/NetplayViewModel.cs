using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.Services.Netplay;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>The kind of room the dialog is setting up.</summary>
public enum NetplayKind
{
    /// <summary>Xbox System Link over the Ethernet bridge.</summary>
    XboxSystemLink,

    /// <summary>Chihiro cabinet link over the lobby TCP relay.</summary>
    ChihiroCabinetLink,
}

/// <summary>The choices returned by the network-play dialog.</summary>
[SuppressMessage("ReSharper", "NotAccessedPositionalProperty.Global", Justification = "DTO returned by the network-play view model and read by the shell.")]
public sealed record NetplayLaunchSetup(
    NetplayRoom Room,
    LobbyTransportMode Mode,
    string LobbyUrl,
    string DisplayName,
    NetplayKind Kind,
    int RoomSize,
    int LocalPlayers);

/// <summary>
/// Host or join a lobby room for the selected game. The dialog only does the
/// HTTP control plane; the Ethernet bridge starts after the shell accepts the
/// room and launches the core.
/// </summary>
public sealed partial class NetplayViewModel : ObservableObject
{
    private readonly GameEntry _game;
    private readonly NetplaySettings _settings;
    private readonly Window _window;
    private readonly bool _insigniaConfigured;
    private CancellationTokenSource? _signalCancellation;
    private NetplayRoom? _room;
    private LobbySignalClient? _signal;
    private bool _completed;

    /// <summary>Initializes the network-play dialog for one game.</summary>
    /// <param name="game">Selected game; both players must use the same title.</param>
    /// <param name="settings">Saved lobby options.</param>
    /// <param name="window">Dialog window, used for the clipboard.</param>
    /// <param name="kind">System Link or Chihiro cabinet link.</param>
    /// <param name="insigniaConfigured">True when the Insignia profile is selected in settings.</param>
    public NetplayViewModel(
        GameEntry game,
        NetplaySettings settings,
        Window window,
        NetplayKind kind = NetplayKind.XboxSystemLink,
        bool insigniaConfigured = false)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(window);
        _game = game;
        _settings = settings.Clone();
        _window = window;
        _insigniaConfigured = insigniaConfigured;
        Kind = kind;
        ContentId = NetplayContent.ForGame(game);
        _lobbyUrl = _settings.LobbyUrl;
        _displayName = _settings.DisplayName;
        _transportIndex = _settings.Transport switch
        {
            NetplaySettings.TransportDirect => 1,
            NetplaySettings.TransportRelay => 2,
            _ => 0,
        };
        _roomSizeIndex = Math.Clamp(_settings.RoomSize, 2, LobbyProtocol.MaximumPlayerSlots) - 2;
        _localPlayersIndex = Math.Clamp(
            _settings.LocalPlayers,
            LobbyProtocol.MinimumLocalPlayers,
            LobbyProtocol.MaximumLocalPlayers) - 1;
    }

    /// <summary>Gets the dialog kind.</summary>
    public NetplayKind Kind { get; }

    /// <summary>Gets a value indicating whether this is a Chihiro cabinet link.</summary>
    public bool IsChihiro => Kind == NetplayKind.ChihiroCabinetLink;

    /// <summary>Gets the window and header title.</summary>
    public string DialogTitle => IsChihiro ? "Chihiro Cabinet Link" : "Network Play";

    /// <summary>Gets the dialog description.</summary>
    public string Description => IsChihiro
        ? "Link two Chihiro cabinets over the internet. Both players need the same netboot image and the Chihiro firmware configured."
        : "Play an Xbox System Link title over the internet with up to four consoles. Every console needs the same game and its Xbox dashboard network setting on Automatic.";

    /// <summary>Gets the host help text.</summary>
    public string HostHint => IsChihiro
        ? "Create a room, share the six-character code with cabinet 2, then start the link."
        : "Create a room, choose 2 to 4 consoles and share the six-character code, then start the game.";

    /// <summary>Gets the join help text.</summary>
    public string JoinHint => IsChihiro
        ? "Enter the room code from cabinet 1. The same netboot image must already be selected here."
        : "Enter the room code from the host. The game must already be selected here.";

    /// <summary>Gets the start button label.</summary>
    public string StartLabel => IsChihiro ? "Start cabinet link" : "Start network game";

    /// <summary>Gets the peer-selection hint under the room code.</summary>
    public string PeerHint => IsChihiro
        ? "Cabinet 2 must select the same netboot image before joining."
        : "Other consoles in the room must select the same game before joining.";

    /// <summary>Gets the lobby settings section title.</summary>
    public string LobbySectionTitle => IsChihiro ? "Lobby" : "Lobby and transport";

    /// <summary>Gets the footer hint.</summary>
    public string FooterHint => IsChihiro
        ? "The room is closed when you stop the cabinet link."
        : "The room is closed when you stop the game.";

    /// <summary>Gets the note shown under the room controls.</summary>
    public string NoteText => IsChihiro
        ? "Online cabinet link supports two cabinets and uses the lobby's TCP relay. The cabinet link is independent of the Xbox System Link DHCP bridge."
        : "System Link supports up to four consoles; the bridge gives each console its own address from 10.77.0.100 to 10.77.0.103. Set the Xbox dashboard to Automatic. Xbox Live is not part of this mode.";

    /// <summary>Gets a value indicating whether the UDP transport choice applies.</summary>
    public bool ShowTransport => !IsChihiro;

    /// <summary>Gets a value indicating whether the console-room options apply.</summary>
    public bool ShowConsoleOptions => !IsChihiro;

    /// <summary>Gets a value indicating whether the host room-size choice applies.</summary>
    public bool ShowRoomSize => !IsChihiro;

    /// <summary>Gets the room-size choices for a System Link host.</summary>
    public IReadOnlyList<string> RoomSizeOptions { get; } =
    [
        "2 consoles",
        "3 consoles",
        "4 consoles",
    ];

    /// <summary>Gets the local-player-count choices for one console.</summary>
    public IReadOnlyList<string> LocalPlayerOptions { get; } =
    [
        "1 player",
        "2 players",
        "3 players",
        "4 players",
    ];

    /// <summary>Gets the room-size label.</summary>
    public string RoomSizeLabel => IsChihiro ? string.Empty : "Consoles in room";

    /// <summary>Gets the local-player-count label.</summary>
    public string LocalPlayersLabel => IsChihiro ? string.Empty : "Players on this console";

    /// <summary>Gets the room-size tooltip.</summary>
    public string RoomSizeTooltip => IsChihiro
        ? string.Empty
        : "Choose how many Xbox consoles share this System Link room, from two to four.";

    /// <summary>Gets the local-player-count tooltip.</summary>
    public string LocalPlayersTooltip => IsChihiro
        ? string.Empty
        : "Choose how many local players this console contributes, from one to four.";

    /// <summary>Gets the room-slots heading.</summary>
    public string RoomSlotsTitle => IsChihiro ? "Cabinet slots" : "Room slots";

    /// <summary>Gets the ready-button label.</summary>
    public string ReadyActionText => IsReady ? "Mark not ready" : "Mark ready";

    /// <summary>Gets the ready-button tooltip.</summary>
    public string ReadyTooltip => IsReady
        ? "Tell the other consoles this console is no longer ready."
        : "Show the other consoles whether this console is ready to start.";

    /// <summary>Gets the warning shown when a Live title is launched through System Link.</summary>
    public string InsigniaWarning
    {
        get
        {
            if (IsChihiro || !InsigniaCatalog.IsSupported(_game.TitleId, _game.Title))
            {
                return string.Empty;
            }

            return _insigniaConfigured
                ? "System Link uses the local LAN bridge and does not apply your Xbox Live (Insignia) profile. "
                  + "Stop the game and launch it normally with the Insignia profile to play Xbox Live."
                : "This title supports Xbox Live (Insignia), but this room is System Link over the local LAN bridge. "
                  + "Select Xbox Live (Insignia) under Settings > Network for a normal launch.";
        }
    }

    /// <summary>Gets a value indicating whether the Insignia/System Link warning is shown.</summary>
    public bool HasInsigniaWarning => InsigniaWarning.Length > 0;

    /// <summary>Raised when the dialog has a room to start, or when it is cancelled.</summary>
    public event EventHandler<NetplayLaunchSetup?>? Completed;

    /// <summary>Gets the selected game title.</summary>
    public string GameTitle => _game.Title;

    /// <summary>Gets the game format label.</summary>
    public string GameFormat => _game.FormatText;

    /// <summary>Gets the lobby content id for the game.</summary>
    public string ContentId { get; }

    /// <summary>Gets a readable content label.</summary>
    public string ContentLabel => NetplayContent.Describe(ContentId);

    /// <summary>Gets the transport choices shown in the dialog.</summary>
    public IReadOnlyList<string> TransportOptions { get; } =
    [
        "Auto - direct first, relay fallback",
        "Direct only",
        "Relay only",
    ];

    [ObservableProperty]
    private string _lobbyUrl;

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private int _transportIndex;

    [ObservableProperty]
    private int _roomSizeIndex;

    [ObservableProperty]
    private int _localPlayersIndex;

    [ObservableProperty]
    private string _roomSlotsText = string.Empty;

    [ObservableProperty]
    private bool _isReady;

    [ObservableProperty]
    private string _joinCode = string.Empty;

    [ObservableProperty]
    private string _status = "Choose Host or Join.";

    [ObservableProperty]
    private string _problem = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _hasRoom;

    [ObservableProperty]
    private string _roomCode = string.Empty;

    /// <summary>Gets a value indicating whether the dialog is not waiting for the lobby.</summary>
    public bool IsNotBusy => !IsBusy;

    /// <summary>Gets a value indicating whether a problem should be shown.</summary>
    public bool HasProblem => Problem.Length > 0;

    /// <summary>Gets the selected transport mode.</summary>
    private LobbyTransportMode SelectedMode => TransportIndex switch
    {
        1 => LobbyTransportMode.Direct,
        2 => LobbyTransportMode.Relay,
        _ => LobbyTransportMode.Auto,
    };

    private int SelectedRoomSize => IsChihiro
        ? LobbyProtocol.MinimumPlayerSlots
        : Math.Clamp(RoomSizeIndex + 2, LobbyProtocol.MinimumPlayerSlots, LobbyProtocol.MaximumPlayerSlots);

    private int SelectedLocalPlayers => IsChihiro
        ? LobbyProtocol.MinimumLocalPlayers
        : Math.Clamp(
            LocalPlayersIndex + 1,
            LobbyProtocol.MinimumLocalPlayers,
            LobbyProtocol.MaximumLocalPlayers);

    /// <summary>Public command: creates a room.</summary>
    [RelayCommand]
    private async Task HostAsync()
    {
        if (HasRoom || IsBusy)
        {
            return;
        }

        if (!TryGetLobbyUri(out Uri lobbyUri, out string? problem))
        {
            SetProblem(problem);
            return;
        }

        IsBusy = true;
        ClearProblem();
        Status = "Creating a room...";
        try
        {
            using var client = new LobbyApiClient(lobbyUri);
            CreateRoomResponse response = await client
                .CreateRoomAsync(
                    new CreateRoomRequest
                    {
                        Emulator = LobbyProtocol.Emulator,
                        ProtocolVersion = LobbyProtocol.Version,
                        ContentId = ContentId,
                        DisplayName = DisplayName.Trim(),
                        MaxPlayers = SelectedRoomSize,
                        LocalPlayers = SelectedLocalPlayers,
                    },
                    CancellationToken.None)
                .ConfigureAwait(true);
            _room = NetplayRoom.FromHost(lobbyUri, response);
            RoomCode = _room.JoinCode;
            HasRoom = true;
            BeginRoom(_room);
            Status = IsChihiro
                ? "Share the room code with cabinet 2, then start the link."
                : "Share the room code with the other consoles, then start the game.";
        }
        catch (Exception exception) when (exception is LobbyApiException
                                              or HttpRequestException
                                              or TaskCanceledException
                                              or OperationCanceledException
                                              or FormatException)
        {
            Log.Warning(exception, "The network-play room could not be created");
            SetProblem("Could not create the room: " + exception.Message);
            Status = "Room creation failed.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Public command: joins a room by code.</summary>
    [RelayCommand]
    private async Task JoinAsync()
    {
        if (HasRoom || IsBusy)
        {
            return;
        }

        string code = JoinCode.Trim().ToUpperInvariant();
        if (code.Length != 6)
        {
            SetProblem("Enter the six-character room code.");
            return;
        }

        if (!TryGetLobbyUri(out Uri lobbyUri, out string? problem))
        {
            SetProblem(problem);
            return;
        }

        IsBusy = true;
        ClearProblem();
        Status = "Joining the room...";
        try
        {
            using var client = new LobbyApiClient(lobbyUri);
            RoomStatus room = await client
                .GetRoomAsync(code, CancellationToken.None)
                .ConfigureAwait(true);
            if (room.Closed)
            {
                SetProblem("That room is already closed.");
                Status = "Room closed.";
                return;
            }

            LobbyProtocol.EnsureCompatible(room);

            if (!NetplayContent.Matches(_game, room.ContentId))
            {
                SetProblem(
                    "That room is for " + NetplayContent.Describe(room.ContentId)
                    + ". Select the same game before joining.");
                Status = "The room uses a different game.";
                return;
            }

            JoinRoomResponse response = await client
                .JoinRoomAsync(
                    code,
                    new JoinRoomRequest
                    {
                        Emulator = LobbyProtocol.Emulator,
                        ProtocolVersion = LobbyProtocol.Version,
                        ContentId = ContentId,
                        DisplayName = DisplayName.Trim(),
                        LocalPlayers = SelectedLocalPlayers,
                    },
                    CancellationToken.None)
                .ConfigureAwait(true);
            _room = NetplayRoom.FromJoin(lobbyUri, response);
            RoomCode = _room.JoinCode;
            HasRoom = true;
            BeginRoom(_room);
            Status = IsChihiro
                ? "Joined room " + RoomCode + ". Start the cabinet link when ready."
                : "Joined room " + RoomCode + ". Start the game when ready.";
        }
        catch (Exception exception) when (exception is LobbyApiException
                                              or HttpRequestException
                                              or TaskCanceledException
                                              or OperationCanceledException
                                              or FormatException)
        {
            Log.Warning(exception, "The network-play room could not be joined");
            SetProblem("Could not join the room: " + exception.Message);
            Status = "Join failed.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Public command: returns the room to the shell and starts the game.</summary>
    [RelayCommand]
    private void StartGame()
    {
        if (_room is null || _completed)
        {
            return;
        }

        _completed = true;
        StopSignaling();
        _settings.LobbyUrl = LobbyUrl;
        _settings.DisplayName = DisplayName;
        _settings.Transport = TransportIndex switch
        {
            1 => NetplaySettings.TransportDirect,
            2 => NetplaySettings.TransportRelay,
            _ => NetplaySettings.TransportAuto,
        };
        if (!IsChihiro)
        {
            _settings.RoomSize = SelectedRoomSize;
            _settings.LocalPlayers = SelectedLocalPlayers;
        }

        Completed?.Invoke(
            this,
            new NetplayLaunchSetup(
                _room,
                SelectedMode,
                _settings.LobbyUrl,
                _settings.DisplayName,
                Kind,
                _settings.RoomSize,
                _settings.LocalPlayers));
    }

    /// <summary>Public command: closes the room if this dialog created one.</summary>
    [RelayCommand]
    private async Task CancelAsync()
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        StopSignaling();
        await CloseHostedRoomAsync().ConfigureAwait(true);
        Completed?.Invoke(this, null);
    }

    /// <summary>Public command: toggles this console's ready state.</summary>
    [RelayCommand]
    private async Task ToggleReadyAsync()
    {
        if (_room is null || !HasRoom)
        {
            return;
        }

        bool next = !IsReady;
        IsReady = next;
        LobbySignalClient? signal = _signal;
        if (signal is null)
        {
            return;
        }

        try
        {
            CancellationToken token = _signalCancellation?.Token ?? CancellationToken.None;
            await signal.SendReadyAsync(next, token).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is OperationCanceledException
                                              or WebSocketException
                                              or IOException
                                              or ObjectDisposedException)
        {
            Log.Debug(exception, "The ready state could not be reported to the lobby");
        }
    }

    /// <summary>Public command: copies the room code to the clipboard.</summary>
    [RelayCommand]
    private async Task CopyCodeAsync()
    {
        if (RoomCode.Length == 0)
        {
            return;
        }

        if (TopLevel.GetTopLevel(_window)?.Clipboard is { } clipboard)
        {
            await clipboard.SetValueAsync(DataFormat.Text, RoomCode).ConfigureAwait(true);
            Status = "Room code copied.";
        }
    }

    /// <summary>Closes a hosted room when the dialog is dismissed with the title bar.</summary>
    public void CancelForClose()
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        StopSignaling();
        _ = CloseHostedRoomAsync();
    }

    private async Task CloseHostedRoomAsync()
    {
        NetplayRoom? room = _room;
        if (room is null || !room.IsHost || string.IsNullOrWhiteSpace(room.HostToken))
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
            // The lobby expires the room on its own if this best-effort close fails.
            Log.Debug(exception, "The network-play room could not be closed");
        }
    }

    private void BeginRoom(NetplayRoom room)
    {
        StopSignaling();
        IsReady = false;
        ApplyRoomStatus(BuildInitialRoomStatus(room));
        var signal = new LobbySignalClient(
            room,
            OnSignalSnapshot,
            static message => Log.Debug("{Message}", message));
        _signal = signal;
        var cancellation = new CancellationTokenSource();
        _signalCancellation = cancellation;
        _ = ConnectSignalingAsync(signal, cancellation.Token);
    }

    private async Task ConnectSignalingAsync(LobbySignalClient signal, CancellationToken cancellationToken)
    {
        try
        {
            await signal.ConnectAsync(cancellationToken).ConfigureAwait(true);
            if (_completed || !ReferenceEquals(_signal, signal))
            {
                return;
            }

            await signal.SendTransportAsync(SelectedMode, cancellationToken).ConfigureAwait(true);
            if (IsReady)
            {
                await signal.SendReadyAsync(true, cancellationToken).ConfigureAwait(true);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException
                                              or WebSocketException
                                              or IOException
                                              or InvalidOperationException
                                              or ObjectDisposedException)
        {
            Log.Debug(exception, "The lobby room signaling connection failed");
            if (!_completed && ReferenceEquals(_signal, signal))
            {
                Status = "Room status is unavailable; the room itself is still usable.";
            }
        }
    }

    private void OnSignalSnapshot(RoomStatus status)
    {
        Dispatcher.UIThread.Post(
            () =>
            {
                if (_completed || _room is null)
                {
                    return;
                }

                if (!string.Equals(status.JoinCode, _room.JoinCode, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                ApplyRoomStatus(status);
            });
    }

    private void ApplyRoomStatus(RoomStatus status)
    {
        int maxPlayers = LobbyProtocol.NormalizePlayerSlots(status.MaxPlayers);
        var statuses = new RoomPlayerStatus?[LobbyProtocol.PlayerSlots];
        foreach (RoomPlayerStatus? player in status.Players ?? [])
        {
            if (player is not null && player.Slot >= 0 && player.Slot < statuses.Length)
            {
                statuses[player.Slot] = player;
            }
        }

        var lines = new List<string>(maxPlayers);
        for (int slot = 0; slot < maxPlayers; slot++)
        {
            RoomPlayerStatus? player = statuses[slot];
            bool isHostSlot = slot == 0;
            if (player is null || !player.Connected)
            {
                lines.Add("Slot " + (slot + 1).ToString(CultureInfo.InvariantCulture) + ": open");
                continue;
            }

            string name = string.IsNullOrWhiteSpace(player.DisplayName)
                ? isHostSlot ? "Host" : "Console " + (slot + 1).ToString(CultureInfo.InvariantCulture)
                : player.DisplayName!;
            string role = isHostSlot
                ? " (host)"
                : string.Empty;
            int localPlayers = Math.Clamp(
                player.LocalPlayers,
                LobbyProtocol.MinimumLocalPlayers,
                LobbyProtocol.MaximumLocalPlayers);
            string playersLabel = localPlayers == 1
                ? "1 player"
                : localPlayers.ToString(CultureInfo.InvariantCulture) + " players";
            string ready = player.Ready ? "ready" : "not ready";
            string transport = string.IsNullOrWhiteSpace(player.Transport) ? "auto" : player.Transport!;
            lines.Add(
                "Slot " + (slot + 1).ToString(CultureInfo.InvariantCulture) + role + ": " + name
                + " - " + playersLabel + " - " + ready + " - " + transport);
        }

        RoomSlotsText = string.Join(Environment.NewLine, lines);
    }

    private RoomStatus BuildInitialRoomStatus(NetplayRoom room)
    {
        int maxPlayers = LobbyProtocol.NormalizePlayerSlots(room.MaxPlayers);
        var players = new RoomPlayerStatus[maxPlayers];
        string transport = SelectedMode switch
        {
            LobbyTransportMode.Direct => "direct",
            LobbyTransportMode.Relay => "relay",
            _ => "auto",
        };
        for (int slot = 0; slot < maxPlayers; slot++)
        {
            bool local = (room.IsHost && slot == 0) || (!room.IsHost && slot == room.Slot);
            players[slot] = new RoomPlayerStatus(
                slot,
                local ? DisplayName.Trim() : null,
                local,
                local && IsReady,
                local ? transport : "auto",
                local ? SelectedLocalPlayers : 0);
        }

        return new RoomStatus
        {
            UdpRoomId = room.RoomId.ToString("x16", CultureInfo.InvariantCulture),
            JoinCode = room.JoinCode,
            Emulator = LobbyProtocol.Emulator,
            ProtocolVersion = LobbyProtocol.Version,
            ContentId = room.ContentId,
            ContentHash = room.ContentHash,
            MaxPlayers = maxPlayers,
            Players = players,
        };
    }

    private void StopSignaling()
    {
        CancellationTokenSource? cancellation = _signalCancellation;
        _signalCancellation = null;
        cancellation?.Cancel();
        LobbySignalClient? signal = _signal;
        _signal = null;
        signal?.Dispose();
    }

    private bool TryGetLobbyUri(out Uri lobbyUri, out string? problem)
    {
        lobbyUri = new Uri(NetplaySettings.DefaultLobbyUrl);
        problem = null;
        string text = LobbyUrl.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? parsed)
            || (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal)
                && !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)))
        {
            problem = "The lobby address must be an absolute http or https URL.";
            return false;
        }

        lobbyUri = parsed;
        return true;
    }

    private void SetProblem(string? message)
    {
        Problem = message ?? "The network-play request failed.";
    }

    private void ClearProblem()
    {
        Problem = string.Empty;
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnProblemChanged(string value)
    {
        OnPropertyChanged(nameof(HasProblem));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotBusy));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnJoinCodeChanged(string value)
    {
        ClearProblem();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnLobbyUrlChanged(string value)
    {
        ClearProblem();
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsReadyChanged(bool value)
    {
        OnPropertyChanged(nameof(ReadyActionText));
    }
}
