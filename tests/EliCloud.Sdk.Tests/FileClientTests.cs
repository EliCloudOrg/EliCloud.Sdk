using System.Net;
using System.Text;
using EliCloud.Sdk.File;
using EliCloud.Sdk.Tests.TestHttp;
using Xunit;

namespace EliCloud.Sdk.Tests;

/// <summary>文件服务（<c>/file/*</c>）的契约测试。</summary>
public sealed class FileClientTests
{
    private const string FileId = "f_abc123def456";

    private const string FileObjectJson = """
        {"id":"f_abc123def456","filename":"notes.txt","content_type":"text/plain","size_bytes":11,"sha256":"deadbeef",
         "status":"active","visibility":"public","created_at":"2026-12-01T00:00:00Z",
         "expires_at":null,"expires_in":null,"permanent":true,
         "content_path":"/file/v1/files/f_abc123def456/content",
         "module":"cli","purpose":"report","client_id":"elicloud-cli","ttl_seconds":0,
         "deleted_at":null,"expired_at":null,"grant_count":0,
         "permissions":{"owner":true,"visibility":"public","can_read":true,"can_write":true,
                        "can_delete":true,"can_grant":true,"grant_count":0}}
        """;

    // ---------------------------------------------------------------- 上传

    [Fact]
    public async Task Upload_PostsMultipartFileAndFormFields()
    {
        var handler = new CapturingHandler(_ => Stub.Json(FileObjectJson, HttpStatusCode.Created));

        var upload = new FileUpload(
            "notes.txt",
            Encoding.UTF8.GetBytes("hello world"),
            "text/plain",
            TtlSeconds: 0,
            Visibility: FileVisibilities.Public,
            Module: "cli",
            Purpose: "report");

        var file = await CreateClient(handler).UploadAsync("access-token", upload);

        var request = handler.Single();
        Assert.Equal("POST", request.Method);
        Assert.Equal("/file/v1/files", request.Path);
        Assert.True(request.IsMultipart);
        Assert.Equal("Bearer", request.Request.Headers.Authorization?.Scheme);
        Assert.Equal("Bearer", request.Request.Headers.Authorization?.Scheme);

        var filePart = request.Part("file");
        Assert.Equal("notes.txt", filePart.FileName);
        Assert.StartsWith("text/plain", filePart.ContentType, StringComparison.Ordinal);
        Assert.Equal("hello world", filePart.Content);
        Assert.Equal("0", request.Part("ttl_seconds").Content);
        Assert.Equal("public", request.Part("visibility").Content);
        Assert.Equal("cli", request.Part("module").Content);
        Assert.Equal("report", request.Part("purpose").Content);

        Assert.Equal(FileId, file.Id);
        Assert.True(file.Permanent);
        Assert.Null(file.ExpiresAt);
        Assert.True(file.Permissions!.Owner);
    }

    [Fact]
    public async Task Upload_OmitsOptionalFieldsWhenNull()
    {
        var handler = new CapturingHandler(_ => Stub.Json(FileObjectJson, HttpStatusCode.Created));

        await CreateClient(handler).UploadAsync(
            "token", new FileUpload("a.bin", new byte[] { 1 }, "application/octet-stream"));

        var request = handler.Single();
        var parts = request.MultipartParts();
        Assert.Single(parts, part => part.Name == "file");
        Assert.DoesNotContain(parts, part => part.Name == "ttl_seconds");
        Assert.DoesNotContain(parts, part => part.Name == "visibility");
        Assert.DoesNotContain(parts, part => part.Name == "module");
        Assert.DoesNotContain(parts, part => part.Name == "purpose");
    }

    [Fact]
    public async Task Upload_MapsFileTooLarge()
    {
        var handler = new CapturingHandler(_ => Stub.Error(
            HttpStatusCode.RequestEntityTooLarge, EliCloudErrorCodes.FileTooLarge, "文件超过上限"));

        var exception = await Assert.ThrowsAsync<EliCloudApiException>(
            () => CreateClient(handler).UploadAsync(
                "token", new FileUpload("big.bin", new byte[] { 1 }, "application/octet-stream")));

        Assert.Equal(EliCloudErrorCodes.FileTooLarge, exception.Error);
        Assert.Equal(413, exception.StatusCode);
    }

