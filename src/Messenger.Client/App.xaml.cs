using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Windows;
using Messenger.Client.Services;
using Messenger.Client.ViewModels;

namespace Messenger.Client;

public partial class App : Application
{
    private HttpClient? _httpClient;
    private RoomCryptoService? _roomCrypto;
    private ClientSessionRuntime? _runtime;
    private bool _shutdownStarted;
    private bool _allowClose;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        var apiClient = new AuthApiClient(_httpClient);
        var messengerApiClient = new MessengerApiClient(_httpClient);
        var sessionStore = new SessionStore();
        _roomCrypto = new RoomCryptoService(messengerApiClient);
        _runtime = new ClientSessionRuntime(_roomCrypto, messengerApiClient);
        var viewModel = new MainViewModel(
            apiClient,
            messengerApiClient,
            sessionStore,
            _roomCrypto,
            _runtime);
        var window = new MainWindow(viewModel);
        MainWindow = window;
        window.Closing += OnMainWindowClosing;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _runtime?.BeginShutdown();
        _roomCrypto?.Dispose();
        _httpClient?.Dispose();
        base.OnExit(e);
    }

    private async void OnMainWindowClosing(
        object? sender,
        CancelEventArgs args)
    {
        if (_allowClose)
        {
            return;
        }

        args.Cancel = true;
        if (_shutdownStarted || sender is not Window window)
        {
            return;
        }

        _shutdownStarted = true;
        try
        {
            if (_runtime is not null)
            {
                await _runtime.DisposeAsync();
            }
        }
        catch (Exception exception) when (
            exception is IOException
                or WebSocketException
                or ObjectDisposedException
                or OperationCanceledException
                or InvalidOperationException)
        {
        }
        finally
        {
            _runtime = null;
            _roomCrypto?.Dispose();
            _roomCrypto = null;
            _httpClient?.Dispose();
            _httpClient = null;
            _allowClose = true;
            window.Close();
        }
    }
}
