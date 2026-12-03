using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Client.Core;
using Client.Data.Local;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Server.Api;
using Shared.Contracts;

ServerApplication.Build(args).Run();

namespace Server.Api
{
    public static class ServerApplication
    {
        public static WebApplication Build(string[] args)
        {
        var builder = WebApplication.CreateBuilder(args);
        if (builder.Configuration["urls"] is null && builder.Configuration["ASPNETCORE_URLS"] is null)
            builder.WebHost.UseUrls("http://127.0.0.1:5080");

        var data = Path.GetFullPath(builder.Configuration["ProgramHub:Data"] ?? Path.Combine(builder.Environment.ContentRootPath, "data"));
        Directory.CreateDirectory(data);
        var connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(data, "catalog.db"), ForeignKeys = true }.ToString();
        var configuredKey = builder.Configuration["ProgramHub:JwtKey"];
        var keyBytes = configuredKey is null && builder.Environment.IsDevelopment()
            ? RandomNumberGenerator.GetBytes(32)
            : Convert.FromBase64String(configuredKey ?? throw new InvalidOperationException("Set ProgramHub__JwtKey to a base64-encoded random key."));
        if (keyBytes.Length < 32)
            throw new InvalidOperationException("ProgramHub__JwtKey must contain at least 32 random bytes.");
        var signingKey = new SymmetricSecurityKey(keyBytes);

        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 245L * 1024 * 1024);
        builder.Services.Configure<FormOptions>(options =>
        {
            options.MultipartBodyLengthLimit = ZipPackageValidator.MaxArchiveBytes;
            options.ValueLengthLimit = 40 * 1024 * 1024;
            options.ValueCountLimit = 4;
        });
        builder.Services.AddDbContextFactory<CatalogDb>(options => options.UseSqlite(connection));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(signingKey);
        builder.Services.AddSingleton<JwtIssuer>();
        builder.Services.AddSingleton<ServerSessions>();
        builder.Services.AddScoped<RequestSession>();
        builder.Services.AddScoped(container => new LocalAuthService(container.GetRequiredService<IDbContextFactory<CatalogDb>>(),
            container.GetRequiredService<RequestSession>(), container.GetRequiredService<TimeProvider>(), bootstrapAdmin: false));
        builder.Services.AddScoped<RequestAccount>();
        builder.Services.AddScoped<IAuthService>(container => container.GetRequiredService<RequestAccount>());
        builder.Services.AddSingleton<IPackageValidator>(new ZipPackageValidator(new ManifestValidator(), new DefaultFileScanner()));
        builder.Services.AddSingleton(new PublicationStorage(Path.Combine(data, "Storage", "Programs")));
        builder.Services.AddScoped<IProgramService, LocalProgramService>();
        builder.Services.AddScoped<IUserService>(container => new LocalUserService(container.GetRequiredService<IDbContextFactory<CatalogDb>>(),
            container.GetRequiredService<IAuthService>(), Path.Combine(data, "Storage", "Avatars")));
        builder.Services.AddScoped<IPublicationService, LocalPublicationService>();
        builder.Services.AddScoped<ILaunchRepository, LocalLaunchRepository>();
        builder.Services.AddScoped<LocalSocialService>();
        builder.Services.AddScoped<ILikeService>(container => container.GetRequiredService<LocalSocialService>());
        builder.Services.AddScoped<ISubscriptionService>(container => container.GetRequiredService<LocalSocialService>());
        builder.Services.AddScoped<ILibraryService>(container => container.GetRequiredService<LocalSocialService>());

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = JwtIssuer.Issuer, ValidAudience = JwtIssuer.Audience, IssuerSigningKey = signingKey,
                ValidateIssuer = true, ValidateAudience = true, ValidateIssuerSigningKey = true, ValidateLifetime = true,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.FromSeconds(15), RoleClaimType = "role"
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = async context =>
                {
                    var principal = context.Principal!;
                    var services = context.HttpContext.RequestServices;
                    var sid = principal.FindFirst(JwtIssuer.SessionClaim)?.Value;
                    if (sid is not { Length: 64 } || !Guid.TryParse(principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var userId)
                        || await services.GetRequiredService<ServerSessions>().ResolveAsync(userId, sid, context.HttpContext.RequestAborted) is not { } account)
                    {
                        context.Fail("Session expired.");
                        return;
                    }

                    services.GetRequiredService<RequestAccount>().CurrentAccount = account;
                }
            };
        });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });

        var app = builder.Build();
        using (var db = app.Services.GetRequiredService<IDbContextFactory<CatalogDb>>().CreateDbContext())
            db.Database.Migrate();
        app.Use(async (context, next) =>
        {
            if (!context.Request.IsHttps && (context.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip)
                || !Uri.TryCreate($"http://{context.Request.Host}", UriKind.Absolute, out var host) || !host.IsLoopback))
            {
                context.Response.StatusCode = 400;
                return;
            }
            context.Response.Headers.CacheControl = "no-store";
            try { await next(context); }
            catch (Exception exception) when (!context.Response.HasStarted &&
                exception is PublicationException or SocialException or LaunchException or InvalidDataException or System.Text.Json.JsonException)
            {
                context.Response.StatusCode = 400;
                await context.Response.WriteAsJsonAsync(new ApiError(exception.Message));
            }
        });
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
        app.MapProgramHubApi();
        return app;
        }
    }
}
