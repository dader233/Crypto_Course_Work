using System.Collections.ObjectModel;
using Messenger.Client.Mvvm;
using Messenger.Client.Services;
using Messenger.Contracts.Contacts;

namespace Messenger.Client.ViewModels;

public sealed class ContactsViewModel : ObservableObject
{
    private readonly IMessengerApiClient _api;
    private readonly SessionStore _sessionStore;
    private ContactResponse? _selectedContact;
    private ContactRequestResponse? _selectedIncoming;
    private string _newContactLogin = string.Empty;
    private string _errorMessage = string.Empty;
    private string _statusMessage = string.Empty;
    private bool _isBusy;

    public ContactsViewModel(
        IMessengerApiClient api,
        SessionStore sessionStore)
    {
        _api = api;
        _sessionStore = sessionStore;
        RefreshCommand = new AsyncRelayCommand(
            RefreshAsync,
            HandleUnexpectedError,
            () => !IsBusy && HasToken);
        AddContactCommand = new AsyncRelayCommand(
            AddContactAsync,
            HandleUnexpectedError,
            () => !IsBusy && HasToken);
        DeleteContactCommand = new AsyncRelayCommand(
            DeleteContactAsync,
            HandleUnexpectedError,
            () => !IsBusy && HasToken && SelectedContact is not null);
        AcceptRequestCommand = new AsyncRelayCommand(
            AcceptRequestAsync,
            HandleUnexpectedError,
            () => !IsBusy && HasToken && SelectedIncoming is not null);
        RejectRequestCommand = new AsyncRelayCommand(
            RejectRequestAsync,
            HandleUnexpectedError,
            () => !IsBusy && HasToken && SelectedIncoming is not null);
    }

    public ObservableCollection<ContactResponse> Contacts { get; } = [];

    public ObservableCollection<ContactRequestResponse> IncomingRequests { get; } = [];

    public ObservableCollection<ContactRequestResponse> OutgoingRequests { get; } = [];

    public ContactResponse? SelectedContact
    {
        get => _selectedContact;
        set
        {
            if (SetProperty(ref _selectedContact, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public ContactRequestResponse? SelectedIncoming
    {
        get => _selectedIncoming;
        set
        {
            if (SetProperty(ref _selectedIncoming, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public string NewContactLogin
    {
        get => _newContactLogin;
        set => SetProperty(ref _newContactLogin, value);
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

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand AddContactCommand { get; }

    public AsyncRelayCommand DeleteContactCommand { get; }

    public AsyncRelayCommand AcceptRequestCommand { get; }

    public AsyncRelayCommand RejectRequestCommand { get; }

    public void Clear()
    {
        Contacts.Clear();
        IncomingRequests.Clear();
        OutgoingRequests.Clear();
        SelectedContact = null;
        SelectedIncoming = null;
        NewContactLogin = string.Empty;
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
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

    private async Task AddContactAsync()
    {
        ClearMessages();
        if (string.IsNullOrWhiteSpace(NewContactLogin))
        {
            ErrorMessage = "Введите логин пользователя.";
            return;
        }

        string login = NewContactLogin.Trim();
        string? token = _sessionStore.Current?.Token;
        if (token is null)
        {
            return;
        }

        await ExecuteAndRefreshAsync(token, async () =>
        {
            ContactResponse response = await _api.SendContactRequestAsync(token, login);
            NewContactLogin = string.Empty;
            return $"Приглашение отправлено @{response.Login}.";
        });
    }

    private async Task DeleteContactAsync()
    {
        ContactResponse? contact = SelectedContact;
        string? token = _sessionStore.Current?.Token;
        if (contact is null || token is null)
        {
            return;
        }

        ClearMessages();
        await ExecuteAndRefreshAsync(
            token,
            async () =>
            {
                await _api.DeleteContactAsync(token, contact.UserId);
                return "Контакт удалён.";
            });
    }

    private async Task AcceptRequestAsync()
    {
        ContactRequestResponse? request = SelectedIncoming;
        string? token = _sessionStore.Current?.Token;
        if (request is null || token is null)
        {
            return;
        }

        ClearMessages();
        await ExecuteAndRefreshAsync(
            token,
            async () =>
            {
                await _api.AcceptContactRequestAsync(token, request.UserId);
                return "Приглашение принято.";
            });
    }

    private async Task RejectRequestAsync()
    {
        ContactRequestResponse? request = SelectedIncoming;
        string? token = _sessionStore.Current?.Token;
        if (request is null || token is null)
        {
            return;
        }

        ClearMessages();
        await ExecuteAndRefreshAsync(
            token,
            async () =>
            {
                await _api.RejectContactRequestAsync(token, request.UserId);
                return "Приглашение отклонено.";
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
        Task<IReadOnlyList<ContactRequestResponse>> incomingTask =
            _api.GetIncomingContactRequestsAsync(token);
        Task<IReadOnlyList<ContactRequestResponse>> outgoingTask =
            _api.GetOutgoingContactRequestsAsync(token);
        await Task.WhenAll(contactsTask, incomingTask, outgoingTask);
        if (_sessionStore.Current?.Token != token)
        {
            return;
        }

        Replace(
            Contacts,
            contactsTask.Result.OrderBy(
                item => item.Login,
                StringComparer.OrdinalIgnoreCase));
        Replace(
            IncomingRequests,
            incomingTask.Result.OrderBy(
                item => item.Login,
                StringComparer.OrdinalIgnoreCase));
        Replace(
            OutgoingRequests,
            outgoingTask.Result.OrderBy(
                item => item.Login,
                StringComparer.OrdinalIgnoreCase));
        SelectedContact = null;
        SelectedIncoming = null;
    }

    private static void Replace<T>(
        ObservableCollection<T> target,
        IEnumerable<T> items)
    {
        target.Clear();
        foreach (T item in items)
        {
            target.Add(item);
        }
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
        AddContactCommand.RaiseCanExecuteChanged();
        DeleteContactCommand.RaiseCanExecuteChanged();
        AcceptRequestCommand.RaiseCanExecuteChanged();
        RejectRequestCommand.RaiseCanExecuteChanged();
    }
}
