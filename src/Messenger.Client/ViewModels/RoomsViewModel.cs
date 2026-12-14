using System.Collections.ObjectModel;
using Messenger.Client.Mvvm;
using Messenger.Client.Services;
using Messenger.Contracts.Contacts;
using Messenger.Contracts.Rooms;

namespace Messenger.Client.ViewModels;

public sealed class RoomsViewModel : ObservableObject
{
    private readonly IMessengerApiClient _api;
    private readonly SessionStore _sessionStore;
    private RoomItem? _selectedActiveRoom;
    private string _errorMessage = string.Empty;
    private string _statusMessage = string.Empty;
    private bool _isBusy;

    public RoomsViewModel(
        IMessengerApiClient api,
        SessionStore sessionStore)
    {
        _api = api;
        _sessionStore = sessionStore;
        RefreshCommand = new AsyncRelayCommand(
            RefreshAsync,
            HandleUnexpectedError,
            () => !IsBusy && HasToken);
        ConnectCommand = new AsyncRelayCommand(
            () => ChangeConnectionAsync(connect: true),
            HandleUnexpectedError,
            () => !IsBusy
                && HasToken
                && SelectedActiveRoom is { IsCurrentUserConnected: false });
        DisconnectCommand = new AsyncRelayCommand(
            () => ChangeConnectionAsync(connect: false),
            HandleUnexpectedError,
            () => !IsBusy
                && HasToken
                && SelectedActiveRoom is { IsCurrentUserConnected: true });
        CloseRoomCommand = new AsyncRelayCommand(
            CloseRoomAsync,
            HandleUnexpectedError,
            () => !IsBusy && HasToken && SelectedActiveRoom is { CanClose: true });
    }

    public ObservableCollection<RoomItem> ActiveRooms { get; } = [];

    public ObservableCollection<string> PendingRooms { get; } = [];

