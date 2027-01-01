using System.Net;
using EliCloud.Sdk.Email;
using EliCloud.Sdk.Tests.TestHttp;
using Xunit;

namespace EliCloud.Sdk.Tests;

/// <summary>邮件服务（<c>/email/*</c>，用户只碰确认链接）的契约测试。</summary>
public sealed class EmailClientTests
{
    // ------------------------------------------------------------ 确认链接

    [Fact]
    public async Task Confirm_SendsTokenInQueryWithoutBearer()
    {
        var handler = new CapturingHandler(_ => Stub.Text("邮箱确认成功，请回到 EliCloud 桌面客户端继续。"));

        var result = await CreateClient(handler).ConfirmAsync("tok_123");

        var request = handler.Single();
        Assert.Equal("GET", request.Method);
        Assert.Equal("/email/v1/confirm", request.Path);
        Assert.Contains("token=tok_123", request.Query, StringComparison.Ordinal);
        Assert.Null(request.Request.Headers.Authorization);

        Assert.Equal(200, result.StatusCode);
        Assert.True(result.IsSuccess);
        Assert.Contains("邮箱确认成功", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Confirm_EscapesToken()
    {
        var handler = new CapturingHandler(_ => Stub.Text("该链接已处理。"));

        await CreateClient(handler).ConfirmAsync("a+b/c");

        // a+b/c → a%2Bb%2Fc（+ 不应被当成空格丢进服务端）
        Assert.Contains("token=a%2Bb%2Fc", handler.Single().Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Confirm_RejectsEmptyToken()
    {
        var handler = new CapturingHandler(_ => Stub.Text("缺少确认令牌。"));

        await Assert.ThrowsAsync<ArgumentException>(() => CreateClient(handler).ConfirmAsync(""));
        Assert.Empty(handler.Captured);
    }

    [Fact]
    public async Task Confirm_Non2xxDoesNotThrowAndKeepsMessage()
    {
        // 链接过期/无效是用户要看的结果，不是异常：410 原样带回。
        var handler = new CapturingHandler(_ => Stub.Text("确认链接无效或已过期。", HttpStatusCode.Gone));

        var result = await CreateClient(handler).ConfirmAsync("expired-token");

        Assert.Equal(410, result.StatusCode);
        Assert.False(result.IsSuccess);
        Assert.Equal("确认链接无效或已过期。", result.Message);
    }

    [Fact]
    public async Task Confirm_RateLimitedAlsoReturnsInsteadOfThrowing()
    {
        // 限流响应也是纯文本（带 Retry-After 头），同样不抛。
        var handler = new CapturingHandler(_ =>
        {
            var response = Stub.Text("请求过于频繁，请稍后再试。", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(61));
            return response;
        });

        var result = await CreateClient(handler).ConfirmAsync("tok");

        Assert.Equal(429, result.StatusCode);
        Assert.False(result.IsSuccess);
        Assert.Contains("请求过于频繁", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Confirm_TrimsTrailingWhitespaceFromPlainText()
    {
        var handler = new CapturingHandler(_ => Stub.Text("邮件发送失败，请回到客户端重新发起。\n"));

        var result = await CreateClient(handler).ConfirmAsync("tok");

        Assert.Equal("邮件发送失败，请回到客户端重新发起。", result.Message);
    }

    [Fact]
    public async Task Confirm_EmptyBodyYieldsEmptyMessage()
    {
        var handler = new CapturingHandler(_ => Stub.Text("", HttpStatusCode.InternalServerError));

        var result = await CreateClient(handler).ConfirmAsync("tok");

        Assert.Equal(500, result.StatusCode);
        Assert.False(result.IsSuccess);
        Assert.Equal(string.Empty, result.Message);
    }

    // ------------------------------------------------------------ 健康

    [Fact]
    public async Task Health_OkPayloadIsParsed()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            """{"status":"ok","version":"1.0.0","database":"ok"}"""));

        var health = await CreateClient(handler).GetHealthAsync();

        Assert.Equal("/email/v1/healthz", handler.Single().Path);
        Assert.True(health.IsHealthy);
        Assert.Equal("ok", health.Status);
    }

    [Fact]
    public async Task Health_ErrorIs503ButStillParsedNotThrown()
    {
        var handler = new CapturingHandler(_ => Stub.Json(
            """{"status":"error","database":"unavailable"}""",
            HttpStatusCode.ServiceUnavailable));

        var health = await CreateClient(handler).GetHealthAsync();

        Assert.False(health.IsHealthy);
        Assert.Equal("error", health.Status);
    }

    [Fact]
    public async Task Health_UnexpectedStatusThrows()
    {
        var handler = new CapturingHandler(_ => Stub.Error(HttpStatusCode.Forbidden, EliCloudErrorCodes.Forbidden));

        await Assert.ThrowsAsync<EliCloudApiException>(() => CreateClient(handler).GetHealthAsync());
    }

    private static EmailClient CreateClient(CapturingHandler handler)
        => new(TestOptions.HttpClient(handler), TestOptions.Create());
}
