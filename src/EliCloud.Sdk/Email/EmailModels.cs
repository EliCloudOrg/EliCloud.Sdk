using System.Text.Json;

namespace EliCloud.Sdk.Email;

/// <summary>
/// <c>GET /email/v1/confirm?token=...</c> 的结果：服务端只返回一行纯文本（GET 即确认，幂等，重复点击不会重复回调）。
/// </summary>
public sealed record EmailConfirmResult(int StatusCode, string Message)
{
    /// <summary>2xx 即视为确认成功/已确认。</summary>
    public bool IsSuccess => StatusCode is >= 200 and < 300;
}

/// <summary><c>GET /email/v1/healthz</c>：<c>{"status":"ok","version":"...","database":"ok"}</c>；数据库不可用时 503。</summary>
public sealed record EmailHealth(string Status, string? Version, string? Database, JsonElement? Checks)
{
    public bool IsHealthy => string.Equals(Status, "ok", StringComparison.OrdinalIgnoreCase);
}