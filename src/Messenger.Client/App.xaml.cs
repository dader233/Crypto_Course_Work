using System.Net.Http;
using System.Windows;
using Messenger.Client.Services;
using Messenger.Client.ViewModels;

namespace Messenger.Client;

public partial class App : Application
{
    private HttpClient? _httpClient;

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
        var viewModel = new MainViewModel(
            apiClient,
            messengerApiClient,
            sessionStore);
        var window = new MainWindow(viewModel);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _httpClient?.Dispose();
        base.OnExit(e);
    }
}
