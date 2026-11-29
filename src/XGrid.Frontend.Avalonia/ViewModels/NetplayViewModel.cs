using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services.Netplay;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>The choices returned by the network-play dialog.</summary>
public sealed record NetplayLaunchSetup(
    NetplayRoom Room,
    LobbyTransportMode Mode,
    string LobbyUrl,
    string DisplayName);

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
    private NetplayRoom? _room;
    private bool _completed;

    /// <summary>Initializes the network-play dialog for one game.</summary>
    /// <param name="game">Selected game; both players must use the same title.</param>
    /// <param name="settings">Saved lobby options.</param>
    /// <param name="window">Dialog window, used for the clipboard.</param>
    public NetplayViewModel(GameEntry game, NetplaySettings settings, Window window)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(window);
        _game = game;
        _settings = settings.Clone();
        _window = window;
        ContentId = NetplayContent.ForGame(game);
        _lobbyUrl = _settings.LobbyUrl;
        _displayName = _settings.DisplayName;
        _transportIndex = _settings.Transport switch
        {
            NetplaySettings.TransportDirect => 1,
            NetplaySettings.TransportRelay => 2,
            _ => 0,
        };
    }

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
    private string _lobbyUrl = NetplaySettings.DefaultLobbyUrl;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private int _transportIndex;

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

    /// <summary>Public command: creates a room.</summary>
    [RelayCommand]
    private async Task HostAsync()
    {
        if (HasRoom || IsBusy)
        {
            return;
        }

        if (!TryGetLobbyUri(out Uri? lobbyUri, out string? problem))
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
                        MaxPlayers = LobbyProtocol.PlayerSlots,
                    },
                    CancellationToken.None)
                .ConfigureAwait(true);
            _room = NetplayRoom.FromHost(lobbyUri, response);
            RoomCode = _room.JoinCode;
            HasRoom = true;
            Status = "Share the room code with player 2, then start the game.";
        }
        catch (Exception exception) when (exception is LobbyApiException
                                              or HttpRequestException
                                              or TaskCanceledException
                                              or OperationCanceledException
                                              or FormatException)
        {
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

        if (!TryGetLobbyUri(out Uri? lobbyUri, out string? problem))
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
                    },
                    CancellationToken.None)
                .ConfigureAwait(true);
            _room = NetplayRoom.FromJoin(lobbyUri, response);
            RoomCode = _room.JoinCode;
            HasRoom = true;
            Status = "Joined room " + RoomCode + ". Start the game when ready.";
        }
        catch (Exception exception) when (exception is LobbyApiException
                                              or HttpRequestException
                                              or TaskCanceledException
                                              or OperationCanceledException
                                              or FormatException)
        {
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
        _settings.LobbyUrl = LobbyUrl;
        _settings.DisplayName = DisplayName;
        _settings.Transport = TransportIndex switch
        {
            1 => NetplaySettings.TransportDirect,
            2 => NetplaySettings.TransportRelay,
            _ => NetplaySettings.TransportAuto,
        };
        Completed?.Invoke(
            this,
            new NetplayLaunchSetup(_room, SelectedMode, _settings.LobbyUrl, _settings.DisplayName));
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
        await CloseHostedRoomAsync().ConfigureAwait(true);
        Completed?.Invoke(this, null);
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
        }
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
}
