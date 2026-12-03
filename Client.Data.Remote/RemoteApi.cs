using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Shared.Contracts;

namespace Client.Data.Remote;

public sealed class RemoteApi(RemoteSession session)
{
    public async Task<T?> SendAsync<T>(HttpMethod method, string path, CancellationToken ct, object? body = null,
        bool authenticated = true, bool allowMissing = false)
    {
        using var request = new HttpRequestMessage(method, "api/v1/" + path);
        if (body is not null)
            request.Content = body as HttpContent ?? JsonContent.Create(body);
        using var response = await RequestAsync(request, authenticated, ct);
        if (allowMissing && response.StatusCode == HttpStatusCode.NotFound)
            return default;
        await RemoteSession.RequireSuccessAsync(response, ct);
        return await RemoteSession.ReadAsync<T>(response, ct);
    }

    internal async Task<HttpResponseMessage> RequestAsync(HttpRequestMessage request, bool authenticated, CancellationToken ct)
    {
        if (authenticated)
        {
            var tokens = await session.GetAsync(ct) ?? throw new RemoteApiException("Войдите в аккаунт заново.");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        }
        return await session.SendAsync(request, ct);
    }

    internal static string Browse(string path, CatalogQuery query) =>
        $"{path}?sort={query.Sort}&search={Uri.EscapeDataString(query.Search)}&page={query.Page}"
        + (query.CategoryId is int category ? $"&categoryId={category}" : "")
        + (query.Type is ProgramType type ? $"&type={type}" : "");
}
