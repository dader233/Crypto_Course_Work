using System.Collections.ObjectModel;
using System.Data.Common;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using Messenger.Client.LocalStorage;
using Messenger.Client.Mvvm;
using Messenger.Client.Services;
using Messenger.Contracts.Contacts;
using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;

namespace Messenger.Client.ViewModels;

public sealed class RoomsViewModel : ObservableObject
{
    private readonly IMessengerApiClient _api;
    private readonly RoomCryptoService _crypto;
    private readonly FileTransferService _fileTransfer;
    private readonly Func<string?> _pickFile;
    private readonly SessionStore _sessionStore;
    private readonly ClientSessionRuntime? _runtime;
    private readonly SynchronizationContext? _uiContext;
    private RoomItem? _selectedActiveRoom;
    private LocalMessageItem? _selectedMessage;
    private PendingRoomItem? _selectedPendingRoom;
    private ContactResponse? _selectedPartner;
    private RoomAlgorithm _selectedAlgorithm = RoomAlgorithm.Rc5;
    private RoomCipherMode _selectedMode = RoomCipherMode.Cbc;
    private RoomPadding _selectedPadding = RoomPadding.Pkcs7;
    private int _selectedKeySize = 16;
    private int _selectedRounds = 12;
    private string _messageText = string.Empty;
    private string _errorMessage = string.Empty;
    private string _statusMessage = string.Empty;
    private bool _isBusy;
    private bool _isFileTransferActive;
    private int _fileProgressValue;
    private int _fileProgressMaximum = 1;
    private string _fileTransferStatus = string.Empty;
    private string _backgroundDeliveryStatus = string.Empty;
    private CancellationTokenSource? _fileCancellation;
    private int _fileTransferGeneration;
    private int _activeFileTransferGeneration;
    private int _historyLoadGeneration;
    private PendingTextMessage? _pendingTextMessage;

    public RoomsViewModel(
        IMessengerApiClient api,
        SessionStore sessionStore,
        RoomCryptoService crypto,
        ClientSessionRuntime? runtime = null,
        Func<string?>? pickFile = null)
    {
        _api = api;
        _sessionStore = sessionStore;
        _crypto = crypto;
        _runtime = runtime;
        _uiContext = SynchronizationContext.Current;
        _fileTransfer = new FileTransferService(api, crypto);
        _pickFile = pickFile ?? PickFileWithDialog;
        RefreshCommand = new AsyncRelayCommand(
            RefreshAsync,
            HandleUnexpectedError,
            () => !IsBusy && HasToken);
        CreateRoomCommand = new AsyncRelayCommand(
            CreateRoomAsync,
            HandleUnexpectedError,
            () => !IsBusy && HasToken && SelectedPartner is not null);
        JoinRoomCommand = new AsyncRelayCommand(
            JoinRoomAsync,
            HandleUnexpectedError,
            () => !IsBusy && HasToken && SelectedPendingRoom is not null);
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
        SendTextCommand = new AsyncRelayCommand(
            SendTextAsync,
            HandleUnexpectedError,
            () => !IsBusy
                && HasToken
                && SelectedActiveRoom is { IsCurrentUserConnected: true }
                && !string.IsNullOrWhiteSpace(MessageText));
        AttachFileCommand = new AsyncRelayCommand(
            AttachFileAsync,
            HandleUnexpectedError,
            () => !IsBusy
                && HasToken
                && SelectedActiveRoom is { IsCurrentUserConnected: true });
        CancelFileCommand = new RelayCommand(
            CancelFile,
            () => IsFileTransferActive);
        SaveSelectedFileCommand = new AsyncRelayCommand(
            SaveSelectedFileAsync,
            HandleUnexpectedError,
            () => SelectedMessage?.CanSave == true);
        if (_runtime is not null)
        {
            _runtime.MessageStored += OnRuntimeMessageStored;
            _runtime.FileProgress += OnRuntimeFileProgress;
            _runtime.StatusChanged += OnRuntimeStatusChanged;
        }
    }

    public ObservableCollection<ContactResponse> AcceptedContacts { get; } = [];

    public ObservableCollection<RoomItem> ActiveRooms { get; } = [];

    public ObservableCollection<PendingRoomItem> PendingRooms { get; } = [];

    public ObservableCollection<LocalMessageItem> SelectedRoomMessages { get; } = [];

