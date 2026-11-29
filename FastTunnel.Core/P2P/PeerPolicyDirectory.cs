using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using FastTunnel.Core.Config;
using FastTunnel.Core.Protocol;
using FastTunnel.Core.Tls;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Core.P2P;

/// <summary>
/// 向协调节点领取本设备的 P2P 授权策略：与信令同一个端口、同一种 Token 头、同一套证书规则，
/// 所以不需要额外放行端口，也不会绕过用户配置的证书指纹。
/// 有了它，「谁能连谁」只在服务端台账里维护一次，客户端不写 P2P 配置也能自动接入。
/// </summary>
internal sealed class PeerPolicyDirectory(SuiDaoServer server, string credential, ILogger logger) : IDisposable
{
    /// <summary>策略拉不到时的退避上限：它是低频状态，不必把失败重试打成洪水。</summary>
    private const double MaxRetrySeconds = 300;

    /// <summary>服务端没给缓存头时的兜底刷新周期。</summary>
    private static readonly TimeSpan DefaultRefresh = TimeSpan.FromMinutes(1);

    private readonly Uri address = new($"{(server.UseTls ? "https" : "http")}://{server.ServerAddr}:{server.ServerPort}"
        + PeerProtocol.PolicyPath);
    private readonly HttpClient http = new(Pin(server, logger)) { Timeout = TimeSpan.FromSeconds(15) };
    private double backoff = 1;

    /// <summary>下次领取前的等待，由上一次结果决定：成功取服务端 <c>max-age</c>，失败按退避。</summary>
    internal TimeSpan RefreshAfter { get; private set; } = TimeSpan.FromSeconds(1);

    /// <summary>领取策略；服务端不支持、凭据不在台账或网络异常时返回 null，调用方按 <see cref="RefreshAfter"/> 再试。</summary>
    internal async Task<PeerPolicy?> FetchAsync(CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add(ProtocolConst.FASTTUNNEL_TOKEN, credential);
        try
        {
            using var answer = await http.SendAsync(request, cancellation);
            if (!answer.IsSuccessStatusCode)
            {
                // 404 是服务端没开 P2P，401/403 是这份凭据不在台账里：都属于「问了也没有」，退到刻钟级
                RefreshAfter = answer.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized
                    or HttpStatusCode.Forbidden ? TimeSpan.FromMinutes(15) : NextRetry();
                logger.LogDebug("从 {Node} 领取 P2P 授权策略未成功：HTTP {Status}", address.Host, (int)answer.StatusCode);
                return null;
            }

            var policy = await answer.Content.ReadFromJsonAsync(AppJsonContext.Default.PeerPolicy, cancellation);
            if (policy == null || policy.Self.Length == 0)
            {
                RefreshAfter = NextRetry();
                logger.LogWarning("节点 {Node} 返回的 P2P 授权策略不完整，本次忽略", address.Host);
                return null;
            }

            RefreshAfter = answer.Headers.CacheControl?.MaxAge is { } maxAge
                ? TimeSpan.FromSeconds(Math.Clamp(maxAge.TotalSeconds, 15, 600))
                : DefaultRefresh;
            backoff = 1;
            return policy;
        }
        catch (Exception ex) when (!cancellation.IsCancellationRequested
            && ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            RefreshAfter = NextRetry();
            logger.LogWarning("无法从 {Node} 领取 P2P 授权策略：{Message}", address.Host, ex.Message);
            return null;
        }
    }

    private TimeSpan NextRetry()
    {
        var wait = TimeSpan.FromSeconds(backoff);
        backoff = Math.Min(backoff * 2, MaxRetrySeconds);
        return wait;
    }

    /// <summary>沿用 P2P 信令的证书规则：固定指纹优先，其次系统 CA，最后才允许显式跳过校验。</summary>
    private static HttpClientHandler Pin(SuiDaoServer server, ILogger logger)
    {
        var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
        if (server.UseTls)
        {
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                TunnelCertificate.Validate(certificate, errors, server, logger);
        }

        return handler;
    }

    public void Dispose()
    {
        http.Dispose();
    }
}
