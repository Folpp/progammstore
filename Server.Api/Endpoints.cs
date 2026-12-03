using System.Text.Json;
using Client.Core;
using Client.Data.Local;
using Shared.Contracts;

namespace Server.Api;

internal static class Endpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapProgramHubApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization();
        var auth = api.MapGroup("/auth");
        auth.MapPost("/register", (RegisterRequest request, LocalAuthService accounts, CancellationToken ct) =>
            accounts.RegisterAsync(request, ct)).AllowAnonymous().RequireRateLimiting("auth");
        auth.MapPost("/login", async (LoginRequest request, LocalAuthService accounts, JwtIssuer jwt, CancellationToken ct) =>
        {
            var result = await accounts.LoginAsync(request, ct);
            return new ServerLogin(result, result.Account is { } account && accounts.ActiveSessionToken is { } refresh
                ? jwt.Issue(account, refresh) : null);
        }).AllowAnonymous().RequireRateLimiting("auth");
        auth.MapPost("/refresh", async (RefreshRequest request, ServerSessions sessions, JwtIssuer jwt, CancellationToken ct) =>
            await sessions.RotateAsync(request.RefreshToken, ct) is { } session
                ? Results.Ok(jwt.Issue(session.Account, session.Token)) : Results.Unauthorized())
            .AllowAnonymous().RequireRateLimiting("auth");
        auth.MapPost("/logout", async (HttpContext context, ServerSessions sessions, CancellationToken ct) =>
        {
            await sessions.RevokeAsync(context.User.FindFirst(JwtIssuer.SessionClaim)!.Value, ct);
            return Results.NoContent();
        });
        api.MapGet("/me", (IAuthService account) => account.CurrentAccount);
        api.MapPut("/me/password", async (ServerPasswordRequest request, HttpContext context, RequestSession store,
            LocalAuthService accounts, CancellationToken ct) =>
        {
            if (request.Password is null || request.RefreshToken is not { Length: 64 } || ServerSessions.Hash(request.RefreshToken) !=
                context.User.FindFirst(JwtIssuer.SessionClaim)?.Value)
                return new AuthResult(Error: AuthError.SessionExpired);
            store.Token = request.RefreshToken;
            var result = await accounts.RestoreAsync(ct);
            return result.Succeeded ? await accounts.ChangePasswordAsync(request.Password, ct) : result;
        }).RequireRateLimiting("auth");

        api.MapGet("/categories", (IProgramService service, CancellationToken ct) => service.GetCategoriesAsync(ct));
        api.MapGet("/programs", ([AsParameters] BrowseParameters query, IProgramService service, CancellationToken ct) =>
            service.BrowseAsync(query.ToQuery(), ct));
        api.MapGet("/programs/{id:guid}", async (Guid id, IProgramService service, CancellationToken ct) =>
            Found(await service.GetAsync(id, ct)));
        api.MapGet("/users/{id:guid}", async (Guid id, IUserService service, CancellationToken ct) =>
            Found(await service.GetProfileAsync(id, ct)));
        api.MapPatch("/me", async (UpdateProfile update, IUserService service, CancellationToken ct) => Results.Json(await service.UpdateMyProfileAsync(update, ct)));

        api.MapGet("/me/programs", (IPublicationService service, CancellationToken ct) => service.ListMineAsync(ct));
        api.MapPost("/programs", async (HttpRequest request, IPublicationService service, CancellationToken ct) =>
        {
            var (file, hash, form) = await ReadUploadAsync(request, ct);
            var metadata = JsonSerializer.Deserialize<ProgramMetadata>(form["metadata"].ToString(), Json)
                ?? throw new PublicationException("Укажите метаданные публикации.");
            await using var stream = file.OpenReadStream();
            return await service.PublishAsync(stream, hash, metadata, cancellationToken: ct);
        });
        api.MapPatch("/programs/{id:guid}", async (Guid id, ProgramMetadata update, IPublicationService service, CancellationToken ct) =>
        {
            await service.UpdateAsync(id, update, ct);
            return Results.NoContent();
        });
        api.MapDelete("/programs/{id:guid}", async (Guid id, IPublicationService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return Results.NoContent();
        });
        api.MapPost("/programs/{id:guid}/versions", async (Guid id, HttpRequest request, IPublicationService service, CancellationToken ct) =>
        {
            var (file, hash, _) = await ReadUploadAsync(request, ct);
            await using var stream = file.OpenReadStream();
            await service.AddVersionAsync(id, stream, hash, cancellationToken: ct);
            return Results.NoContent();
        });
        api.MapGet("/programs/{id:guid}/launch", async (Guid id, ILaunchRepository service, CancellationToken ct) =>
            Found(await service.GetTargetAsync(id, ct)));
        api.MapGet("/programs/{id:guid}/versions/{version:guid}/archive", async (Guid id, Guid version, ILaunchRepository service, CancellationToken ct) =>
        {
            var current = await service.GetTargetAsync(id, ct);
            if (current is null || current.VersionId != version)
                return Results.NotFound();
            return Results.Stream(await service.OpenArchiveAsync(current, ct), "application/zip");
        });
        api.MapGet("/me/consents/{hash}", (string hash, IAuthService account, ILaunchRepository service, CancellationToken ct) =>
            hash.Length == 64 && hash.All(Uri.IsHexDigit)
                ? service.HasConsentAsync(account.CurrentAccount!.Id, hash, ct) : Task.FromResult(false));
        api.MapPost("/programs/{id:guid}/launches", async (Guid id, LaunchEventRequest requested, IAuthService account, ILaunchRepository service, CancellationToken ct) =>
        {
            var current = await service.GetTargetAsync(id, ct);
            if (current is null || requested.EventId == Guid.Empty || current.VersionId != requested.VersionId || current.Sha256 != requested.Sha256)
                return Results.NotFound();
            await service.RecordLaunchAsync(account.CurrentAccount!.Id, current, ct, requested.EventId);
            return Results.NoContent();
        });

        api.MapGet("/programs/{id:guid}/like", (Guid id, ILikeService service, CancellationToken ct) => service.GetLikeAsync(id, ct));
        api.MapPut("/programs/{id:guid}/like", (Guid id, ILikeService service, CancellationToken ct) => service.SetLikeAsync(id, true, ct));
        api.MapDelete("/programs/{id:guid}/like", (Guid id, ILikeService service, CancellationToken ct) => service.SetLikeAsync(id, false, ct));
        api.MapGet("/me/subscriptions/{id:guid}", (Guid id, ISubscriptionService service, CancellationToken ct) => service.GetSubscriptionAsync(id, ct));
        api.MapPut("/me/subscriptions/{id:guid}", (Guid id, ISubscriptionService service, CancellationToken ct) => service.SetSubscriptionAsync(id, true, ct));
        api.MapDelete("/me/subscriptions/{id:guid}", (Guid id, ISubscriptionService service, CancellationToken ct) => service.SetSubscriptionAsync(id, false, ct));
        api.MapGet("/me/subscriptions", (ISubscriptionService service, CancellationToken ct) => service.GetAuthorsAsync(ct));
        api.MapGet("/me/feed", ([AsParameters] BrowseParameters query, ISubscriptionService service, CancellationToken ct) => service.GetFeedAsync(query.ToQuery(), ct));
        api.MapGet("/me/library", ([AsParameters] BrowseParameters query, ILibraryService service, CancellationToken ct) => service.GetSavedAsync(query.ToQuery(), ct));
        api.MapGet("/me/library/{id:guid}", (Guid id, ILibraryService service, CancellationToken ct) => service.IsSavedAsync(id, ct));
        api.MapPut("/me/library/{id:guid}", async (Guid id, ILibraryService service, CancellationToken ct) =>
        {
            await service.SetSavedAsync(id, true, ct);
            return Results.NoContent();
        });
        api.MapDelete("/me/library/{id:guid}", async (Guid id, ILibraryService service, CancellationToken ct) =>
        {
            await service.SetSavedAsync(id, false, ct);
            return Results.NoContent();
        });
    }

    private static IResult Found<T>(T? value) where T : class => value is null ? Results.NotFound() : Results.Ok(value);

    private static async Task<(IFormFile File, string Hash, IFormCollection Form)> ReadUploadAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType)
            throw new PublicationException("Отправьте ZIP в multipart/form-data.");
        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("archive");
        var hash = form["hash"].ToString();
        if (file is null || form.Files.Count != 1 || file.Length is <= 0 or > ZipPackageValidator.MaxArchiveBytes
            || hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new PublicationException("Нужен один ZIP до 200 МиБ и его SHA-256.");
        return (file, hash, form);
    }
}

internal sealed record BrowseParameters(CatalogSort? Sort, string? Search, int? CategoryId, ProgramType? Type, int? Page)
{
    public CatalogQuery ToQuery()
    {
        if (Search?.Length > 120 || Page is < 0 or > 10000)
            throw new PublicationException("Недопустимые параметры поиска.");
        return new(Sort ?? CatalogSort.New, Search ?? "", CategoryId, Type, Page ?? 0);
    }
}
