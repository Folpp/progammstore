namespace Shared.Contracts;

public enum UserRole { User, Moderator, Admin }

public enum AuthError
{
    InvalidUserName, InvalidEmail, InvalidPassword, PasswordMismatch,
    DuplicateUserName, DuplicateEmail, InvalidCredentials, SessionExpired, ModeUnavailable
}

public sealed record RegisterRequest(string UserName, string Email, string Password, string ConfirmPassword);
public sealed record LoginRequest(string Identifier, string Password, bool RememberMe);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword, string ConfirmPassword);
public sealed record AccountDto(Guid Id, string UserName, string Email, UserRole Role);
public sealed record AuthResult(AccountDto? Account = null, AuthError? Error = null)
{
    public bool Succeeded => Error is null;
}
