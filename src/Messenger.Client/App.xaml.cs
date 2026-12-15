using System.Net.Http;
using System.Windows;
using Messenger.Client.Services;
using Messenger.Client.ViewModels;

namespace Messenger.Client;

public partial class App : Application
{
    private HttpClient? _httpClient;
    private RoomCryptoService? _roomCrypto;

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
        var viewModel = new MainViewModel(
            apiClient,
            messengerApiClient,
            sessionStore,
            _roomCrypto);
        var window = new MainWindow(viewModel);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _roomCrypto?.Dispose();
        _httpClient?.Dispose();
        base.OnExit(e);
    }
}
