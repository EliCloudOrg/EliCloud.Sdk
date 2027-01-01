using System.Net.Http.Headers;
using EliCloud.Sdk.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EliCloud.Sdk.File;

/// <summary>
/// 文件服务（对外前缀 <c>/file</c>）的客户端。
/// </summary>
/// <remarks>
/// <para>scope：读要 <c>files:read</c>，写（上传 / PATCH / DELETE / grants）要 <c>files:write</c>。
/// 越权一律 <c>404 file_not_found</c>（不泄露存在性）；过期 <c>410 file_expired</c>。</para>
/// <para><c>public</c> 不是匿名：仍要有效令牌且含 <c>files:read</c>。永久文件（<c>ttl_seconds=0</c>）只能配 <c>visibility=public</c>。</para>
/// </remarks>
public sealed class FileClient
{
    private const string FilesPath = "v1/files";
    private const string MePath = "v1/me";

    private readonly EliCloudTransport _transport;
    private readonly Uri _baseAddress;

    public FileClient(HttpClient httpClient, EliCloudOptions options, ILogger<FileClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _baseAddress = options.FileBaseAddress;
        _transport = new EliCloudTransport(httpClient, options.Timeout, logger);
    }

    public FileClient(HttpClient httpClient, IOptions<EliCloudOptions> options, ILogger<FileClient>? logger = null)
        : this(httpClient, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger)
    {
    }

    /// <summary>健康检查地址（匿名，<c>GET /file/healthz</c>）。</summary>
    public Uri HealthEndpoint => new(_baseAddress, "healthz");

