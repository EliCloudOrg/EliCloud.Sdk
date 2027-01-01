using EliCloud.Sdk.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EliCloud.Sdk.Email;

/// <summary>
/// 邮件服务（对外前缀 <c>/email</c>）的客户端。
/// </summary>
/// <remarks>
/// 对最终用户只暴露一个接口：邮件里的确认链接 <c>GET /email/v1/confirm?token=...</c>。
/// <b>GET 即确认</b>，服务端只回一行纯文本；重复点击幂等。内部接口（<c>/v1/verify</c>、回调）属于服务间契约，不在 SDK 里。
/// </remarks>
public sealed class EmailClient
{
    private const string ConfirmPath = "v1/confirm";

    private readonly EliCloudTransport _transport;
    private readonly Uri _baseAddress;

    public EmailClient(HttpClient httpClient, EliCloudOptions options, ILogger<EmailClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _baseAddress = options.EmailBaseAddress;
        _transport = new EliCloudTransport(httpClient, options.Timeout, logger);
    }

    public EmailClient(HttpClient httpClient, IOptions<EliCloudOptions> options, ILogger<EmailClient>? logger = null)
        : this(httpClient, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger)
    {
    }

    /// <summary>健康检查地址（匿名，<c>GET /email/v1/healthz</c>；email 的对外路由挂在 <c>/v1</c> 下）。</summary>
    public Uri HealthEndpoint => new(_baseAddress, "v1/healthz");

    /// <summary>
    /// 打开确认链接：<c>GET /email/v1/confirm?token=...</c>。非 2xx **不抛异常**，原样返回状态码与文本
    /// （链接过期/已失效是用户需要看到的正常结果）。
    /// </summary>
    /// <remarks>
    /// 服务端永远回 <c>text/plain</c> 的一行文字（ approved / denied / failed / 限流提示 …），
    /// 不返回平台的 JSON 错误信封，所以这里不走 <c>EnsureSuccess</c> 也不解析错误码 ——
    /// 用 <see cref="EmailConfirmResult.IsSuccess"/> 判断即可。限流时服务端会带 <c>Retry-After</c>，
    /// 本方法不抛异常，调用方需要的话自己重试。
    /// </remarks>
    public async Task<EmailConfirmResult> ConfirmAsync(string token, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);

        var endpoint = EliCloudQuery.Append(
            new Uri(_baseAddress, ConfirmPath),
            [new KeyValuePair<string, string?>("token", token)]);

        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        var response = await _transport.SendAsync(request, cancellationToken).ConfigureAwait(false);

        return new EmailConfirmResult(response.StatusCode, (response.Body ?? string.Empty).Trim());
    }

    /// <summary><c>GET /email/v1/healthz</c>：503（数据库不可用）时仍解析成对象，由调用方看 <see cref="EmailHealth.IsHealthy"/>。</summary>
    public async Task<EmailHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        var response = await _transport
            .SendJsonAsync(HttpMethod.Get, HealthEndpoint, null, null, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode is not (200 or 503))
        {
            response.EnsureSuccess();
        }

        return Deserialize<EmailHealth>(response, HealthEndpoint);
    }

    private static T Deserialize<T>(EliCloudResponse response, Uri endpoint)
        => response.Deserialize<T>()
           ?? throw new EliCloudMalformedResponseException(
               $"响应不是合法的 JSON 对象：{endpoint}", endpoint, response.Body);
}

/// <summary><c>EliCloudService.GetProvider("email").AsEmail()</c>。</summary>
public static class EmailServiceExtensions
{
    public static EmailClient AsEmail(this IEliCloudService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        service.RequireService(EliCloudServiceIds.Email);
        return new EmailClient(service.HttpClient, service.Options);
    }
}