using Client.Data.Remote;
using System.Data.Common;
using System.Security.Cryptography;
using Client.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shared.Contracts;

namespace ProgramHub.Desktop;

public partial class AuthViewModel(IAuthService auth) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLogin), nameof(ShowRegistration), nameof(ShowAccount), nameof(Heading))]
    private AccountDto? account;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLogin), nameof(ShowRegistration), nameof(ShowAccount))]
    private bool initializing = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLogin), nameof(ShowRegistration), nameof(Heading))]
    private bool registering;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInteract))]
    private bool busy;

    [ObservableProperty] private string identifier = "";
    [ObservableProperty] private string loginPassword = "";
    [ObservableProperty] private bool rememberMe;
    [ObservableProperty] private string userName = "";
    [ObservableProperty] private string email = "";
    [ObservableProperty] private string newPassword = "";
    [ObservableProperty] private string confirmation = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string? notice;

    public bool CanInteract => !Busy;
    public bool ShowLogin => !Initializing && Account is null && !Registering;
    public bool ShowRegistration => !Initializing && Account is null && Registering;
    public bool ShowAccount => !Initializing && Account is not null;
    public bool HasError => Error is not null;
    public bool HasNotice => Notice is not null;
    public string Heading => Account is not null ? "Ваш аккаунт" : Registering ? "Регистрация" : "Вход";

    public async Task InitializeAsync()
    {
        try
        {
            await RunAsync(async () =>
            {
                var result = await auth.RestoreAsync();
                Account = result.Account;
                if (result.Error is not null and not AuthError.SessionExpired)
                    Error = MessageFor(result.Error);
            });
        }
        finally
        {
            Initializing = false;
        }
    }

    [RelayCommand]
    private void OpenRegistration()
    {
        if (!ShowLogin || Busy)
            return;

        LoginPassword = "";
        Error = Notice = null;
        Registering = true;
    }

    [RelayCommand]
    private void OpenLogin()
    {
        if (!ShowRegistration || Busy)
            return;

        ClearRegistration();
        Error = Notice = null;
        Registering = false;
    }

    [RelayCommand]
    private Task LoginAsync()
    {
        if (!ShowLogin || Busy)
            return Task.CompletedTask;

        return RunAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(Identifier) || string.IsNullOrEmpty(LoginPassword))
            {
                Error = "Введите логин или email и пароль.";
                return;
            }

            var request = new LoginRequest(Identifier, LoginPassword, RememberMe);
            var result = await auth.LoginAsync(request);
            if (!result.Succeeded)
            {
                Error = MessageFor(result.Error);
                return;
            }

            LoginPassword = "";
            RememberMe = false;
            Account = result.Account;
        });
    }

    [RelayCommand]
    private Task RegisterAsync()
    {
        if (!ShowRegistration || Busy)
            return Task.CompletedTask;

        return RunAsync(async () =>
        {
            var request = new RegisterRequest(UserName, Email, NewPassword, Confirmation);
            var result = await auth.RegisterAsync(request);
            if (result.Account is not { } registered)
            {
                Error = MessageFor(result.Error);
                return;
            }

            Identifier = registered.UserName;
            ClearRegistration();
            Registering = false;
            Notice = "Аккаунт создан. Введите пароль для входа.";
        });
    }

    [RelayCommand]
    private Task LogoutAsync()
    {
        if (!ShowAccount || Busy)
            return Task.CompletedTask;

        return RunAsync(async () =>
        {
            try
            {
                await auth.LogoutAsync();
            }
            finally
            {
                Account = auth.CurrentAccount;
                LoginPassword = "";
                RememberMe = false;
            }
        });
    }

    private async Task RunAsync(Func<Task> action)
    {
        Busy = true;
        Error = Notice = null;
        try
        {
            await action();
        }
        catch (RemoteApiException exception) { Error = exception.Message; }
        catch (DbException)
        {
            Error = "Не удалось выполнить операцию с локальной базой данных. Попробуйте ещё раз.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Error = "Не удалось обратиться к защищённому хранилищу сессии. Проверьте доступ и попробуйте ещё раз.";
        }
        finally
        {
            Busy = false;
        }
    }

    private void ClearRegistration()
    {
        UserName = Email = NewPassword = Confirmation = "";
    }

    private static string MessageFor(AuthError? error) => error switch
    {
        AuthError.InvalidUserName => "Логин должен содержать от 3 до 32 символов. Допустимы буквы, цифры, дефис и подчёркивание.",
        AuthError.InvalidEmail => "Введите email в формате name@example.com.",
        AuthError.InvalidPassword => "Пароль должен содержать от 8 до 128 символов.",
        AuthError.PasswordMismatch => "Пароли не совпадают.",
        AuthError.DuplicateUserName => "Этот логин уже занят.",
        AuthError.DuplicateEmail => "Аккаунт с таким email уже существует.",
        AuthError.InvalidCredentials => "Неверный логин, email или пароль.",
        AuthError.SessionExpired => "Сессия истекла. Войдите снова.",
        AuthError.ModeUnavailable => "Серверный режим пока недоступен.",
        _ => "Не удалось выполнить операцию. Попробуйте ещё раз."
    };
}