    public RoomItem? SelectedActiveRoom
    {
        get => _selectedActiveRoom;
        set
        {
            if (SetProperty(ref _selectedActiveRoom, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
                RaiseCommandStates();
            }
        }
    }

    public bool IsNotBusy => !IsBusy;

    public string AccountLabel =>
        _sessionStore.Current is { } session
            ? $"Вы вошли как @{session.User.Login}."
            : string.Empty;

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand ConnectCommand { get; }

    public AsyncRelayCommand DisconnectCommand { get; }

    public AsyncRelayCommand CloseRoomCommand { get; }

    public void RefreshSessionLabel()
    {
        OnPropertyChanged(nameof(AccountLabel));
        RaiseCommandStates();
    }

    public void Clear()
    {
        ActiveRooms.Clear();
        PendingRooms.Clear();
        SelectedActiveRoom = null;
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
        RefreshSessionLabel();
    }

    private bool HasToken => !string.IsNullOrWhiteSpace(_sessionStore.Current?.Token);

    private async Task RefreshAsync()
    {
        ClearMessages();
        string? token = _sessionStore.Current?.Token;
        if (token is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await LoadListsAsync(token);
        }
        catch (ApiException exception)
        {
            if (_sessionStore.Current?.Token == token)
            {
                ErrorMessage = exception.Message;
            }
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = "Операция отменена.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ChangeConnectionAsync(bool connect)
    {
        RoomItem? room = SelectedActiveRoom;
        string? token = _sessionStore.Current?.Token;
        if (room is null || token is null)
        {
            return;
        }

        ClearMessages();
        await ExecuteAndRefreshAsync(
            token,
            async () =>
            {
                if (connect)
                {
                    await _api.ConnectRoomAsync(token, room.RoomId);
                    return "Подключение к комнате подтверждено.";
                }

                await _api.DisconnectRoomAsync(token, room.RoomId);
                return "Вы отключены от комнаты.";
            });
    }

    private async Task CloseRoomAsync()
    {
        RoomItem? room = SelectedActiveRoom;
        string? token = _sessionStore.Current?.Token;
        if (room is null || token is null)
        {
            return;
        }

        ClearMessages();
        await ExecuteAndRefreshAsync(
            token,
            async () =>
            {
                await _api.CloseRoomAsync(token, room.RoomId);
                return "Комната закрыта.";
            });
    }

    private async Task ExecuteAndRefreshAsync(
        string token,
        Func<Task<string>> action)
    {
        IsBusy = true;
        try
        {
            string successMessage = await action();
            if (_sessionStore.Current?.Token != token)
            {
                return;
            }

            ErrorMessage = string.Empty;
            StatusMessage = successMessage;
            try
            {
                await LoadListsAsync(token);
            }
            catch (ApiException exception)
                when (_sessionStore.Current?.Token == token)
            {
                ErrorMessage =
                    $"Операция выполнена, но список не обновлён: {exception.Message}";
            }
        }
        catch (ApiException exception)
        {
            if (_sessionStore.Current?.Token == token)
            {
                ErrorMessage = exception.Message;
            }
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = "Операция отменена.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadListsAsync(string token)
    {
        Task<IReadOnlyList<ContactResponse>> contactsTask =
            _api.GetContactsAsync(token);
        Task<IReadOnlyList<RoomResponse>> activeTask =
            _api.GetActiveRoomsAsync(token);
        Task<IReadOnlyList<RoomResponse>> pendingTask =
            _api.GetPendingRoomsAsync(token);
        await Task.WhenAll(contactsTask, activeTask, pendingTask);
        if (_sessionStore.Current?.Token != token)
        {
            return;
        }

        Guid currentUserId = _sessionStore.Current?.User.UserId ?? Guid.Empty;
        Dictionary<Guid, string> logins = contactsTask.Result.ToDictionary(
            contact => contact.UserId,
            contact => contact.Login);

        RoomItem[] active = activeTask.Result
            .Select(room => ToActiveItem(room, currentUserId, logins))
            .OrderBy(room => room.PeerLogin, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string[] pending = pendingTask.Result
            .Select(room => RoomItem.PendingText(
                room,
                PeerLogin(room, currentUserId, logins)))
            .OrderBy(text => text, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        ActiveRooms.Clear();
        foreach (RoomItem item in active)
        {
            ActiveRooms.Add(item);
        }

        PendingRooms.Clear();
        foreach (string item in pending)
        {
            PendingRooms.Add(item);
        }

        SelectedActiveRoom = null;
    }

    private static RoomItem ToActiveItem(
        RoomResponse room,
        Guid currentUserId,
        IReadOnlyDictionary<Guid, string> logins)
    {
        bool isCreator = room.CreatorId == currentUserId;
        bool connected = isCreator
            ? room.CreatorConnected
            : room.PartnerConnected;
        return new RoomItem(
            room.RoomId,
            PeerLogin(room, currentUserId, logins),
            room.Algorithm,
            room.Mode,
            room.Padding,
            room.CreatorId,
            connected,
            isCreator);
    }

    private static string PeerLogin(
        RoomResponse room,
        Guid currentUserId,
        IReadOnlyDictionary<Guid, string> logins)
    {
        Guid peerId = room.CreatorId == currentUserId
            ? room.PartnerId
            : room.CreatorId;
        return logins.TryGetValue(peerId, out string? login)
            ? login
            : peerId.ToString("N")[..8];
    }

    private void HandleUnexpectedError(Exception _)
    {
        ErrorMessage = "Произошла непредвиденная ошибка. Повторите действие.";
        IsBusy = false;
    }

    private void ClearMessages()
    {
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
    }

    private void RaiseCommandStates()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        ConnectCommand.RaiseCanExecuteChanged();
        DisconnectCommand.RaiseCanExecuteChanged();
        CloseRoomCommand.RaiseCanExecuteChanged();
    }
}
