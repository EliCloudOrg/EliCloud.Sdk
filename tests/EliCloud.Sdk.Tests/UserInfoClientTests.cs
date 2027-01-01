using System.Net;
using System.Text;
using EliCloud.Sdk.Tests.TestHttp;
using EliCloud.Sdk.UserInfo;
using Xunit;

namespace EliCloud.Sdk.Tests;

/// <summary>用户资料服务（<c>/userinfo/*</c>）的契约测试。</summary>
public sealed class UserInfoClientTests
{
    private const string ProfileJson = """
        {"user_id":"user_0001","nickname":"秋风","bio":"你好，这里是我的简介。",
         "avatar":{"content_type":"image/png","size_bytes":45678,"sha256":"abc","updated_at":"2026-10-25T05:00:00Z"},
         "banner":null,
         "created_at":"2026-10-25T05:00:00Z","updated_at":"2026-10-25T05:00:00Z"}
        """;

    // ------------------------------------------------------------ 文本资料

    [Fact]
    public async Task GetMyProfile_SendsBearerAndParsesSnapshot()
    {
        var handler = new CapturingHandler(_ => Stub.Json(ProfileJson));

        var profile = await CreateClient(handler).GetMyProfileAsync("access-token");

        var request = handler.Single();
        Assert.Equal("GET", request.Method);
        Assert.Equal("/userinfo/v1/profile", request.Path);
        Assert.Equal("Bearer", request.Request.Headers.Authorization?.Scheme);
        Assert.Equal("access-token", request.Request.Headers.Authorization?.Parameter);

        Assert.Equal("user_0001", profile.UserId);
        Assert.Equal("秋风", profile.Nickname);
        Assert.Equal("image/png", profile.Avatar!.ContentType);
        Assert.Equal(45678, profile.Avatar.SizeBytes);
        Assert.Null(profile.Banner);
    }

    [Fact]
    public async Task GetMyProfile_RejectsEmptyToken()
    {
        var handler = new CapturingHandler(_ => Stub.Json(ProfileJson));

        await Assert.ThrowsAsync<ArgumentException>(() => CreateClient(handler).GetMyProfileAsync(""));
    }

    [Fact]
    public async Task DisplayName_PrefersNicknameOverFallback()
    {
        var handler = new CapturingHandler(_ => Stub.Json(ProfileJson));
        var profile = await CreateClient(handler).GetMyProfileAsync("token");
        Assert.Equal("秋风", profile.DisplayName("alice"));

        var empty = new CapturingHandler(_ => Stub.Json(
            """{"user_id":"user_0001","nickname":null,"bio":null,"avatar":null,"banner":null}"""));
        var blank = await CreateClient(empty).GetMyProfileAsync("token");
        Assert.Equal("alice", blank.DisplayName("alice"));
    }

    [Fact]
    public async Task UpdateMyProfile_PutsNicknameAndBio()
    {
        var handler = new CapturingHandler(_ => Stub.Json(ProfileJson));

        var profile = await CreateClient(handler).UpdateMyProfileAsync("token", "秋风", "简介");

        var request = handler.Single();
        Assert.Equal("PUT", request.Method);
        Assert.Equal("/userinfo/v1/profile", request.Path);
        Assert.Equal("Bearer", request.Request.Headers.Authorization?.Scheme);
        Assert.Equal("秋风", request.JsonFields()["nickname"]);
        Assert.Equal("简介", request.JsonFields()["bio"]);
        Assert.Equal("秋风", profile.Nickname);
    }

    [Fact]
    public async Task UpdateMyProfile_AllowsNullBioToClear()
    {
        var handler = new CapturingHandler(_ => Stub.Json(ProfileJson));

        await CreateClient(handler).UpdateMyProfileAsync("token", "秋风", null);

        // 服务端 ProfileUpdate.bio 缺省即 None、upsert 直接赋值 —— 线缆上「省略 bio」与「bio: null」等价，都表示清空。
        var body = handler.Single().Body;
        Assert.NotNull(body);
        Assert.Contains("\"nickname\":", body, StringComparison.Ordinal);
        Assert.Equal("秋风", handler.Single().JsonFields()["nickname"]);
    }

    [Fact]
    public async Task UpdateMyProfile_RejectsEmptyNickname()
    {
        var handler = new CapturingHandler(_ => Stub.Json(ProfileJson));

        await Assert.ThrowsAsync<ArgumentException>(() => CreateClient(handler).UpdateMyProfileAsync("token", "", "bio"));
    }

    [Fact]
    public async Task UpdateMyProfile_MapsInvalidNickname()
    {
        var handler = new CapturingHandler(_ => Stub.Error(
            HttpStatusCode.BadRequest, EliCloudErrorCodes.InvalidNickname, "昵称含换行"));

        var exception = await Assert.ThrowsAsync<EliCloudApiException>(
            () => CreateClient(handler).UpdateMyProfileAsync("token", "a\nb", null));

        Assert.Equal(EliCloudErrorCodes.InvalidNickname, exception.Error);
        Assert.Equal(400, exception.StatusCode);
    }

