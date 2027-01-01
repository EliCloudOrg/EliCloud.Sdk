using System.Net.Http.Headers;
using EliCloud.Sdk.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EliCloud.Sdk.UserInfo;

/// <summary>
/// 用户资料服务（对外前缀 <c>/userinfo</c>）的客户端。
/// </summary>
/// <remarks>
/// <para>昵称/简介在 userinfo 自己的库里；头像/头图由它代理 file 服务保存（固定 public + 永久），
/// 调用方**不直连 file**、不落盘图片字节。</para>
/// <para>scope：读要 <c>userinfo:read</c>，写/上传要 <c>userinfo:write</c>，读写图片另需 <c>files:read</c> / <c>files:write</c>。</para>
/// </remarks>
public sealed class UserInfoClient
{
    private const string ProfilePath = "v1/profile";
    private const string ProfilesPath = "v1/profiles";
    private const string MePath = "v1/me";

    private readonly EliCloudTransport _transport;
    private readonly Uri _baseAddress;

    public UserInfoClient(HttpClient httpClient, EliCloudOptions options, ILogger<UserInfoClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _baseAddress = options.UserInfoBaseAddress;
        _transport = new EliCloudTransport(httpClient, options.Timeout, logger);
    }

    public UserInfoClient(HttpClient httpClient, IOptions<EliCloudOptions> options, ILogger<UserInfoClient>? logger = null)
        : this(httpClient, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger)
    {
    }

    /// <summary>健康检查地址（匿名，<c>GET /userinfo/healthz</c>）。</summary>
    public Uri HealthEndpoint => new(_baseAddress, "healthz");

