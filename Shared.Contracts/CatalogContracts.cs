namespace Shared.Contracts;

public enum ProgramType { Native, Java, Python, Dotnet, Node, Web, Script }
public enum CatalogSort { New, Popular }

public sealed record CategoryDto(int Id, string Name);
public sealed record CatalogQuery(CatalogSort Sort, string Search = "", int? CategoryId = null, ProgramType? Type = null, int Page = 0);
public sealed record ProgramSummary(Guid Id, string Title, string Description, Guid AuthorId, string AuthorName,
    string Category, ProgramType Type, string Version, int Likes, long LaunchCount, DateTime PublishedAtUtc);
public sealed record CatalogPage(IReadOnlyList<ProgramSummary> Programs, bool HasNext);
public sealed record ProgramDetails(ProgramSummary Summary, IReadOnlyList<string> Tags, IReadOnlyList<string> Platforms, ProgramMedia? Media = null);
public sealed record AuthorProfile(Guid Id, string UserName, string Bio, int SubscriberCount,
    byte[]? Avatar, IReadOnlyList<ProgramSummary> Programs);
public sealed record UpdateProfile(string Bio, byte[]? Avatar);
public enum ProfileError { SessionExpired, BioTooLong, InvalidAvatar, ModeUnavailable }