    [Fact]
    public async Task Upload_MapsStorageUnavailable()
    {
        // 对象存储不可达是 fail closed 的 503：绝不降级写本地。
        var handler = new CapturingHandler(_ => Stub.Error(
            HttpStatusCode.ServiceUnavailable, EliCloudErrorCodes.StorageUnavailable, "对象存储不可用"));

        var exception = await Assert.ThrowsAsync<EliCloudApiException>(
            () => CreateClient(handler).UploadAsync(
                "token", new FileUpload("a.bin", new byte[] { 1 }, "application/octet-stream")));

        Assert.Equal(EliCloudErrorCodes.StorageUnavailable, exception.Error);
        Assert.Equal(503, exception.StatusCode);
    }

    [Fact]
    public async Task Upload_RejectsInvalidVisibility()
    {
        var handler = new CapturingHandler(_ => Stub.Json("{}"));

        await Assert.ThrowsAsync<ArgumentException>(() => CreateClient(handler).UploadAsync(
            "token", new FileUpload("a.bin", new byte[] { 1 }, "application/octet-stream", Visibility: "internal")));

        Assert.Empty(handler.Captured);
    }

    [Fact]
    public async Task Upload_RejectsNullUpload()
    {
        var handler = new CapturingHandler(_ => Stub.Json("{}"));

        await Assert.ThrowsAsync<ArgumentNullException>(() => CreateClient(handler).UploadAsync("token", null!));
    }

    // ---------------------------------------------------------------- 列表

