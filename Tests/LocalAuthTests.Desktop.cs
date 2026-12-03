using Client.Data.Local;
using ProgramHub.Desktop;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed partial class LocalAuthTests
{
    [Fact]
    public async Task DesktopRegistrationAndRememberedLoginSurviveRecreatingTheAppServices()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var sessionPath = Path.Combine(directory, "session.dat");
        AuthViewModel OpenApp() => new(new LocalAuthService(dbFactory, new WindowsSessionStore(sessionPath), clock));

        var view = OpenApp();
        await view.InitializeAsync();
        Assert.True(view.ShowLogin);
        view.OpenRegistrationCommand.Execute(null);
        Assert.True(view.ShowRegistration);

        view.UserName = "DesktopUser";
        view.Email = "desktop@example.test";
        view.NewPassword = Password;
        view.Confirmation = "different password";
        await view.RegisterCommand.ExecuteAsync(null);
        Assert.True(view.HasError);
        Assert.True(view.ShowRegistration);

        view.Confirmation = Password;
        await view.RegisterCommand.ExecuteAsync(null);
        Assert.True(view.ShowLogin);
        Assert.True(view.HasNotice);
        Assert.Equal("DesktopUser", view.Identifier);
        Assert.Empty(view.NewPassword);
        Assert.Empty(view.Confirmation);

        view.LoginPassword = "wrong password";
        await view.LoginCommand.ExecuteAsync(null);
        Assert.True(view.HasError);
        Assert.True(view.ShowLogin);

        view.LoginPassword = Password;
        view.RememberMe = true;
        await view.LoginCommand.ExecuteAsync(null);
        Assert.True(view.ShowAccount, view.Error);
        Assert.Equal(UserRole.Admin, view.Account?.Role);
        Assert.Empty(view.LoginPassword);
        Assert.True(File.Exists(sessionPath));

        var restarted = OpenApp();
        await restarted.InitializeAsync();
        Assert.Equal(view.Account, restarted.Account);
        Assert.True(restarted.ShowAccount);
        await restarted.LogoutCommand.ExecuteAsync(null);
        Assert.True(restarted.ShowLogin);
        Assert.False(File.Exists(sessionPath));

        var loggedOut = OpenApp();
        await loggedOut.InitializeAsync();
        Assert.True(loggedOut.ShowLogin);
        loggedOut.Identifier = "desktop@example.test";
        loggedOut.LoginPassword = Password;
        await loggedOut.LoginCommand.ExecuteAsync(null);
        Assert.True(loggedOut.ShowAccount);

        var withoutRemembering = OpenApp();
        await withoutRemembering.InitializeAsync();
        Assert.True(withoutRemembering.ShowLogin);
    }
}
