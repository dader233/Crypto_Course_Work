using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace Messenger.Client;

public partial class MainWindow : Window
{
    private readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private string? _token;

    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnClosed(EventArgs e)
    {
        _httpClient.Dispose();
        base.OnClosed(e);
    }

    private async void RegisterButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteAsync(async () =>
        {
            using HttpResponseMessage response = await SendAsync(
                HttpMethod.Post,
                "/api/auth/register",
                new
                {
                    login = LoginBox.Text,
                    password = PasswordBox.Password
                });
            await ShowResponseAsync(response);
        });
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteAsync(async () =>
        {
            using HttpResponseMessage response = await SendAsync(
                HttpMethod.Post,
                "/api/auth/login",
                new
                {
                    login = LoginBox.Text,
                    password = PasswordBox.Password
                });
            string body = await response.Content.ReadAsStringAsync();

            if (response.IsSuccessStatusCode)
            {
                using JsonDocument document = JsonDocument.Parse(body);
                JsonElement root = document.RootElement;
                _token = root.GetProperty("token").GetString();
                TokenBox.Text = _token;
                string login = root.GetProperty("user").GetProperty("login").GetString()
                    ?? LoginBox.Text;
                ResultBox.Text =
                    $"HTTP {(int)response.StatusCode}: вход выполнен как {login}\n{body}";
                return;
            }

            ResultBox.Text = $"HTTP {(int)response.StatusCode}\n{body}";
        });
    }

    private async void MeButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteAsync(async () =>
        {
            using HttpResponseMessage response = await SendAsync(
                HttpMethod.Get,
                "/api/auth/me",
                body: null,
                useSession: true);
            await ShowResponseAsync(response);
        });
    }

    private async void LogoutButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteAsync(async () =>
        {
            using HttpResponseMessage response = await SendAsync(
                HttpMethod.Post,
                "/api/auth/logout",
                body: null,
                useSession: true);

            if (response.IsSuccessStatusCode)
            {
                _token = null;
                TokenBox.Clear();
                ResultBox.Text = $"HTTP {(int)response.StatusCode}: сессия завершена";
                return;
            }

            await ShowResponseAsync(response);
        });
    }

    private async Task ExecuteAsync(Func<Task> operation)
    {
        SetButtonsEnabled(false);
        try
        {
            await operation();
        }
        catch (Exception exception)
        {
            ResultBox.Text = $"Ошибка: {exception.Message}";
        }
        finally
        {
            SetButtonsEnabled(true);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        object? body,
        bool useSession = false)
    {
        string baseUrl = ServerUrlBox.Text.Trim().TrimEnd('/');
        using var request = new HttpRequestMessage(method, baseUrl + path);

        if (body is not null)
        {
            request.Content = new StringContent(
                JsonSerializer.Serialize(body),
                Encoding.UTF8,
                "application/json");
        }

        if (useSession)
        {
            if (string.IsNullOrWhiteSpace(_token))
            {
                throw new InvalidOperationException("Сначала выполните вход.");
            }

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }

        return await _httpClient.SendAsync(request);
    }

    private async Task ShowResponseAsync(HttpResponseMessage response)
    {
        string body = await response.Content.ReadAsStringAsync();
        ResultBox.Text = $"HTTP {(int)response.StatusCode}\n{body}";
    }

    private void SetButtonsEnabled(bool enabled)
    {
        RegisterButton.IsEnabled = enabled;
        LoginButton.IsEnabled = enabled;
        MeButton.IsEnabled = enabled;
        LogoutButton.IsEnabled = enabled;
    }
}