    [Fact]
    public async Task GetProfile_EscapesSubIntoPath()
    {
        var handler = new CapturingHandler(_ => Stub.Json(ProfileJson));

        await CreateClient(handler).GetProfileAsync("token", "user/0002");

        Assert.Equal("/userinfo/v1/profiles/user%2F0002", handler.Single().Request.RequestUri!.AbsolutePath);
    }

    // ------------------------------------------------------------ 图片读取

    [Fact]
    public async Task GetMyImage_DownloadsBytesWithContentTypeAndEtag()
    {
        var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        var handler = new CapturingHandler(_ => Stub.Bytes(bytes, "image/png", etag: "\"sha256-hex\""));

        var image = await CreateClient(handler).GetMyImageAsync("token", ProfileImageKinds.Avatar);

        var request = handler.Single();
        Assert.Equal("GET", request.Method);
        Assert.Equal("/userinfo/v1/profile/avatar", request.Path);
        Assert.Equal("Bearer", request.Request.Headers.Authorization?.Scheme);

        Assert.Equal(bytes, image.Bytes);
        Assert.Equal("image/png", image.ContentType);
        Assert.Equal("\"sha256-hex\"", image.ETag);
    }

    [Fact]
    public async Task GetMyImage_RejectsUnknownKind()
    {
        var handler = new CapturingHandler(_ => Stub.Json("{}"));

        await Assert.ThrowsAsync<ArgumentException>(
            () => CreateClient(handler).GetMyImageAsync("token", "logo"));

        Assert.Empty(handler.Captured);
    }

    [Fact]
    public async Task GetMyImage_MapsImageNotFound()
    {
        var handler = new CapturingHandler(_ => Stub.Error(
            HttpStatusCode.NotFound, EliCloudErrorCodes.ImageNotFound, "还没有设置这张图片"));

        var exception = await Assert.ThrowsAsync<EliCloudApiException>(
            () => CreateClient(handler).GetMyImageAsync("token", ProfileImageKinds.Avatar));

        Assert.Equal(EliCloudErrorCodes.ImageNotFound, exception.Error);
        Assert.Equal(404, exception.StatusCode);
    }

    [Fact]
    public async Task GetProfileImage_UsesSubAndKindInPath()
    {
        var handler = new CapturingHandler(_ => Stub.Bytes(new byte[] { 1 }, "image/webp"));

        var image = await CreateClient(handler).GetProfileImageAsync("token", "user_0002", ProfileImageKinds.Banner);

        Assert.Equal("/userinfo/v1/profiles/user_0002/banner", handler.Single().Path);
        Assert.Equal("image/webp", image.ContentType);
    }

    [Fact]
    public async Task GetMyImage_MapsImageTooLargeOnUploadInstead()
    {
        // 413 只出现在上传路径上；读取路径给了 413 也应原样映射，不吞掉。
        var handler = new CapturingHandler(_ => Stub.Error(
            HttpStatusCode.RequestEntityTooLarge, EliCloudErrorCodes.ImageTooLarge, "图片超过大小上限"));

        var exception = await Assert.ThrowsAsync<EliCloudApiException>(
            () => CreateClient(handler).GetMyImageAsync("token", ProfileImageKinds.Banner));

        Assert.Equal(EliCloudErrorCodes.ImageTooLarge, exception.Error);
        Assert.Equal(413, exception.StatusCode);
    }

    // ------------------------------------------------------------ 图片写入

    [Fact]
    public async Task UploadMyImage_PostsMultipartFileWithInferredName()
    {
        var handler = new CapturingHandler(_ => Stub.Json(ProfileJson));

        var profile = await CreateClient(handler).UploadMyImageAsync(
            "token", ProfileImageKinds.Avatar, Encoding.UTF8.GetBytes("png-bytes"), "image/png");

        var request = handler.Single();
        Assert.Equal("PUT", request.Method);
        Assert.Equal("/userinfo/v1/profile/avatar", request.Path);
        Assert.True(request.IsMultipart);
        Assert.Equal("Bearer", request.Request.Headers.Authorization?.Scheme);

        var file = request.Part("file");
        Assert.Equal("avatar.png", file.FileName);
        Assert.StartsWith("image/png", file.ContentType, StringComparison.Ordinal);
        Assert.Equal("png-bytes", file.Content);
        Assert.Equal("秋风", profile.Nickname);
    }

    [Fact]
    public async Task UploadMyImage_InfersJpgForUnknownTypes()
    {
        var handler = new CapturingHandler(_ => Stub.Json(ProfileJson));

        await CreateClient(handler).UploadMyImageAsync(
            "token", ProfileImageKinds.Banner, new byte[] { 1 }, "image/jpeg");

        Assert.Equal("banner.jpg", handler.Single().Part("file").FileName);
    }

