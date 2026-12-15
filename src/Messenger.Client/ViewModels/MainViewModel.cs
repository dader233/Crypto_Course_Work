using System.ComponentModel;
using Messenger.Client.Mvvm;
using Messenger.Client.Services;

namespace Messenger.Client.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly SessionStore _sessionStore;
    private bool _showContacts;

    public MainViewModel(
        IAuthApiClient authApi,
        IMessengerApiClient messengerApi,
        SessionStore sessionStore,
        RoomCryptoService roomCrypto)
    {
        _sessionStore = sessionStore;
        Auth = new AuthViewModel(authApi, sessionStore);
        Contacts = new ContactsViewModel(messengerApi, sessionStore);
        Rooms = new RoomsViewModel(messengerApi, sessionStore, roomCrypto);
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
        if (Auth.IsAuthenticated)
        {
            Rooms.RefreshSessionLabel();
            ScheduleRoomsRefresh();
        }
        else
        {
            Contacts.Clear();
            Rooms.Clear();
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
