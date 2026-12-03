using Polly;
using Polly.Retry;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Client.Core;
using Shared.Contracts;

namespace Client.Data.Remote;

public sealed class RemoteApiException(string message) : IOException(message);

public sealed class RemoteSession(HttpClient http, ISessionStore store, TimeProvider clock)
{
    private static readonly ResiliencePipeline<HttpResponseMessage> SafeRead = new ResiliencePipelineBuilder<HttpResponseMessage>()
        .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
        {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.FromMilliseconds(250),
            BackoffType = DelayBackoffType.Exponential,
            ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                .Handle<HttpRequestException>()
                .HandleResult(response => response.StatusCode is HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
        }).Build();

    private readonly SemaphoreSlim gate = new(1, 1);
    private SessionTokens? tokens;
    private bool remember;

    public AccountDto? Account => tokens?.Account;

    public async Task<SessionTokens?> GetAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (tokens is { } current && current.ExpiresAt > clock.GetUtcNow().AddSeconds(30))
                return current;
            var raw = tokens?.RefreshToken;
            if (raw is null)
            {
                raw = await store.ReadAsync(ct);
                remember = raw is not null;
            }
            if (raw is null)
                return null;

            using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/refresh")
            { Content = JsonContent.Create(new RefreshRequest(raw)) };
            using var response = await SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                tokens = null;
                await store.ClearAsync(CancellationToken.None);
                return null;
            }
            await RequireSuccessAsync(response, ct);
            tokens = (await ReadAsync<SessionTokens>(response, ct)) ?? throw new RemoteApiException("Сервер не вернул токены.");
            if (remember)
                await store.WriteAsync(tokens.RefreshToken, CancellationToken.None);
            return tokens;
        }
        finally { gate.Release(); }
    }

    public async Task SetAsync(SessionTokens? value, bool persisted, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            tokens = value;
            remember = persisted;
            if (value is not null && persisted)
                await store.WriteAsync(value.RefreshToken, CancellationToken.None);
            else
                await store.ClearAsync(CancellationToken.None);
        }
        finally { gate.Release(); }
    }

    internal async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            if (request.Method != HttpMethod.Get)
                return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            return await SafeRead.ExecuteAsync(async cancellation =>
            {
                using var copy = new HttpRequestMessage(HttpMethod.Get, request.RequestUri);
                foreach (var header in request.Headers)
                    copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
                return await http.SendAsync(copy, HttpCompletionOption.ResponseHeadersRead, cancellation);
            }, ct);
        }
        catch (HttpRequestException) { throw new RemoteApiException("Не удалось подключиться к серверу. Проверьте адрес и подключение."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new RemoteApiException("Сервер не ответил вовремя."); }
    }

    internal static async Task RequireSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new RemoteApiException("Сессия истекла. Войдите в аккаунт заново.");
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new RemoteApiException("Слишком много запросов. Повторите попытку позже.");
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var error = await ReadAsync<ApiError>(response, ct);
            if (!string.IsNullOrEmpty(error?.Message))
                throw new RemoteApiException(error.Message);
        }
        throw new RemoteApiException($"Сервер ответил с ошибкой HTTP {(int)response.StatusCode}.");
    }

    internal static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0)
            return default;
        try { return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct); }
        catch (JsonException) { throw new RemoteApiException("Сервер вернул ответ неожиданного формата."); }
    }
}