    public IReadOnlyList<RoomParameterOption<RoomAlgorithm>> Algorithms { get; } =
    [
        new(RoomAlgorithm.Rc5, "RC5"),
        new(RoomAlgorithm.Magenta, "MAGENTA")
    ];

    public IReadOnlyList<RoomParameterOption<RoomCipherMode>> Modes { get; } =
    [
        new(RoomCipherMode.Ecb, "ECB"),
        new(RoomCipherMode.Cbc, "CBC"),
        new(RoomCipherMode.Pcbc, "PCBC"),
        new(RoomCipherMode.Cfb, "CFB"),
        new(RoomCipherMode.Ofb, "OFB"),
        new(RoomCipherMode.Ctr, "CTR"),
        new(RoomCipherMode.RandomDelta, "Random Delta")
    ];

    public IReadOnlyList<RoomParameterOption<RoomPadding>> Paddings { get; } =
    [
        new(RoomPadding.Zeros, "Zeros"),
        new(RoomPadding.AnsiX923, "ANSI X.923"),
        new(RoomPadding.Pkcs7, "PKCS7"),
        new(RoomPadding.Iso10126, "ISO 10126")
    ];

    public IReadOnlyList<RoomParameterOption<int>> KeySizes { get; } =
    [
        new(16, "16 Б"),
        new(24, "24 Б"),
        new(32, "32 Б")
    ];

    public IReadOnlyList<RoomParameterOption<int>> RoundOptions { get; } =
        Enumerable.Range(1, 255)
            .Select(value => new RoomParameterOption<int>(value, value.ToString()))
            .ToArray();

