using Shared.Contracts;

namespace Client.Core;

public interface IProgramService
{
    Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken = default);
    Task<CatalogPage> BrowseAsync(CatalogQuery query, CancellationToken cancellationToken = default);
    Task<ProgramDetails?> GetAsync(Guid id, CancellationToken cancellationToken = default);
}

public interface IUserService
{
    Task<AuthorProfile?> GetProfileAsync(Guid id, CancellationToken cancellationToken = default);
    Task<ProfileError?> UpdateMyProfileAsync(UpdateProfile update, CancellationToken cancellationToken = default);
}
