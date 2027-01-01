using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace EliCloud.Sdk.Tests.TestHttp;

/// <summary>一次被捕获的请求。</summary>
internal sealed record CapturedRequest(HttpRequestMessage Request, string? Body)
{
    internal string Method => Request.Method.Method;

    internal string Path => Request.RequestUri!.AbsolutePath;

    internal string Query => Request.RequestUri!.Query;

    /// <summary>把 <c>application/x-www-form-urlencoded</c> 请求体解析成字典。</summary>
    internal Dictionary<string, string> Form()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(Body))
        {
            return result;
        }

        foreach (var pair in Body.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            var key = separator < 0 ? pair : pair[..separator];
            var value = separator < 0 ? string.Empty : pair[(separator + 1)..];
            result[Uri.UnescapeDataString(key.Replace('+', ' '))] = Uri.UnescapeDataString(value.Replace('+', ' '));
        }

        return result;
    }

    /// <summary>把 JSON 请求体反序列化成字典（只用于断言字段，不做强类型绑定）。</summary>
    internal Dictionary<string, string?> JsonFields()
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(Body))
        {
            return result;
        }

        using var document = System.Text.Json.JsonDocument.Parse(Body);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            result[property.Name] = property.Value.ValueKind == System.Text.Json.JsonValueKind.String
                ? property.Value.GetString()
                : property.Value.ToString();
        }

        return result;
    }

    /// <summary>请求是不是 <c>multipart/form-data</c>。</summary>
    internal bool IsMultipart =>
        Request.Content?.Headers.ContentType?.MediaType?.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>把 <c>multipart/form-data</c> 请求体按部件解析出来（只用于断言，不做流式读取）。</summary>
    internal IReadOnlyList<MultipartPart> MultipartParts()
    {
        var boundary = Request.Content?.Headers.ContentType?.Parameters
            .FirstOrDefault(p => p.Name.Equals("boundary", StringComparison.OrdinalIgnoreCase))
            ?.Value?.Trim('"');
        if (string.IsNullOrEmpty(Body) || string.IsNullOrEmpty(boundary))
        {
            return [];
        }

        var parts = new List<MultipartPart>();
        foreach (var chunk in Body.Split("--" + boundary, StringSplitOptions.RemoveEmptyEntries))
        {
            // 闭合标记：--boundary--（后面没有内容）
            if (chunk.Trim('-').Length == 0)
            {
                continue;
            }

            var headerSeparator = chunk.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerSeparator < 0)
            {
                continue;
            }

            var headers = chunk[..headerSeparator];
            var content = chunk[(headerSeparator + 4)..].TrimEnd('\r', '\n');

            var name = HeaderParam(headers, "name");
            if (name is null)
            {
                continue;
            }

            parts.Add(new MultipartPart(
                name,
                HeaderParam(headers, "filename"),
                Regex.Match(headers, "Content-Type:\\s*(?<value>[^\\r\\n]+)", RegexOptions.IgnoreCase) is { Success: true } type
                    ? type.Groups["value"].Value.Trim()
                    : null,
                content));
        }

        return parts;
    }

    /// <summary>
    /// 从 Content-Disposition 里取一个参数的值（带引号或不带都认）。
    /// <c>\bname=</c> 是为了不在 <c>filename=</c> 里匹配到 <c>name=</c>。
    /// </summary>
    private static string? HeaderParam(string headers, string name)
    {
        var match = Regex.Match(headers, "\\b" + name + "=(?:\"(?<q>[^\"]*)\"|(?<u>[^;\r\n]+))");
        if (!match.Success)
        {
            return null;
        }

        var quoted = match.Groups["q"];
        return quoted.Success ? quoted.Value : match.Groups["u"].Value.Trim();
    }

    /// <summary>按字段名取 multipart 部件；找不到时断言失败。</summary>
    internal MultipartPart Part(string name)
    {
        var match = MultipartParts().FirstOrDefault(part => part.Name == name);
        Assert.NotNull(match);
        return match!;
    }
}

/// <summary>multipart/form-data 的一个部件（测试断言用）。</summary>
internal sealed record MultipartPart(string Name, string? FileName, string? ContentType, string Content);

/// <summary>
/// 可编程的 <see cref="HttpMessageHandler"/>：记录每个请求，并按注入的路由函数返回响应。
/// </summary>
/// <remarks>
/// 用它而不是起真实服务器：测试聚焦在「SDK 发出了什么、怎么解释响应」，
/// 不需要 TCP、端口与并发。真正的端到端验证由可选的线上集成测试负责。
/// </remarks>
internal sealed class CapturingHandler : HttpMessageHandler
{
    private readonly Func<CapturedRequest, HttpResponseMessage> _router;

    internal CapturingHandler(Func<CapturedRequest, HttpResponseMessage> router)
    {
        _router = router;
    }

    internal List<CapturedRequest> Captured { get; } = [];

    internal CapturedRequest Single()
    {
        Assert.Single(Captured);
        return Captured[0];
    }

    internal CapturedRequest Last() => Captured[^1];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        var captured = new CapturedRequest(request, body);
        Captured.Add(captured);
        return _router(captured);
    }
}

/// <summary>构造响应的小工具。</summary>
internal static class Stub
{
    internal static HttpResponseMessage Json(
        string json,
        HttpStatusCode status = HttpStatusCode.OK,
        string? cacheControl = null)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        if (cacheControl is not null)
        {
            response.Headers.TryAddWithoutValidation("Cache-Control", cacheControl);
        }

        return response;
    }

    /// <summary>平台的统一错误结构。</summary>
    internal static HttpResponseMessage Error(
        HttpStatusCode status,
        string error,
        string? description = null,
        TimeSpan? retryAfter = null)
    {
        var body = description is null
            ? $$"""{"error":"{{error}}"}"""
            : $$"""{"error":"{{error}}","error_description":"{{description}}"}""";

        var response = Json(body, status);
        if (retryAfter is { } delay)
        {
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(delay);
        }

        return response;
    }

    /// <summary>非 JSON 的响应体（例如网关返回的 HTML 错误页）。</summary>
    internal static HttpResponseMessage Html(string html, HttpStatusCode status = HttpStatusCode.BadGateway)
        => new(status) { Content = new StringContent(html, Encoding.UTF8, "text/html") };

    /// <summary>纯文本响应体（email 确认链接返回的是一行 text/plain）。</summary>
    internal static HttpResponseMessage Text(string text, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };

    /// <summary>二进制响应体（图片 / 文件下载用），可带 ETag。</summary>
    internal static HttpResponseMessage Bytes(
        byte[] bytes,
        string contentType = "application/octet-stream",
        string? etag = null,
        HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new ByteArrayContent(bytes),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        if (etag is not null)
        {
            response.Headers.ETag = new EntityTagHeaderValue(etag);
        }

        return response;
    }

    internal static HttpResponseMessage NoContent()
        => new(HttpStatusCode.NoContent);
}

/// <summary>测试用的 EliCloud 连接配置。</summary>
internal static class TestOptions
{
    internal const string BaseAddress = "https://elicloud.test";

    internal static EliCloudOptions Create(Action<EliCloudOptions>? configure = null)
    {
        var options = new EliCloudOptions
        {
            BaseAddress = new Uri(BaseAddress),
            Timeout = TimeSpan.FromSeconds(5),
        };

        configure?.Invoke(options);
        return options;
    }

    internal static HttpClient HttpClient(CapturingHandler handler) => new(handler)
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };
}