    [Fact]
    public async Task List_BuildsQueryFromNonNullFields()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            $$"""
            {"files":[{{FileObjectJson}}],"total":1,"limit":25,"offset":5,
             "quota":{"files":1,"bytes":11,"max_files":200,"max_bytes":1073741824,
                      "files_percent":0.5,"bytes_percent":0.0}
            }
            """));

        var query = new FileListQuery(
            Limit: 25,
            Offset: 5,
            Status: FileStatuses.All,
            Module: "userinfo",
            Visibility: FileVisibilities.Public,
            Sort: "size_bytes");

        var page = await CreateClient(handler).ListAsync("token", query);

        Assert.Contains("limit=25", handler.Single().Query, StringComparison.Ordinal);
        Assert.Contains("offset=5", handler.Single().Query, StringComparison.Ordinal);
        Assert.Contains("status=all", handler.Single().Query, StringComparison.Ordinal);
        Assert.Contains("module=userinfo", handler.Single().Query, StringComparison.Ordinal);
        Assert.Contains("visibility=public", handler.Single().Query, StringComparison.Ordinal);
        Assert.Contains("sort=size_bytes", handler.Single().Query, StringComparison.Ordinal);

        Assert.Equal(1, page.Total);
        Assert.Equal(25, page.Limit);
        Assert.Single(page.Files);
        Assert.Equal(200, page.Quota!.MaxFiles);
    }

    [Fact]
    public async Task List_DefaultQuerySendsNoQueryString()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            """{"files":[],"total":0,"limit":50,"offset":0,"quota":null}"""));

        await CreateClient(handler).ListAsync("token");

        Assert.Equal(string.Empty, handler.Single().Query);
    }

    [Fact]
    public async Task List_AcceptsNullQueryObject()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            """{"files":[],"total":0,"limit":50,"offset":0,"quota":null}"""));

        await CreateClient(handler).ListAsync("token", query: null);

        Assert.Equal(string.Empty, handler.Single().Query);
    }

    // ---------------------------------------------------------------- 汇总

    [Fact]
    public async Task GetSummary_ParsesGroupsAndQuota()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            """
            {"total_files":3,"total_bytes":1024,
             "by_status":{"active":2,"expired":1,"deleted":0},
             "by_visibility":{"private":{"files":1,"bytes":10},"public":{"files":1,"bytes":1000},"protected":{"files":0,"bytes":0}},
             "by_module":[{"module":"userinfo","files":1,"bytes":1000},{"module":null,"files":1,"bytes":10}],
             "quota":{"files":3,"bytes":1024,"max_files":200,"max_bytes":1073741824,"files_percent":1.5,"bytes_percent":0.0}}
            """));

        var summary = await CreateClient(handler).GetSummaryAsync("token");

        Assert.Equal("/file/v1/files/summary", handler.Single().Path);
        Assert.Equal(3, summary.TotalFiles);
        Assert.Equal(1024, summary.TotalBytes);
        Assert.Equal(2, summary.ByStatus["active"]);
        Assert.Equal(1000, summary.ByVisibility["public"].Bytes);
        Assert.Equal("userinfo", summary.ByModule[0].Module);
        Assert.Equal(200, summary.Quota!.MaxFiles);
    }

    // ---------------------------------------------------------------- 详情与写操作

    [Fact]
    public async Task Get_UsesFileIdInPath()
    {
        var handler = new CapturingHandler(_ => Stub.Json(FileObjectJson));

        var file = await CreateClient(handler).GetAsync("token", FileId);

        Assert.Equal("/file/v1/files/f_abc123def456", handler.Single().Path);
        Assert.Equal(FileId, file.Id);
    }

    [Fact]
    public async Task Get_EscapesFileId()
    {
        var handler = new CapturingHandler(_ => Stub.Json(FileObjectJson));

        await CreateClient(handler).GetAsync("token", "a/b");

        Assert.Equal("/file/v1/files/a%2Fb", handler.Single().Request.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task Get_MapsNotFoundWithoutLeakingExistence()
    {
        // 越权与不存在都返回同一个 404 file_not_found：调用方无法探测文件是否存在。
        var handler = new CapturingHandler(_ => Stub.Error(
            HttpStatusCode.NotFound, EliCloudErrorCodes.FileNotFound, "文件不存在或无权访问"));

        var exception = await Assert.ThrowsAsync<EliCloudApiException>(
            () => CreateClient(handler).GetAsync("token", "f_missing"));

        Assert.Equal(EliCloudErrorCodes.FileNotFound, exception.Error);
        Assert.Equal(404, exception.StatusCode);
    }

    [Fact]
    public async Task Get_MapsExpiredTo410()
    {
        var handler = new CapturingHandler(_ => Stub.Error(
            HttpStatusCode.Gone, EliCloudErrorCodes.FileExpired, "文件已过期"));

        var exception = await Assert.ThrowsAsync<EliCloudApiException>(
            () => CreateClient(handler).GetAsync("token", FileId));

        Assert.Equal(EliCloudErrorCodes.FileExpired, exception.Error);
        Assert.Equal(410, exception.StatusCode);
    }

    [Fact]
    public async Task SetVisibility_PatchesVisibilityField()
    {
        var handler = new CapturingHandler(_ => Stub.Json(FileObjectJson));

        var file = await CreateClient(handler).SetVisibilityAsync("token", FileId, FileVisibilities.Protected);

        var request = handler.Single();
        Assert.Equal("PATCH", request.Method);
        Assert.Equal("/file/v1/files/f_abc123def456", request.Path);
        Assert.Equal("protected", request.JsonFields()["visibility"]);
        Assert.Equal(FileId, file.Id);
    }

    [Fact]
    public async Task SetVisibility_RejectsInvalidVisibility()
    {
        var handler = new CapturingHandler(_ => Stub.Json("{}"));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            CreateClient(handler).SetVisibilityAsync("token", FileId, "internal"));
    }

    [Fact]
    public async Task Delete_ReturnsIdempotentResult()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            $$"""{"id":"{{FileId}}","status":"deleted","changed":false}"""));

        var result = await CreateClient(handler).DeleteAsync("token", FileId);

        Assert.Equal("DELETE", handler.Single().Method);
        Assert.Equal("deleted", result.Status);
        Assert.False(result.Changed);
    }

    // ---------------------------------------------------------------- 下载

    [Fact]
    public async Task Download_ReturnsBytesContentTypeAndEtag()
    {
        var bytes = Encoding.UTF8.GetBytes("file-content-bytes");
        var handler = new CapturingHandler(_ => Stub.Bytes(bytes, "application/pdf", etag: "\"deadbeef\""));

        var content = await CreateClient(handler).DownloadAsync("token", FileId);

        var request = handler.Single();
        Assert.Equal("GET", request.Method);
        Assert.Equal("/file/v1/files/f_abc123def456/content", request.Path);
        Assert.Equal("Bearer", request.Request.Headers.Authorization?.Scheme);

        Assert.Equal(bytes, content.Bytes);
        Assert.Equal("application/pdf", content.ContentType);
        Assert.Equal("\"deadbeef\"", content.ETag);
    }

    [Fact]
    public async Task Download_WithoutEtagHeaderReturnsNull()
    {
        var handler = new CapturingHandler(_ => Stub.Bytes(new byte[] { 9 }, "application/octet-stream"));

        var content = await CreateClient(handler).DownloadAsync("token", FileId);

        Assert.Equal(new byte[] { 9 }, content.Bytes);
        Assert.Null(content.ETag);
    }

    [Fact]
    public async Task Download_MapsNotFoundAndExpired()
    {
        var missing = new CapturingHandler(_ => Stub.Error(
            HttpStatusCode.NotFound, EliCloudErrorCodes.FileNotFound, "文件不存在或无权访问"));
        var missingException = await Assert.ThrowsAsync<EliCloudApiException>(
            () => CreateClient(missing).DownloadAsync("token", "f_missing"));
        Assert.Equal(EliCloudErrorCodes.FileNotFound, missingException.Error);

        var expired = new CapturingHandler(_ => Stub.Error(
            HttpStatusCode.Gone, EliCloudErrorCodes.FileExpired, "文件已过期"));
        var expiredException = await Assert.ThrowsAsync<EliCloudApiException>(
            () => CreateClient(expired).DownloadAsync("token", FileId));
        Assert.Equal(EliCloudErrorCodes.FileExpired, expiredException.Error);
        Assert.Equal(410, expiredException.StatusCode);
    }

    // ---------------------------------------------------------------- 授权

    [Fact]
    public async Task ListGrants_ParsesGrantList()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            """
            {"file_id":"f_abc123def456","visibility":"protected",
             "grants":[{"grantee_sub":"user_0002","created_at":"2026-12-02T00:00:00Z"}]}
            """));

        var grants = await CreateClient(handler).ListGrantsAsync("token", FileId);

        Assert.Equal("/file/v1/files/f_abc123def456/grants", handler.Single().Path);
        Assert.Equal("protected", grants.Visibility);
        Assert.Single(grants.Grants);
        Assert.Equal("user_0002", grants.Grants[0].GranteeSub);
    }

    [Fact]
    public async Task AddGrant_PostsGranteeSubAndReportsCreated()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            $$"""{"file_id":"{{FileId}}","grantee_sub":"user_0002","created_at":"2026-12-02T00:00:00Z","created":true}""",
            HttpStatusCode.Created));

        var grant = await CreateClient(handler).AddGrantAsync("token", FileId, "user_0002");

        var request = handler.Single();
        Assert.Equal("POST", request.Method);
        Assert.Equal("/file/v1/files/f_abc123def456/grants", request.Path);
        Assert.Equal("user_0002", request.JsonFields()["grantee_sub"]);
        Assert.True(grant.Created);
    }

    [Fact]
    public async Task AddGrant_IdempotentRepeatReturns200AndCreatedFalse()
    {
        // 重复授权是幂等成功：服务端 200 + created=false，不是 409。
        var handler = new CapturingHandler(_ => Stub.Json(
            $$"""{"file_id":"{{FileId}}","grantee_sub":"user_0002","created_at":null,"created":false}"""));

        var grant = await CreateClient(handler).AddGrantAsync("token", FileId, "user_0002");

        // created=false 对应服务端把响应码改回 200 的幂等路径。
        Assert.False(grant.Created);
        Assert.Equal(FileId, grant.FileId);
        Assert.Equal("user_0002", grant.GranteeSub);
        Assert.Null(grant.CreatedAt);
    }

    [Fact]
    public async Task RevokeGrant_DeletesGranteeAndReportsRemoved()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            $$"""{"file_id":"{{FileId}}","grantee_sub":"user_0002","removed":true}"""));

        var result = await CreateClient(handler).RevokeGrantAsync("token", FileId, "user_0002");

        Assert.Equal("/file/v1/files/f_abc123def456/grants/user_0002", handler.Single().Path);
        Assert.Equal("DELETE", handler.Single().Method);
        Assert.True(result.Removed);
    }

    [Fact]
    public async Task RevokeGrant_EscapesGranteeSub()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            """{"file_id":"f_x","grantee_sub":"a/b","removed":false}"""));

        await CreateClient(handler).RevokeGrantAsync("token", "f_x", "a/b");

        Assert.Equal("/file/v1/files/f_x/grants/a%2Fb", handler.Single().Request.RequestUri!.AbsolutePath);
    }

    // ---------------------------------------------------------------- 身份与健康

    [Fact]
    public async Task GetIdentity_ParsesIssuerAndAudience()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            """
            {"sub":"user_0001","username":"alice","scope":"openid files:read",
             "issuer":"https://elicloud.test/auth","audience":"elicloud-services"}
            """));

        var identity = await CreateClient(handler).GetIdentityAsync("token");

        Assert.Equal("/file/v1/me", handler.Single().Path);
        Assert.Equal("user_0001", identity.Sub);
        Assert.Equal("https://elicloud.test/auth", identity.Issuer);
        Assert.Equal("elicloud-services", identity.Audience);
    }

    [Fact]
    public async Task Health_OkPayloadIsParsed()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            """
            {"status":"ok","version":"1.0.0","download_mode":"proxy",
             "checks":{"database":{"ok":true},"storage":{"ok":true},"quota":{"used_bytes":1,"limit_bytes":2,"percent":50.0,"warning":false}}}
            """));

        var health = await CreateClient(handler).GetHealthAsync();

        Assert.Equal("/file/healthz", handler.Single().Path);
        Assert.True(health.IsHealthy);
        Assert.Equal("proxy", health.DownloadMode);
        Assert.True(health.Checks!.Value.GetProperty("storage").GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Health_DegradedIs503ButStillParsedNotThrown()
    {
        // 数据库或存储挂掉 → 503，但响应体是完整快照；与 mc 一致，不把 503 当异常。
        var handler = new CapturingHandler(_ => Stub.Json(
            """
            {"status":"error","version":"1.0.0","download_mode":"proxy",
             "checks":{"database":{"ok":true},"storage":{"ok":false,"error":"连接超时"}}}
            """,
            HttpStatusCode.ServiceUnavailable));

        var health = await CreateClient(handler).GetHealthAsync();

        Assert.False(health.IsHealthy);
        Assert.Equal("error", health.Status);
        Assert.Equal("连接超时", health.Checks!.Value.GetProperty("storage").GetProperty("error").GetString());
    }

    [Fact]
    public async Task Health_UnexpectedStatusThrows()
    {
        var handler = new CapturingHandler(_ => Stub.Error(HttpStatusCode.Forbidden, EliCloudErrorCodes.Forbidden));

        await Assert.ThrowsAsync<EliCloudApiException>(() => CreateClient(handler).GetHealthAsync());
    }

    private static FileClient CreateClient(CapturingHandler handler)
        => new(TestOptions.HttpClient(handler), TestOptions.Create());
}
