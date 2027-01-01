using System.Text.Json;

namespace EliCloud.Sdk.UserInfo;

/// <summary>userinfo 的图片种类（<c>/userinfo/v1/profile/{kind}</c> 里的 <c>kind</c>）。</summary>
public static class ProfileImageKinds
{
    /// <summary>头像。</summary>
    public const string Avatar = "avatar";

    /// <summary>头图。</summary>
    public const string Banner = "banner";

    /// <summary>全部取值。</summary>
    public static readonly string[] All = [Avatar, Banner];

    /// <summary>是否是合法的 kind。</summary>
    public static bool IsValid(string? kind) =>
        kind is Avatar or Banner;
}

/// <summary>一张资料图片的元数据（字节在 file 服务里，由 userinfo 代理）。</summary>
public sealed record ProfileImageInfo(
    string ContentType,
    long SizeBytes,
    string Sha256,
    string UpdatedAt);

/// <summary>
/// 个人资料快照。字段与 <c>userinfo</c> 的 JSON 一一对应（snake_case）；
/// 没有记录时服务端也返回 200，各字段为 <c>null</c>。
/// </summary>
public sealed record UserProfile(
    string UserId,
    string? Nickname,
    string? Bio,
    ProfileImageInfo? Avatar,
    ProfileImageInfo? Banner,
    string? CreatedAt,
    string? UpdatedAt)
{
    /// <summary>展示名：优先昵称，其次用调用方给的兜底（通常是 SSO 用户名）。</summary>
    public string DisplayName(string fallback) =>
        string.IsNullOrWhiteSpace(Nickname) ? fallback : Nickname;
}

/// <summary>一张图片的字节与媒体类型（来自 userinfo 的代理接口）。</summary>
public sealed record ProfileImage(byte[] Bytes, string ContentType, string? ETag);

/// <summary><c>GET /userinfo/v1/me</c>：当前令牌身份自检。</summary>
public sealed record UserInfoIdentity(string Sub, string? Username, string? Scope, string? Issuer);

/// <summary><c>GET /userinfo/healthz</c>：DB 必检；file 不可达只标记 degraded（503 仍返回完整响应体）。</summary>
public sealed record UserInfoHealth(
    string Status,
    string? Version,
    JsonElement? Checks)
{
    /// <summary>只有 <c>status == "ok"</c> 才算健康。</summary>
    public bool IsHealthy => string.Equals(Status, "ok", StringComparison.OrdinalIgnoreCase);
}