    /// <summary><c>GET /userinfo/v1/profile</c>：自己的资料；没有记录时字段为 null。</summary>
    public async Task<UserProfile> GetMyProfileAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);

        var endpoint = new Uri(_baseAddress, ProfilePath);
        var response = await _transport
            .SendJsonAsync(HttpMethod.Get, endpoint, null, accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<UserProfile>(response, endpoint);
    }

    /// <summary><c>PUT /userinfo/v1/profile</c>：全量更新昵称 + 简介（bio 为 null 表示清空）。</summary>
    /// <exception cref="EliCloudApiException">
    /// <c>invalid_nickname</c>（昵称空、过长、含控制字符/换行）、<c>invalid_bio</c>（简介过长、含控制字符）。
    /// </exception>
    public async Task<UserProfile> UpdateMyProfileAsync(string accessToken, string nickname, string? bio, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(nickname);

        var endpoint = new Uri(_baseAddress, ProfilePath);
        var response = await _transport
            .SendJsonAsync(HttpMethod.Put, endpoint, new ProfileUpdateRequest(nickname, bio), accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<UserProfile>(response, endpoint);
    }

    /// <summary><c>GET /userinfo/v1/profiles/{sub}</c>：其他已登录用户的公开资料。</summary>
    /// <exception cref="EliCloudApiException"><c>profile_not_found</c>（按 sub 查不到资料，404）。</exception>
    public async Task<UserProfile> GetProfileAsync(string accessToken, string sub, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(sub);

        var endpoint = new Uri(_baseAddress, $"{ProfilesPath}/{Uri.EscapeDataString(sub)}");
        var response = await _transport
            .SendJsonAsync(HttpMethod.Get, endpoint, null, accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<UserProfile>(response, endpoint);
    }

    /// <summary><c>GET /userinfo/v1/profile/{kind}</c>：自己的头像/头图字节。</summary>
    /// <exception cref="EliCloudApiException"><c>image_not_found</c>（没设置该图片，404）。</exception>
    public async Task<ProfileImage> GetMyImageAsync(string accessToken, string kind, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ValidateKind(kind);

        var endpoint = new Uri(_baseAddress, $"{ProfilePath}/{kind}");
        var response = await SendImageGetAsync(endpoint, accessToken, cancellationToken).ConfigureAwait(false);
        return await ToProfileImageAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>GET /userinfo/v1/profiles/{sub}/{kind}</c>：他人的 public 头像/头图。</summary>
    /// <exception cref="EliCloudApiException"><c>image_not_found</c>（404）。</exception>
    public async Task<ProfileImage> GetProfileImageAsync(string accessToken, string sub, string kind, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(sub);
        ValidateKind(kind);

        var endpoint = new Uri(_baseAddress, $"{ProfilesPath}/{Uri.EscapeDataString(sub)}/{kind}");
        var response = await SendImageGetAsync(endpoint, accessToken, cancellationToken).ConfigureAwait(false);
        return await ToProfileImageAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>PUT /userinfo/v1/profile/{kind}</c>：multipart 字段 <c>file</c>，替换头像/头图；返回更新后的资料。
    /// </summary>
    /// <param name="accessToken">带 <c>userinfo:write</c> + <c>files:write</c> scope 的 access token。</param>
    /// <param name="kind">图片种类：<c>avatar</c>（头像，上限 5 MiB）或 <c>banner</c>（头图，上限 10 MiB）。</param>
    /// <param name="bytes">图片字节（PNG / JPEG / WebP，服务端按文件头嗅探真实类型）。</param>
    /// <param name="contentType">图片的媒体类型，如 <c>image/png</c>。</param>
    /// <param name="fileName">
    /// 上传用的文件名；<c>null</c> 时按 <c>{kind}.{扩展名}</c> 推断（png/webp 按类型，其余一律 jpg）。
    /// 服务端用文件头嗅探真实类型，这个名字只是传输占位。
    /// </param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <exception cref="EliCloudApiException">
    /// <c>unsupported_image_type</c> / <c>invalid_image</c>（400）、<c>image_quota_exceeded</c>（409）、
    /// <c>image_too_large</c>（413，头像 5 MiB / 头图 10 MiB）、<c>file_service_unavailable</c>（503）。
    /// </exception>
    public async Task<UserProfile> UploadMyImageAsync(string accessToken, string kind, byte[] bytes, string contentType, string? fileName = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ValidateKind(kind);
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentException.ThrowIfNullOrEmpty(contentType);

        var endpoint = new Uri(_baseAddress, $"{ProfilePath}/{kind}");
        var uploadName = fileName ?? $"{kind}.{ExtensionFor(contentType)}";
        var response = await _transport
            .SendMultipartAsync(HttpMethod.Put, endpoint, bytes, contentType, uploadName, accessToken, null, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<UserProfile>(response, endpoint);
    }

    /// <summary><c>DELETE /userinfo/v1/profile/{kind}</c>：删除头像/头图（幂等）。</summary>
    public async Task DeleteMyImageAsync(string accessToken, string kind, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ValidateKind(kind);

        var endpoint = new Uri(_baseAddress, $"{ProfilePath}/{kind}");
        var response = await _transport
            .SendJsonAsync(HttpMethod.Delete, endpoint, null, accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();
    }

    /// <summary><c>GET /userinfo/v1/me</c>：当前令牌身份自检。</summary>
    /// <remarks>服务端只回 <c>sub</c>/<c>username</c>/<c>scope</c>；<see cref="UserInfoIdentity.Issuer"/> 恒为 <c>null</c>。</remarks>
    public async Task<UserInfoIdentity> GetIdentityAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);

        var endpoint = new Uri(_baseAddress, MePath);
        var response = await _transport
            .SendJsonAsync(HttpMethod.Get, endpoint, null, accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<UserInfoIdentity>(response, endpoint);
    }

    /// <summary><c>GET /userinfo/healthz</c>：503（DB 不可用）时仍解析成对象，由调用方看 <see cref="UserInfoHealth.IsHealthy"/>。</summary>
    /// <remarks>200 表示 DB 正常（status 可能是 <c>ok</c> 或 <c>degraded</c>）；503 只在 DB 不可用（<c>error</c>）时出现。</remarks>
    public async Task<UserInfoHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        var response = await _transport
            .SendJsonAsync(HttpMethod.Get, HealthEndpoint, null, null, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode is not (200 or 503))
        {
            response.EnsureSuccess();
        }

        return Deserialize<UserInfoHealth>(response, HealthEndpoint);
    }

    // ------------------------------------------------------------------ 内部

    private async Task<EliCloudResponse> SendImageGetAsync(Uri endpoint, string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));

        var response = await _transport.SendBinaryAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccess();
        return response;
    }

    private static async Task<ProfileImage> ToProfileImageAsync(EliCloudResponse response, CancellationToken cancellationToken)
    {
        var bytes = await response.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return new ProfileImage(
            bytes,
            response.ContentType ?? "application/octet-stream",
            response.Headers?.ETag?.Tag);
    }

    private static void ValidateKind(string kind)
    {
        if (!ProfileImageKinds.IsValid(kind))
        {
            throw new ArgumentException(
                $"kind 只允许 {string.Join(" / ", ProfileImageKinds.All)}。", nameof(kind));
        }
    }

    private static string ExtensionFor(string contentType) => contentType switch
    {
        "image/png" => "png",
        "image/webp" => "webp",
        _ => "jpg",
    };

    private static T Deserialize<T>(EliCloudResponse response, Uri endpoint)
        => response.Deserialize<T>()
           ?? throw new EliCloudMalformedResponseException(
               $"响应不是合法的 JSON 对象：{endpoint}", endpoint, response.Body);

    private sealed record ProfileUpdateRequest(string Nickname, string? Bio);
}

/// <summary><c>EliCloudService.GetProvider("userinfo").AsUserInfo()</c>。</summary>
public static class UserInfoServiceExtensions
{
    public static UserInfoClient AsUserInfo(this IEliCloudService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        service.RequireService(EliCloudServiceIds.UserInfo);
        return new UserInfoClient(service.HttpClient, service.Options);
    }
}
