using Messenger.Client.Services;
using Messenger.Client.Tests.Fakes;
using Messenger.Client.ViewModels;
using Messenger.Contracts.Auth;
using Messenger.Contracts.Contacts;

namespace Messenger.Client.Tests;

public sealed class ContactsViewModelTests
{
    [Fact]
    public async Task RefreshCommand_LoadsAndSortsAllContactLists()
    {
        var api = new FakeMessengerApiClient();
        api.Contacts.AddRange(
        [
            new ContactResponse(Guid.NewGuid(), "zed"),
            new ContactResponse(Guid.NewGuid(), "Alice")
        ]);
        api.Incoming.Add(new ContactRequestResponse(
            Guid.NewGuid(),
            "bob",
            DateTimeOffset.UtcNow));
        api.Outgoing.Add(new ContactRequestResponse(
            Guid.NewGuid(),
            "carol",
            DateTimeOffset.UtcNow));
        var viewModel = CreateViewModel(api, out _);

        await viewModel.RefreshCommand.ExecuteAsync();

        Assert.Equal(["Alice", "zed"], viewModel.Contacts.Select(item => item.Login));
        Assert.Equal("bob", Assert.Single(viewModel.IncomingRequests).Login);
        Assert.Equal("carol", Assert.Single(viewModel.OutgoingRequests).Login);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task AddContactCommand_RejectsBlankLoginWithoutApiCall()
    {
        var api = new FakeMessengerApiClient();
        var viewModel = CreateViewModel(api, out _);
        viewModel.NewContactLogin = "   ";

        await viewModel.AddContactCommand.ExecuteAsync();

        Assert.Empty(api.Calls);
        Assert.Equal("Введите логин пользователя.", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task AddContactCommand_SendsLoginAndClearsInput()
    {
        var api = new FakeMessengerApiClient();
        var viewModel = CreateViewModel(api, out _);
        viewModel.NewContactLogin = " Alice ";

        await viewModel.AddContactCommand.ExecuteAsync();

        Assert.Contains("send:Alice", api.Calls);
        Assert.Equal(string.Empty, viewModel.NewContactLogin);
        Assert.Equal("Приглашение отправлено @Alice.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task AcceptAndRejectCommands_UseSelectedIncomingRequest()
    {
        var requester = new ContactRequestResponse(
            Guid.NewGuid(),
            "bob",
            DateTimeOffset.UtcNow);
        var api = new FakeMessengerApiClient();
        api.Incoming.Add(requester);
        var viewModel = CreateViewModel(api, out _);
        await viewModel.RefreshCommand.ExecuteAsync();
        viewModel.SelectedIncoming = Assert.Single(viewModel.IncomingRequests);

        await viewModel.AcceptRequestCommand.ExecuteAsync();
        api.Incoming.Clear();
        await viewModel.RefreshCommand.ExecuteAsync();
        viewModel.SelectedIncoming = new ContactRequestResponse(
            requester.UserId,
            requester.Login,
            requester.CreatedAtUtc);
        await viewModel.RejectRequestCommand.ExecuteAsync();

        Assert.Contains($"accept:{requester.UserId:D}", api.Calls);
        Assert.Contains($"reject:{requester.UserId:D}", api.Calls);
        Assert.Equal("Приглашение отклонено.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task DeleteContactCommand_UsesSelectedContact()
    {
        var contact = new ContactResponse(Guid.NewGuid(), "alice");
        var api = new FakeMessengerApiClient();
        api.Contacts.Add(contact);
        var viewModel = CreateViewModel(api, out _);
        await viewModel.RefreshCommand.ExecuteAsync();
        viewModel.SelectedContact = viewModel.Contacts[0];

        await viewModel.DeleteContactCommand.ExecuteAsync();

        Assert.Contains($"delete:{contact.UserId:D}", api.Calls);
        Assert.Equal("Контакт удалён.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ApiFailure_ShowsSafeErrorWithoutClearingExistingData()
    {
        var api = new FakeMessengerApiClient();
        api.Contacts.Add(new ContactResponse(Guid.NewGuid(), "alice"));
        var viewModel = CreateViewModel(api, out _);
        await viewModel.RefreshCommand.ExecuteAsync();
        api.GetContactsHandler = _ => throw new ApiException(
            statusCode: null,
            "Не удалось подключиться к серверу.");

        await viewModel.RefreshCommand.ExecuteAsync();

        Assert.Single(viewModel.Contacts);
        Assert.Equal(
            "Не удалось подключиться к серверу.",
            viewModel.ErrorMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task LogoutDuringRefresh_DoesNotRestoreOldUserContacts()
    {
        var completion = new TaskCompletionSource<IReadOnlyList<ContactResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new FakeMessengerApiClient
        {
            GetContactsHandler = _ => completion.Task
        };
        var viewModel = CreateViewModel(api, out SessionStore sessionStore);

        Task refresh = viewModel.RefreshCommand.ExecuteAsync();
        sessionStore.Clear();
        completion.SetResult([new ContactResponse(Guid.NewGuid(), "old-user-contact")]);
        await refresh;

        Assert.Empty(viewModel.Contacts);
    }

    [Fact]
    public async Task SuccessfulAction_WhenRefreshFails_PreservesSuccessAndShowsError()
    {
        var api = new FakeMessengerApiClient
        {
            GetContactsHandler = _ => throw new ApiException(
                statusCode: null,
                "Сеть недоступна.")
        };
        var viewModel = CreateViewModel(api, out _);
        viewModel.NewContactLogin = "alice";

        await viewModel.AddContactCommand.ExecuteAsync();

        Assert.Equal("Приглашение отправлено @alice.", viewModel.StatusMessage);
        Assert.Contains("Операция выполнена", viewModel.ErrorMessage);
        Assert.Contains("Сеть недоступна", viewModel.ErrorMessage);
        Assert.False(viewModel.IsBusy);
    }

    private static ContactsViewModel CreateViewModel(
        FakeMessengerApiClient api,
        out SessionStore sessionStore)
    {
        sessionStore = new SessionStore();
        sessionStore.Set(new AuthResponse(
            "token",
            DateTimeOffset.UtcNow.AddHours(8),
            new AuthUserResponse(Guid.NewGuid(), "current")));
        return new ContactsViewModel(api, sessionStore);
    }
}