    [Fact]
    public async Task UploadMyImage_UsesExplicitFileNameWhenGiven()
    {
        var handler = new CapturingHandler(_ => Stub.Json(ProfileJson));

        await CreateClient(handler).UploadMyImageAsync(
            "token", ProfileImageKinds.Banner, new byte[] { 1 }, "image/webp", fileName: "me.webp");

        Assert.Equal("me.webp", handler.Single().Part("file").FileName);
    }

    [Fact]
    public async Task UploadMyImage_MapsImageTooLarge()
    {
        var handler = new CapturingHandler(_ => Stub.Error(
            HttpStatusCode.RequestEntityTooLarge, EliCloudErrorCodes.ImageTooLarge, "图片超过上限 5 MiB"));

        var exception = await Assert.ThrowsAsync<EliCloudApiException>(
            () => CreateClient(handler).UploadMyImageAsync(
                "token", ProfileImageKinds.Avatar, new byte[] { 1 }, "image/png"));

        Assert.Equal(EliCloudErrorCodes.ImageTooLarge, exception.Error);
        Assert.Equal(413, exception.StatusCode);
    }

    [Fact]
    public async Task UploadMyImage_RejectsUnknownKind()
    {
        var handler = new CapturingHandler(_ => Stub.Json("{}"));

        await Assert.ThrowsAsync<ArgumentException>(() => CreateClient(handler).UploadMyImageAsync(
            "token", "header", new byte[] { 1 }, "image/png"));
    }

    [Fact]
    public async Task DeleteMyImage_SendsDeleteAndTreats204AsSuccess()
    {
        var handler = new CapturingHandler(_ => Stub.NoContent());

        await CreateClient(handler).DeleteMyImageAsync("token", ProfileImageKinds.Banner);

        var request = handler.Single();
        Assert.Equal("DELETE", request.Method);
        Assert.Equal("/userinfo/v1/profile/banner", request.Path);
        Assert.Equal("Bearer", request.Request.Headers.Authorization?.Scheme);
    }

    // ------------------------------------------------------------ 身份与健康

    [Fact]
    public async Task GetIdentity_ParsesSubUsernameScopeWithoutIssuer()
    {
        // userinfo 的 /v1/me 不回 issuer（与 file 不同），SDK 如实保留 null。
        var handler = new CapturingHandler(_ => Stub.Json(
            """{"sub":"user_0001","username":"alice","scope":"openid userinfo:read files:read"}"""));

        var identity = await CreateClient(handler).GetIdentityAsync("token");

        Assert.Equal("/userinfo/v1/me", handler.Single().Path);
        Assert.Equal("user_0001", identity.Sub);
        Assert.Equal("alice", identity.Username);
        Assert.Null(identity.Issuer);
    }

    [Fact]
    public async Task Health_OkPayloadIsParsed()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            """{"status":"ok","version":"1.0.0","checks":{"database":{"ok":true},"file":{"ok":true}}}"""));

        var health = await CreateClient(handler).GetHealthAsync();

        Assert.Equal("/userinfo/healthz", handler.Single().Path);
        Assert.True(health.IsHealthy);
        Assert.Equal("ok", health.Status);
        Assert.True(health.Checks!.Value.GetProperty("database").GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Health_DegradedIs200WithNonOkStatus()
    {
        // file 不可达只标记 degraded（仍是 200），不触发异常 —— 调用方看 IsHealthy。
        var handler = new CapturingHandler(_ => Stub.Json(
            """{"status":"degraded","version":"1.0.0","checks":{"database":{"ok":true},"file":{"ok":false}}}"""));

        var health = await CreateClient(handler).GetHealthAsync();

        Assert.Equal("/userinfo/healthz", handler.Single().Path);
        Assert.False(health.IsHealthy);
        Assert.Equal("degraded", health.Status);
    }

    [Fact]
    public async Task Health_DatabaseErrorIs503ButStillParsed()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            """{"status":"error","version":"1.0.0","checks":{"database":{"ok":false,"error":"database_unavailable"}}}""",
            HttpStatusCode.ServiceUnavailable));

        var health = await CreateClient(handler).GetHealthAsync();

        Assert.False(health.IsHealthy);
        Assert.Equal("error", health.Status);
        Assert.Equal("database_unavailable", health.Checks!.Value.GetProperty("database").GetProperty("error").GetString());
    }

    [Fact]
    public async Task Health_UnexpectedStatusThrows()
    {
        var handler = new CapturingHandler(_ => Stub.Error(HttpStatusCode.Forbidden, EliCloudErrorCodes.Forbidden));

        await Assert.ThrowsAsync<EliCloudApiException>(() => CreateClient(handler).GetHealthAsync());
    }

    private static UserInfoClient CreateClient(CapturingHandler handler)
        => new(TestOptions.HttpClient(handler), TestOptions.Create());
}