    public ContactResponse? SelectedPartner
    {
        get => _selectedPartner;
        set
        {
            if (SetProperty(ref _selectedPartner, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public RoomAlgorithm SelectedAlgorithm
    {
        get => _selectedAlgorithm;
        set
        {
            if (SetProperty(ref _selectedAlgorithm, value))
            {
                OnPropertyChanged(nameof(IsRc5Selected));
                OnPropertyChanged(nameof(CanEditRounds));
            }
        }
    }

    public bool IsRc5Selected => SelectedAlgorithm == RoomAlgorithm.Rc5;

    public bool CanEditRounds => IsRc5Selected && IsNotBusy;

    public RoomCipherMode SelectedMode
    {
        get => _selectedMode;
        set => SetProperty(ref _selectedMode, value);
    }

    public RoomPadding SelectedPadding
    {
        get => _selectedPadding;
        set => SetProperty(ref _selectedPadding, value);
    }

    public int SelectedKeySize
    {
        get => _selectedKeySize;
        set => SetProperty(ref _selectedKeySize, value);
    }

    public int SelectedRounds
    {
        get => _selectedRounds;
        set => SetProperty(ref _selectedRounds, value);
    }

    public PendingRoomItem? SelectedPendingRoom
    {
        get => _selectedPendingRoom;
        set
        {
            if (SetProperty(ref _selectedPendingRoom, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public RoomItem? SelectedActiveRoom
    {
        get => _selectedActiveRoom;
        set
        {
            if (SetProperty(ref _selectedActiveRoom, value))
            {
                RaiseCommandStates();
                QueueHistoryReload();
            }
        }
    }

    public LocalMessageItem? SelectedMessage
    {
        get => _selectedMessage;
        set
        {
            if (SetProperty(ref _selectedMessage, value))
            {
                SaveSelectedFileCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string MessageText
    {
        get => _messageText;
        set
        {
            if (SetProperty(ref _messageText, value))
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

    public string BackgroundDeliveryStatus
    {
        get => _backgroundDeliveryStatus;
        private set => SetProperty(ref _backgroundDeliveryStatus, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
                OnPropertyChanged(nameof(CanEditRounds));
                RaiseCommandStates();
            }
        }
    }

    public bool IsNotBusy => !IsBusy;

    public bool IsFileTransferActive
    {
        get => _isFileTransferActive;
        private set
        {
            if (SetProperty(ref _isFileTransferActive, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public int FileProgressValue
    {
        get => _fileProgressValue;
        private set => SetProperty(ref _fileProgressValue, value);
    }

    public int FileProgressMaximum
    {
        get => _fileProgressMaximum;
        private set => SetProperty(ref _fileProgressMaximum, value);
    }

    public string FileTransferStatus
    {
        get => _fileTransferStatus;
        private set => SetProperty(ref _fileTransferStatus, value);
    }

    public string AccountLabel =>
        _sessionStore.Current is { } session
            ? $"Вы вошли как @{session.User.Login}."
            : string.Empty;

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand CreateRoomCommand { get; }

    public AsyncRelayCommand JoinRoomCommand { get; }

    public AsyncRelayCommand ConnectCommand { get; }

    public AsyncRelayCommand DisconnectCommand { get; }

    public AsyncRelayCommand CloseRoomCommand { get; }

    public AsyncRelayCommand SendTextCommand { get; }

    public AsyncRelayCommand AttachFileCommand { get; }

    public RelayCommand CancelFileCommand { get; }

    public AsyncRelayCommand SaveSelectedFileCommand { get; }

    public void RefreshSessionLabel()
    {
        OnPropertyChanged(nameof(AccountLabel));
        RaiseCommandStates();
    }

    public void ReportBackgroundStatus(string status)
    {
        BackgroundDeliveryStatus = status;
    }

    public void Clear()
    {
        Interlocked.Increment(ref _fileTransferGeneration);
        Interlocked.Increment(ref _historyLoadGeneration);
        _pendingTextMessage = null;
        CancellationTokenSource? activeTransfer = _fileCancellation;
        _fileCancellation = null;
        activeTransfer?.Cancel();
        _crypto.Clear();
        AcceptedContacts.Clear();
        ActiveRooms.Clear();
        PendingRooms.Clear();
        SelectedRoomMessages.Clear();
        SelectedPartner = null;
        SelectedPendingRoom = null;
        SelectedActiveRoom = null;
        SelectedMessage = null;
        MessageText = string.Empty;
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
        IsFileTransferActive = false;
        FileProgressValue = 0;
        FileProgressMaximum = 1;
        FileTransferStatus = string.Empty;
        BackgroundDeliveryStatus = string.Empty;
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
            SetErrorIfCurrent(token, exception.Message);
        }
        catch (RoomKeyException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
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

    private async Task CreateRoomAsync()
    {
        ContactResponse? partner = SelectedPartner;
        string? token = _sessionStore.Current?.Token;
        if (partner is null || token is null)
        {
            return;
        }

        ClearMessages();
        IsBusy = true;
        try
        {
            RoomResponse response = await _crypto.CreateRoomAsync(
                token,
                partner.UserId,
                SelectedAlgorithm,
                SelectedMode,
                SelectedPadding,
                SelectedKeySize,
                SelectedAlgorithm == RoomAlgorithm.Rc5
                    ? SelectedRounds
                    : null);
            if (_sessionStore.Current?.Token != token)
            {
                _crypto.RemoveRoomKey(response.RoomId);
                return;
            }

            await LoadListsAsync(token);
            ErrorMessage = string.Empty;
            StatusMessage =
                $"Комната с @{partner.Login} создана. Ожидаем подключения партнёра.";
        }
        catch (ApiException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
        }
        catch (RoomKeyException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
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

    private async Task JoinRoomAsync()
    {
        PendingRoomItem? pending = SelectedPendingRoom;
        string? token = _sessionStore.Current?.Token;
        if (pending is null || token is null)
        {
            return;
        }

        ClearMessages();
        IsBusy = true;
        try
        {
            await _crypto.JoinRoomAsync(token, pending.Room);
            if (_sessionStore.Current?.Token != token)
            {
                _crypto.RemoveRoomKey(pending.Room.RoomId);
                return;
            }

            await LoadListsAsync(token);
            ErrorMessage = string.Empty;
            StatusMessage =
                "Подключение к комнате выполнено. Сеансовый ключ согласован.";
        }
        catch (ApiException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
        }
        catch (RoomKeyException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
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
                _crypto.RemoveRoomKey(room.RoomId);
                return "Комната закрыта.";
            });
    }

    private async Task SendTextAsync()
    {
        RoomItem? room = SelectedActiveRoom;
        string? token = _sessionStore.Current?.Token;
        string text = MessageText;
        if (room is null || token is null || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        ClearMessages();
        if (!room.IsCurrentUserConnected)
        {
            ErrorMessage = "Сначала подключитесь к комнате.";
            return;
        }

        IsBusy = true;
        try
        {
            PublishEncryptedChunkRequest request;
            if (_pendingTextMessage is { } pending
                && pending.RoomId == room.RoomId
                && pending.Text == text)
            {
                request = pending.Request;
            }
            else
            {
                EncryptedPayload encrypted = _crypto.EncryptText(
                    room.RoomId,
                    room.Algorithm,
                    room.Mode,
                    room.Padding,
                    text,
                    room.Rounds);
                request = new PublishEncryptedChunkRequest(
                    Guid.NewGuid(),
                    EncryptedPayloadKind.Text,
                    TransferId: null,
                    FragmentIndex: 0,
                    FragmentCount: 1,
                    encrypted.InitializationVector,
                    encrypted.Delta,
                    encrypted.Ciphertext);
                _pendingTextMessage = new PendingTextMessage(
                    room.RoomId,
                    text,
                    request);
            }

            await _api.PublishEncryptedChunkAsync(token, room.RoomId, request);
            if (_sessionStore.Current?.Token != token)
            {
                return;
            }

            _pendingTextMessage = null;
            MessageText = string.Empty;
            ErrorMessage = string.Empty;
            string status = "Сообщение зашифровано и отправлено.";
            if (_runtime is not null
                && _sessionStore.Current is { } session)
            {
                try
                {
                    await _runtime.StoreOutgoingTextAsync(
                        request.MessageId,
                        room.RoomId,
                        session.User.UserId,
                        text);
                }
                catch (Exception exception) when (
                    exception is IOException or DbUpdateException)
                {
                    status =
                        "Сообщение отправлено, но не сохранено в локальной истории.";
                }
            }

            StatusMessage = status;
        }
        catch (SessionKeyUnavailableException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
        }
        catch (ApiException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
        }
        catch (Exception exception) when (
            exception is CryptographicException
                or InvalidDataException
                or ArgumentException)
        {
            SetErrorIfCurrent(token, "Не удалось зашифровать сообщение.");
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

    private async Task AttachFileAsync()
    {
        RoomItem? room = SelectedActiveRoom;
        string? token = _sessionStore.Current?.Token;
        if (room is null || token is null)
        {
            return;
        }

        ClearMessages();
        if (!room.IsCurrentUserConnected)
        {
            ErrorMessage = "Сначала подключитесь к комнате.";
            return;
        }

        string? filePath = _pickFile();
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        int generation = Interlocked.Increment(ref _fileTransferGeneration);
        _activeFileTransferGeneration = generation;
        using var cancellation = new CancellationTokenSource();
        _fileCancellation = cancellation;
        IsBusy = true;
        IsFileTransferActive = true;
        FileProgressValue = 0;
        FileProgressMaximum = 1;
        FileTransferStatus = "Подготовка файла…";
        try
        {
            var target = new FileTransferTarget(
                room.RoomId,
                room.Algorithm,
                room.Mode,
                room.Padding,
                room.Rounds);
            FileTransferResult result = await _fileTransfer.SendFileAsync(
                token,
                target,
                filePath,
                new InlineProgress<FileTransferProgress>(UpdateFileProgress),
                cancellation.Token);
            if (_sessionStore.Current?.Token != token)
            {
                return;
            }

            ErrorMessage = string.Empty;
            string status =
                $"Файл отправлен: {FileProgressValue} из {FileProgressMaximum} фрагментов.";
            if (_runtime is not null
                && _sessionStore.Current is { } session)
            {
                try
                {
                    await _runtime.StoreOutgoingFileAsync(
                        result.TransferId,
                        room.RoomId,
                        session.User.UserId,
                        result,
                        filePath);
                }
                catch (Exception exception) when (
                    exception is IOException or DbUpdateException)
                {
                    status =
                        "Файл отправлен, но не сохранён в локальной истории.";
                }
            }

            StatusMessage = status;
        }
        catch (FileTransferCanceledException exception)
        {
            if (_sessionStore.Current?.Token == token)
            {
                FileProgressValue = exception.SentChunks;
                FileProgressMaximum = exception.TotalChunks;
                FileTransferStatus =
                    $"Отменено: {exception.SentChunks} из {exception.TotalChunks}";
                StatusMessage =
                    $"Отправка файла отменена. Подтверждено сервером: {exception.SentChunks} из {exception.TotalChunks} фрагментов.";
            }
        }
        catch (FileTransferFailedException exception)
        {
            if (_sessionStore.Current?.Token == token)
            {
                FileProgressValue = exception.SentChunks;
                FileProgressMaximum = exception.TotalChunks;
                string reason = exception.InnerException is ApiException apiError
                    ? apiError.Message
                    : "ошибка обработки файла.";
                ErrorMessage =
                    $"Отправка файла прервана после {exception.SentChunks} из {exception.TotalChunks} подтверждённых фрагментов: {reason}";
            }
        }
        catch (InvalidOperationException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
        }
        catch (SessionKeyUnavailableException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
        }
        catch (ApiException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidDataException
                or CryptographicException)
        {
            SetErrorIfCurrent(
                token,
                "Не удалось прочитать или зашифровать выбранный файл.");
        }
        catch (OperationCanceledException)
        {
            if (_sessionStore.Current?.Token == token)
            {
                StatusMessage = "Отправка файла отменена.";
            }
        }
        finally
        {
            if (_activeFileTransferGeneration == generation)
            {
                _fileCancellation = null;
                IsFileTransferActive = false;
            }

            IsBusy = false;
        }
    }

    private void CancelFile()
    {
        if (!IsFileTransferActive || _fileCancellation is null)
        {
            return;
        }

        FileTransferStatus = "Отмена…";
        _fileCancellation.Cancel();
    }

    private void UpdateFileProgress(FileTransferProgress progress)
    {
        FileProgressValue = progress.SentChunks;
        FileProgressMaximum = progress.TotalChunks;
        FileTransferStatus =
            $"Обработка файла: {progress.SentChunks} из {progress.TotalChunks}";
    }

    private static string? PickFileWithDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите файл",
            CheckFileExists = true,
            Multiselect = false
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private async Task SaveSelectedFileAsync()
    {
        LocalMessageItem? message = SelectedMessage;
        if (message?.Record.LocalPath is not { } sourcePath || !message.CanSave)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Сохранить файл",
            FileName = Path.GetFileName(message.FileName),
            OverwritePrompt = true,
            AddExtension = true
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            await Task.Run(() => File.Copy(sourcePath, dialog.FileName, overwrite: true));
            ErrorMessage = string.Empty;
            StatusMessage = $"Файл сохранён: {dialog.FileName}";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = "Не удалось сохранить файл в выбранное место.";
        }
    }

    private void QueueHistoryReload()
    {
        int generation = Interlocked.Increment(
            ref _historyLoadGeneration);
        if (_runtime is null)
        {
            SelectedRoomMessages.Clear();
            SelectedMessage = null;
            return;
        }

        _ = LoadSelectedRoomHistoryAsync(generation);
    }

    private async Task LoadSelectedRoomHistoryAsync(int generation)
    {
        RoomItem? selectedRoom = SelectedActiveRoom;
        ClientSessionRuntime? runtime = _runtime;
        if (selectedRoom is null || runtime is null)
        {
            SelectedRoomMessages.Clear();
            SelectedMessage = null;
            return;
        }

        try
        {
            IReadOnlyList<LocalMessageRecord> records =
                await runtime.GetRoomMessagesAsync(selectedRoom.RoomId);
            if (generation != Volatile.Read(ref _historyLoadGeneration)
                || SelectedActiveRoom?.RoomId != selectedRoom.RoomId)
            {
                return;
            }

            Replace(
                SelectedRoomMessages,
                records.Select(LocalMessageItem.FromRecord));
            SelectedMessage = null;
        }
        catch (Exception exception) when (
            exception is IOException
                or DbException
                or DbUpdateException
                or ObjectDisposedException)
        {
            if (generation == Volatile.Read(ref _historyLoadGeneration))
            {
                ErrorMessage =
                    "Не удалось загрузить локальную историю комнаты.";
            }
        }
    }

    private async Task UpdateDeliveryReadinessAsync(string token)
    {
        if (_runtime is null || _sessionStore.Current?.Token != token)
        {
            return;
        }

        try
        {
            await _runtime.UpdateReadyRoomsAsync();
        }
        catch (Exception exception) when (
            exception is IOException
                or System.Net.WebSockets.WebSocketException
                or HttpRequestException
                or ApiException
                or InvalidOperationException
                or ObjectDisposedException)
        {
            if (_sessionStore.Current?.Token == token)
            {
                BackgroundDeliveryStatus =
                    "Не удалось обновить список комнат фоновой доставки.";
            }
        }
    }

    private void OnRuntimeMessageStored(LocalMessageRecord record)
    {
        RunOnUi(() =>
        {
            if (record.Kind == LocalMessageKind.File && !record.IsOutgoing)
            {
                StatusMessage = $"Получен файл: {record.FileName}.";
            }

            if (SelectedActiveRoom?.RoomId == record.RoomId)
            {
                QueueHistoryReload();
            }
        });
    }

    private void OnRuntimeFileProgress(IncomingFileProgress progress)
    {
        RunOnUi(() =>
        {
            BackgroundDeliveryStatus =
                $"Получение файла {progress.FileName}: {progress.ReceivedChunks} из {progress.TotalChunks}";
        });
    }

    private void OnRuntimeStatusChanged(string status)
    {
        RunOnUi(() =>
        {
            BackgroundDeliveryStatus = status;
            if (SelectedActiveRoom is not null
                && status.Contains("активно", StringComparison.Ordinal))
            {
                QueueHistoryReload();
            }
        });
    }

    private void RunOnUi(Action action)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext)
        {
            action();
            return;
        }

        _uiContext.Post(_ => action(), null);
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
            SetErrorIfCurrent(token, exception.Message);
        }
        catch (RoomKeyException exception)
        {
            SetErrorIfCurrent(token, exception.Message);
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
        ContactResponse[] contacts = contactsTask.Result
            .OrderBy(item => item.Login, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Dictionary<Guid, string> logins = contacts.ToDictionary(
            contact => contact.UserId,
            contact => contact.Login);
        _crypto.RetainActiveSessionKeys(
            activeTask.Result.Select(room => room.RoomId));
        RoomItem[] active = activeTask.Result
            .Select(room => ToActiveItem(room, currentUserId, logins))
            .OrderBy(room => room.PeerLogin, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        PendingRoomItem[] pending = pendingTask.Result
            .Select(room => new PendingRoomItem(
                room,
                RoomFormatting.PendingText(
                    room,
                    PeerLogin(room, currentUserId, logins))))
            .OrderBy(item => item.DisplayText, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Replace(AcceptedContacts, contacts);
        Replace(ActiveRooms, active);
        Replace(PendingRooms, pending);
        SelectedPartner = null;
        SelectedActiveRoom = null;
        SelectedPendingRoom = null;
        await UpdateDeliveryReadinessAsync(token);
    }

    private RoomItem ToActiveItem(
        RoomResponse room,
        Guid currentUserId,
        IReadOnlyDictionary<Guid, string> logins)
    {
        bool isCreator = room.CreatorId == currentUserId;
        bool connected = isCreator
            ? room.CreatorConnected
            : room.PartnerConnected;
        bool hasKey = _crypto.TrySyncActiveRoom(room);
        return new RoomItem(
            room.RoomId,
            PeerLogin(room, currentUserId, logins),
            room.Algorithm,
            room.Mode,
            room.Padding,
            room.KeySizeBytes,
            room.Rounds,
            room.CreatorId,
            connected,
            isCreator,
            hasKey);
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

    private void SetErrorIfCurrent(string token, string message)
    {
        if (_sessionStore.Current?.Token == token)
        {
            ErrorMessage = message;
        }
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

    private sealed record PendingTextMessage(
        Guid RoomId,
        string Text,
        PublishEncryptedChunkRequest Request);

    private void ClearMessages()
    {
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
    }

    private void RaiseCommandStates()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        CreateRoomCommand.RaiseCanExecuteChanged();
        JoinRoomCommand.RaiseCanExecuteChanged();
        ConnectCommand.RaiseCanExecuteChanged();
        DisconnectCommand.RaiseCanExecuteChanged();
        CloseRoomCommand.RaiseCanExecuteChanged();
        SendTextCommand.RaiseCanExecuteChanged();
        AttachFileCommand.RaiseCanExecuteChanged();
        CancelFileCommand.RaiseCanExecuteChanged();
        SaveSelectedFileCommand.RaiseCanExecuteChanged();
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value)
        {
            report(value);
        }
    }
}
