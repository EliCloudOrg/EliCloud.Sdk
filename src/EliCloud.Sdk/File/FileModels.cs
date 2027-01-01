using System.Text.Json;

namespace EliCloud.Sdk.File;

/// <summary>file 服务的可见性取值。</summary>
public static class FileVisibilities
{
    public const string Private = "private";
    public const string Public = "public";
    public const string Protected = "protected";

    public static readonly string[] All = [Private, Public, Protected];

    public static bool IsValid(string? value) => value is Private or Public or Protected;
}

/// <summary>file 服务对外真实状态（过期即时生效，不等清理器）。</summary>
public static class FileStatuses
{
    public const string Active = "active";
    public const string Expired = "expired";
    public const string Deleted = "deleted";

    /// <summary>列表接口 <c>?status=</c> 另接受 <c>all</c>。</summary>
    public const string All = "all";
}

/// <summary>一条授权记录（protected 文件按 sub 授权）。</summary>
public sealed record FileGrant(string GranteeSub, string CreatedAt);

/// <summary>当前调用方视角的权限快照。</summary>
public sealed record FilePermissions(
    bool Owner,
    string? Visibility,
    bool CanRead,
    bool CanWrite,
    bool CanDelete,
    bool CanGrant,
    int GrantCount,
    IReadOnlyList<FileGrant>? Grantees = null);

/// <summary>每用户配额（只把「仍然有效」的文件算进去）。</summary>
public sealed record FileQuota(
    int Files,
    long Bytes,
    int MaxFiles,
    long MaxBytes,
    double FilesPercent,
    double BytesPercent);

/// <summary>
/// file 服务的一个文件对象（<c>to_public_dict</c> 的逐键映射）。
/// 永久文件 <c>ExpiresAt</c>/<c>ExpiresIn</c> 为 <c>null</c>、<c>Permanent=true</c>。
/// </summary>
public sealed record FileObject(
    string Id,
    string Filename,
    string ContentType,
    long SizeBytes,
    string Sha256,
    string Status,
    string Visibility,
    string CreatedAt,
    string? ExpiresAt,
    long? ExpiresIn,
    bool Permanent,
    string ContentPath,
    string? Module,
    string? Purpose,
    string? ClientId,
    long? TtlSeconds,
    string? DeletedAt,
    string? ExpiredAt,
    int? GrantCount = null,
    FilePermissions? Permissions = null);

/// <summary><c>GET /file/v1/files</c> 的响应。</summary>
public sealed record FileListResponse(
    IReadOnlyList<FileObject> Files,
    int Total,
    int Limit,
    int Offset,
    FileQuota? Quota);

/// <summary>summary 里的一组用量。</summary>
public sealed record FileUsageGroup(int Files, long Bytes);

/// <summary>summary 里按上传方模块的分组。</summary>
public sealed record FileModuleUsage(string Module, int Files, long Bytes);

/// <summary><c>GET /file/v1/files/summary</c>：自己的资源汇总。</summary>
public sealed record FileSummary(
    int TotalFiles,
    long TotalBytes,
    Dictionary<string, int> ByStatus,
    Dictionary<string, FileUsageGroup> ByVisibility,
    IReadOnlyList<FileModuleUsage> ByModule,
    FileQuota? Quota);

/// <summary><c>GET /file/v1/files/{id}/grants</c>。</summary>
public sealed record FileGrantListResponse(string FileId, string Visibility, IReadOnlyList<FileGrant> Grants);

/// <summary><c>POST /file/v1/files/{id}/grants</c>：201 新建 / 200 已存在。</summary>
public sealed record FileGrantResult(string FileId, string GranteeSub, string? CreatedAt, bool Created);

/// <summary><c>DELETE /file/v1/files/{id}/grants/{sub}</c>。</summary>
public sealed record FileGrantRevokeResult(string FileId, string GranteeSub, bool Removed);

/// <summary><c>DELETE /file/v1/files/{id}</c>（幂等）。</summary>
public sealed record FileDeleteResult(string Id, string Status, bool Changed);

/// <summary><c>GET /file/v1/me</c>：当前令牌身份自检。</summary>
public sealed record FileIdentity(string Sub, string? Username, string? Scope, string? Issuer, string? Audience);

/// <summary><c>GET /file/healthz</c>：数据库 + 存储探活；不健康 503 仍返回完整响应体。</summary>
public sealed record FileHealth(
    string Status,
    string? Version,
    string? DownloadMode,
    JsonElement? Checks)
{
    public bool IsHealthy => string.Equals(Status, "ok", StringComparison.OrdinalIgnoreCase);
}

/// <summary>下载到的内容。</summary>
public sealed record FileContent(byte[] Bytes, string ContentType, string? ETag);

/// <summary>列表查询参数；<c>null</c> 表示用服务端默认值（limit=50, offset=0, status=active, sort=-created_at）。</summary>
public sealed record FileListQuery(
    int? Limit = null,
    int? Offset = null,
    string? Status = null,
    string? Module = null,
    string? Visibility = null,
    string? Sort = null);

/// <summary>上传请求。<c>TtlSeconds=0</c> 表示永久（仅允许 <c>Visibility=public</c>）。</summary>
public sealed record FileUpload(
    string FileName,
    byte[] Bytes,
    string ContentType,
    long? TtlSeconds = null,
    string? Visibility = null,
    string? Module = null,
    string? Purpose = null);
