using System.Text.Json.Serialization;

namespace RedeNerd.Infrastructure.Providers.CurseForge;

/// <summary>
/// CurseForge's v1 payload, as documented for API clients.
///
/// The <c>data</c> envelope and the 1-based <c>pageIndex</c> are the two things most
/// likely to be got wrong by someone integrating from memory, so both are modelled
/// explicitly rather than papered over.
/// </summary>
internal sealed class CurseForgeResponse<T>
{
    public T? Data { get; set; }

    public CurseForgePagination? Pagination { get; set; }
}

internal sealed class CurseForgePagination
{
    public int Index { get; set; }

    public int PageSize { get; set; }

    public int ResultCount { get; set; }

    public int TotalCount { get; set; }
}

internal sealed class CurseForgeMod
{
    public int Id { get; set; }

    public int GameId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Slug { get; set; } = string.Empty;

    public CurseForgeLinks? Links { get; set; }

    public string? Summary { get; set; }

    public CurseForgeImage? Logo { get; set; }

    public CurseForgeLicense? License { get; set; }

    public long DownloadCount { get; set; }

    [JsonPropertyName("dateCreated")]
    public DateTimeOffset? DateCreated { get; set; }

    [JsonPropertyName("dateModified")]
    public DateTimeOffset? DateModified { get; set; }

    [JsonPropertyName("dateReleased")]
    public DateTimeOffset? DateReleased { get; set; }

    public IReadOnlyList<CurseForgeAuthor> Authors { get; set; } = [];

    public IReadOnlyList<CurseForgeClass> Classes { get; set; } = [];
}

internal sealed class CurseForgeLinks
{
    [JsonPropertyName("websiteUrl")]
    public string? WebsiteUrl { get; set; }

    [JsonPropertyName("issuesUrl")]
    public string? IssuesUrl { get; set; }

    [JsonPropertyName("sourceUrl")]
    public string? SourceUrl { get; set; }

    [JsonPropertyName("wikiUrl")]
    public string? WikiUrl { get; set; }
}

internal sealed class CurseForgeImage
{
    public string? Url { get; set; }

    [JsonPropertyName("thumbnailUrl")]
    public string? ThumbnailUrl { get; set; }
}

internal sealed class CurseForgeLicense
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Url { get; set; }
}

internal sealed class CurseForgeAuthor
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Url { get; set; }
}

internal sealed class CurseForgeClass
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
}

internal sealed class CurseForgeFile
{
    public int Id { get; set; }

    public int GameId { get; set; }

    public int ModId { get; set; }

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }

    [JsonPropertyName("fileName")]
    public string? FileName { get; set; }

    [JsonPropertyName("releaseType")]
    public int ReleaseType { get; set; }

    [JsonPropertyName("fileStatus")]
    public int FileStatus { get; set; }

    public IReadOnlyList<CurseForgeHash> Hashes { get; set; } = [];

    [JsonPropertyName("fileDate")]
    public DateTimeOffset? FileDate { get; set; }

    [JsonPropertyName("fileLength")]
    public long FileLength { get; set; }

    [JsonPropertyName("downloadCount")]
    public long DownloadCount { get; set; }

    [JsonPropertyName("downloadUrl")]
    public string? DownloadUrl { get; set; }

    [JsonPropertyName("gameVersions")]
    public IReadOnlyList<string> GameVersions { get; set; } = [];

    public IReadOnlyList<CurseForgeFileDependency> Dependencies { get; set; } = [];

    [JsonPropertyName("isAvailable")]
    public bool IsAvailable { get; set; }
}

internal sealed class CurseForgeHash
{
    /// <summary>1 = Sha1, 2 = Md5, 3 = Sha256, 4 = Sha512, as documented by the API.</summary>
    public int Algo { get; set; }

    public string? Value { get; set; }
}

internal sealed class CurseForgeFileDependency
{
    [JsonPropertyName("modId")]
    public int ModId { get; set; }

    /// <summary>1 = Embedded, 2 = Optional, 3 = Tool, 4 = Incompatible, 5 = Include.</summary>
    [JsonPropertyName("relationType")]
    public int RelationType { get; set; }
}
