using Client.Core;
using Shared.Contracts;

namespace Client.Data.Remote;

public sealed class RemoteProgramService(RemoteApi api) : IProgramService
{
    public async Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken = default) =>
        await api.SendAsync<CategoryDto[]>(HttpMethod.Get, "categories", cancellationToken) ?? [];
    public async Task<CatalogPage> BrowseAsync(CatalogQuery query, CancellationToken cancellationToken = default) =>
        await api.SendAsync<CatalogPage>(HttpMethod.Get, RemoteApi.Browse("programs", query), cancellationToken) ?? new([], false);
    public Task<ProgramDetails?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        api.SendAsync<ProgramDetails>(HttpMethod.Get, $"programs/{id}", cancellationToken, allowMissing: true);
}

public sealed class RemoteUserService(RemoteApi api) : IUserService
{
    public Task<AuthorProfile?> GetProfileAsync(Guid id, CancellationToken cancellationToken = default) =>
        api.SendAsync<AuthorProfile>(HttpMethod.Get, $"users/{id}", cancellationToken, allowMissing: true);
    public Task<ProfileError?> UpdateMyProfileAsync(UpdateProfile update, CancellationToken cancellationToken = default) =>
        api.SendAsync<ProfileError?>(HttpMethod.Patch, "me", cancellationToken, update);
}
