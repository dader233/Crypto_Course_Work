using System.ComponentModel;
using Messenger.Client.Mvvm;
using Messenger.Client.Services;

namespace Messenger.Client.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly SessionStore _sessionStore;
    private readonly ClientSessionRuntime? _runtime;
    private bool _showContacts;
    private int _authGeneration;

    public MainViewModel(
        IAuthApiClient authApi,
        IMessengerApiClient messengerApi,
        SessionStore sessionStore,
        RoomCryptoService roomCrypto,
        ClientSessionRuntime? runtime = null)
    {
        _sessionStore = sessionStore;
        _runtime = runtime;
        Auth = new AuthViewModel(authApi, sessionStore);
        Contacts = new ContactsViewModel(messengerApi, sessionStore);
        Rooms = new RoomsViewModel(
            messengerApi,
            sessionStore,
            roomCrypto,
            runtime);
        Auth.PropertyChanged += OnAuthPropertyChanged;
        ShowContactsCommand = new RelayCommand(
            ShowContacts,
            () => Auth.IsAuthenticated);
        ShowRoomsCommand = new RelayCommand(
            ShowRooms,
            () => Auth.IsAuthenticated);
    }

    public AuthViewModel Auth { get; }

    public ContactsViewModel Contacts { get; }

    public RoomsViewModel Rooms { get; }

    public bool IsAuthVisible => !Auth.IsAuthenticated;

    public bool IsRoomsVisible => Auth.IsAuthenticated && !_showContacts;

    public bool IsContactsVisible => Auth.IsAuthenticated && _showContacts;

    public RelayCommand ShowContactsCommand { get; }

    public RelayCommand ShowRoomsCommand { get; }

    private void OnAuthPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(AuthViewModel.IsAuthenticated))
        {
            return;
        }

        _showContacts = false;
        int generation = Interlocked.Increment(ref _authGeneration);
        if (Auth.IsAuthenticated)
        {
            Rooms.RefreshSessionLabel();
            if (_runtime is not null
                && _sessionStore.Current is { } session)
            {
                _ = StartRuntimeAsync(session, generation);
            }

            ScheduleRoomsRefresh();
        }
        else
        {
            Contacts.Clear();
            Rooms.Clear();
            _ = StopRuntimeAsync();
        }

        NotifyPageChanged();
    }

    private void ShowContacts()
    {
        _showContacts = true;
        NotifyPageChanged();
        ScheduleContactsRefresh();
    }

    private void ShowRooms()
    {
        _showContacts = false;
        NotifyPageChanged();
        ScheduleRoomsRefresh();
    }

    private void ScheduleRoomsRefresh()
    {
        string? token = _sessionStore.Current?.Token;
        if (token is null)
        {
            return;
        }

        _ = RefreshRoomsWhenReadyAsync(token);
    }

    private async Task StartRuntimeAsync(
        Messenger.Contracts.Auth.AuthResponse session,
        int generation)
    {
        ClientSessionRuntime? runtime = _runtime;
        if (runtime is null)
        {
            return;
        }

        try
        {
            await runtime.StartAsync(session.User.UserId, session.Token);
        }
        catch (Exception)
        {
            if (generation == _authGeneration)
            {
                Rooms.ReportBackgroundStatus(
                    "Фоновое получение недоступно. История сохранена локально.");
            }
        }
    }

    private async Task StopRuntimeAsync()
    {
        ClientSessionRuntime? runtime = _runtime;
        if (runtime is null)
        {
            return;
        }

        try
        {
            await runtime.StopAsync();
        }
        catch (Exception)
        {
            Rooms.ReportBackgroundStatus(
                "Не удалось штатно остановить фоновое получение.");
        }
    }

    private async Task RefreshRoomsWhenReadyAsync(string token)
    {
        while (true)
        {
            if (_sessionStore.Current?.Token != token)
            {
                return;
            }

            while (Rooms.IsBusy || !Rooms.RefreshCommand.CanExecute(null))
            {
                await Task.Delay(25);
            }

            if (_sessionStore.Current?.Token != token
                || !Auth.IsAuthenticated
                || _showContacts)
            {
                return;
            }

            if (Rooms.RefreshCommand.CanExecute(null))
            {
                Rooms.RefreshCommand.Execute(null);
                return;
            }
        }
    }

    private void ScheduleContactsRefresh()
    {
        string? token = _sessionStore.Current?.Token;
        if (token is null)
        {
            return;
        }

        _ = RefreshContactsWhenReadyAsync(token);
    }

    private async Task RefreshContactsWhenReadyAsync(string token)
    {
        while (true)
        {
            if (_sessionStore.Current?.Token != token)
            {
                return;
            }

            while (Contacts.IsBusy || !Contacts.RefreshCommand.CanExecute(null))
            {
                await Task.Delay(25);
            }

            if (_sessionStore.Current?.Token != token
                || !Auth.IsAuthenticated
                || !_showContacts)
            {
                return;
            }

            if (Contacts.RefreshCommand.CanExecute(null))
            {
                Contacts.RefreshCommand.Execute(null);
                return;
            }
        }
    }

    private void NotifyPageChanged()
    {
        OnPropertyChanged(nameof(IsAuthVisible));
        OnPropertyChanged(nameof(IsRoomsVisible));
        OnPropertyChanged(nameof(IsContactsVisible));
        ShowContactsCommand.RaiseCanExecuteChanged();
        ShowRoomsCommand.RaiseCanExecuteChanged();
    }
}