    /// <summary><c>POST /file/v1/files</c>：multipart <c>file</c> + 可选 <c>ttl_seconds</c>/<c>visibility</c>/<c>module</c>/<c>purpose</c>；201。</summary>
    /// <remarks>
    /// <c>TtlSeconds=0</c> 表示永久，服务端要求它必须与 <c>Visibility=public</c> 同给（否则 400）。
    /// 配额满时返回 <c>409 quota_exceeded</c>；对象存储不可用返回 <c>503 storage_unavailable</c>。
    /// </remarks>
    public async Task<FileObject> UploadAsync(string accessToken, FileUpload upload, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(upload);
        ArgumentException.ThrowIfNullOrEmpty(upload.FileName);
        ArgumentException.ThrowIfNullOrEmpty(upload.ContentType);
        ValidateVisibility(upload.Visibility, nameof(upload));

        var endpoint = new Uri(_baseAddress, FilesPath);
        var fields = new List<KeyValuePair<string, string?>>
        {
            new("ttl_seconds", upload.TtlSeconds?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("visibility", upload.Visibility),
            new("module", upload.Module),
            new("purpose", upload.Purpose),
        };
        var response = await _transport
            .SendMultipartAsync(HttpMethod.Post, endpoint, upload.Bytes, upload.ContentType, upload.FileName, accessToken, fields, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<FileObject>(response, endpoint);
    }

    /// <summary><c>GET /file/v1/files</c>：自己的文件列表 + 配额。</summary>
    /// <remarks>查询参数 <c>null</c> 表示用服务端默认值（limit=50, offset=0, status=active, sort=-created_at）。</remarks>
    public async Task<FileListResponse> ListAsync(string accessToken, FileListQuery? query = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ValidateVisibility(query?.Visibility, nameof(query));

        var endpoint = EliCloudQuery.Append(
            new Uri(_baseAddress, FilesPath),
            [
                new KeyValuePair<string, string?>("limit", query?.Limit?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string?>("offset", query?.Offset?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string?>("status", query?.Status),
                new KeyValuePair<string, string?>("module", query?.Module),
                new KeyValuePair<string, string?>("visibility", query?.Visibility),
                new KeyValuePair<string, string?>("sort", query?.Sort),
            ]);

        var response = await _transport
            .SendJsonAsync(HttpMethod.Get, endpoint, null, accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<FileListResponse>(response, endpoint);
    }

    /// <summary><c>GET /file/v1/files/summary</c>：自己的资源汇总。</summary>
    public async Task<FileSummary> GetSummaryAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);

        var endpoint = new Uri(_baseAddress, FilesPath + "/summary");
        var response = await _transport
            .SendJsonAsync(HttpMethod.Get, endpoint, null, accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<FileSummary>(response, endpoint);
    }

    /// <summary><c>GET /file/v1/files/{id}</c>：元数据（属主附带 grantees）。</summary>
    public async Task<FileObject> GetAsync(string accessToken, string fileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(fileId);

        var endpoint = FileEndpoint(fileId);
        var response = await _transport
            .SendJsonAsync(HttpMethod.Get, endpoint, null, accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<FileObject>(response, endpoint);
    }

    /// <summary><c>PATCH /file/v1/files/{id}</c>：<c>{"visibility": "public|private|protected"}</c>（仅属主）。</summary>
    public async Task<FileObject> SetVisibilityAsync(string accessToken, string fileId, string visibility, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(fileId);
        ArgumentException.ThrowIfNullOrEmpty(visibility);
        ValidateVisibility(visibility, nameof(visibility));

        var endpoint = FileEndpoint(fileId);
        var response = await _transport
            .SendJsonAsync(HttpMethod.Patch, endpoint, new VisibilityPatchRequest(visibility), accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<FileObject>(response, endpoint);
    }

    /// <summary><c>DELETE /file/v1/files/{id}</c>：仅属主；幂等。</summary>
    /// <remarks>已删除的文件再删一次返回 <see cref="FileDeleteResult.Changed"/> = <c>false</c>（不是 404）。</remarks>
    public async Task<FileDeleteResult> DeleteAsync(string accessToken, string fileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(fileId);

        var endpoint = FileEndpoint(fileId);
        var response = await _transport
            .SendJsonAsync(HttpMethod.Delete, endpoint, null, accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<FileDeleteResult>(response, endpoint);
    }

    /// <summary><c>GET /file/v1/files/{id}/content</c>：内容（代理模式流式转发；忽略 302 预签名跳转以外的重定向）。</summary>
    /// <remarks>
    /// 返回的 <see cref="FileContent.ETag"/> 是服务端给的带引号 sha256（可直接用于 <c>If-None-Match</c>）；
    /// 304 / Range 的条件请求不在本 SDK 里，需要时调用方自行带头。
    /// </remarks>
    /// <exception cref="EliCloudApiException">
    /// <c>file_not_found</c>（404）、<c>file_expired</c>（410）、<c>storage_unavailable</c>（503）。
    /// </exception>
    public async Task<FileContent> DownloadAsync(string accessToken, string fileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(fileId);

        var endpoint = new Uri(_baseAddress, FilesPath + "/" + Uri.EscapeDataString(fileId) + "/content");
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var response = await _transport.SendBinaryAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccess();

        var bytes = await response.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return new FileContent(
            bytes,
            response.ContentType ?? "application/octet-stream",
            response.Headers?.ETag?.Tag);
    }

    /// <summary><c>GET /file/v1/files/{id}/grants</c>：查看授权（仅属主，需写 scope）。</summary>
    public async Task<FileGrantListResponse> ListGrantsAsync(string accessToken, string fileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(fileId);

        var endpoint = new Uri(_baseAddress, GrantsPath(fileId));
        var response = await _transport
            .SendJsonAsync(HttpMethod.Get, endpoint, null, accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<FileGrantListResponse>(response, endpoint);
    }

    /// <summary><c>POST /file/v1/files/{id}/grants</c>：<c>{"grantee_sub": "..."}</c>；201 新建 / 200 已存在。</summary>
    /// <remarks>重复授权是幂等成功：<see cref="FileGrantResult.Created"/> 为 <c>false</c>。</remarks>
    public async Task<FileGrantResult> AddGrantAsync(string accessToken, string fileId, string granteeSub, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(fileId);
        ArgumentException.ThrowIfNullOrEmpty(granteeSub);

        var endpoint = new Uri(_baseAddress, GrantsPath(fileId));
        var response = await _transport
            .SendJsonAsync(HttpMethod.Post, endpoint, new GrantRequest(granteeSub), accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<FileGrantResult>(response, endpoint);
    }

    /// <summary><c>DELETE /file/v1/files/{id}/grants/{sub}</c>：撤销授权。</summary>
    public async Task<FileGrantRevokeResult> RevokeGrantAsync(string accessToken, string fileId, string granteeSub, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(fileId);
        ArgumentException.ThrowIfNullOrEmpty(granteeSub);

        var endpoint = new Uri(_baseAddress, GrantsPath(fileId) + "/" + Uri.EscapeDataString(granteeSub));
        var response = await _transport
            .SendJsonAsync(HttpMethod.Delete, endpoint, null, accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<FileGrantRevokeResult>(response, endpoint);
    }

    /// <summary><c>GET /file/v1/me</c>：当前令牌身份自检。</summary>
    public async Task<FileIdentity> GetIdentityAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);

        var endpoint = new Uri(_baseAddress, MePath);
        var response = await _transport
            .SendJsonAsync(HttpMethod.Get, endpoint, null, accessToken, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccess();

        return Deserialize<FileIdentity>(response, endpoint);
    }

    /// <summary><c>GET /file/healthz</c>：503 时仍解析成对象，由调用方看 <see cref="FileHealth.IsHealthy"/>。</summary>
    /// <remarks>数据库与对象存储任一不可用都会 503，但响应体是完整快照（status=<c>error</c> + checks）。</remarks>
    public async Task<FileHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        var response = await _transport
            .SendJsonAsync(HttpMethod.Get, HealthEndpoint, null, null, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode is not (200 or 503))
        {
            response.EnsureSuccess();
        }

        return Deserialize<FileHealth>(response, HealthEndpoint);
    }

    // ------------------------------------------------------------------ 内部

    private Uri FileEndpoint(string fileId)
        => new(_baseAddress, FilesPath + "/" + Uri.EscapeDataString(fileId));

    private static string GrantsPath(string fileId)
        => FilesPath + "/" + Uri.EscapeDataString(fileId) + "/grants";

    private static void ValidateVisibility(string? visibility, string paramName)
    {
        if (visibility is not null && !FileVisibilities.IsValid(visibility))
        {
            throw new ArgumentException(
                $"visibility 只允许 {string.Join(" / ", FileVisibilities.All)}。", paramName);
        }
    }

    private static T Deserialize<T>(EliCloudResponse response, Uri endpoint)
        => response.Deserialize<T>()
           ?? throw new EliCloudMalformedResponseException(
               $"响应不是合法的 JSON 对象：{endpoint}", endpoint, response.Body);

    private sealed record VisibilityPatchRequest(string Visibility);

    private sealed record GrantRequest(string GranteeSub);
}

/// <summary><c>EliCloudService.GetProvider("file").AsFile()</c>。</summary>
public static class FileServiceExtensions
{
    public static FileClient AsFile(this IEliCloudService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        service.RequireService(EliCloudServiceIds.File);
        return new FileClient(service.HttpClient, service.Options);
    }
}
