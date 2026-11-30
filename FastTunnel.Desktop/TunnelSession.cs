using System.Globalization;
using FastTunnel.Core.Client;
using FastTunnel.Core.Config;
using FastTunnel.Core.Handlers.Client;
using FastTunnel.Core.Models;
using FastTunnel.Core.Protocol;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FastTunnel.Desktop;

internal sealed class TunnelSession : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly FastTunnelClient client;
    private readonly Dictionary<int, TunnelDraft> targets;

    internal event Action<TunnelDraft, Uri>? Published;
    internal event Action? Disconnected;
    internal event Action? ConnectionFailed;

    /// <summary>某一条映射被节点跳过（域名没预留、配额满、已被占用），其它隧道不受影响。</summary>
    internal event Action<string>? Skipped;

    /// <summary>整条客户端连接没法工作：令牌被拒、一条都没登记上。</summary>
    internal event Action<string>? Rejected;

    internal TunnelSession(string token, IReadOnlyList<TunnelDraft> drafts, SuiDaoServer server)
    {
        targets = drafts.ToDictionary(d => d.Port);
        var log = new LogHandler(NullLogger<LogHandler>.Instance);
        log.MessageReceived += ReceiveServerMessage;
        client = new FastTunnelClient(
            NullLogger<FastTunnelClient>.Instance,
            new SwapHandler(NullLogger<SwapHandler>.Instance), log, NullLoggerFactory.Instance,
            new ClientOptions(new DefaultClientConfig
            {
                Server = server,
                Token = token,
                MuxTransport = "websocket",
                Webs = [.. drafts.Select(d => new WebConfig
                {
                    LocalIp = "127.0.0.1",
                    LocalPort = d.Port,
                    SubDomain = d.Label?.Trim().ToLowerInvariant() ?? string.Empty,
                })],
            }));
        client.Disconnected += () => Disconnected?.Invoke();
        client.ConnectionFailed += () => ConnectionFailed?.Invoke();
    }

    internal int Expected => targets.Count;

    internal async Task RunAsync()
    {
        try
        {
            await client.StartAsync(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            await client.StopAsync(CancellationToken.None);
        }
    }

    internal void Stop() => cancellation.Cancel();

    public void Dispose() => cancellation.Dispose();

    private void ReceiveServerMessage(LogMessage message)
    {
        if (string.Equals(message.Level, "error", StringComparison.OrdinalIgnoreCase))
        {
            Rejected?.Invoke(message.Text);
            return;
        }

        // 节点对每一条映射单独回执：带 => 的是成功，只有说明文字的是这条被跳过了。
        // 多路隧道里一条失败不能把整轮判死，所以按本机端口认领成功回执，剩下的当逐条跳过处理。
        var line = message.Text.AsSpan().Trim();
        var divider = line.IndexOf('|');
        var arrow = line.IndexOf("=>", StringComparison.Ordinal);
        var httpLine = divider >= 0 && line[..divider].Trim().SequenceEqual("HTTP");
        if (httpLine && arrow > divider
            && TryReadLocalPort(line[(arrow + 2)..].Trim(), out var port)
            && targets.TryGetValue(port, out var draft)
            && Uri.TryCreate(line[(divider + 1)..arrow].Trim().ToString(), UriKind.Absolute, out var address)
            && address.Scheme == Uri.UriSchemeHttps && address.UserInfo.Length == 0)
        {
            Published?.Invoke(draft, address);
            return;
        }

        if (httpLine || line.Contains("未登记", StringComparison.Ordinal)
            || line.Contains("已跳过", StringComparison.Ordinal))
            Skipped?.Invoke(message.Text.Trim());
    }

    private static bool TryReadLocalPort(ReadOnlySpan<char> text, out int port)
    {
        port = 0;
        return text.StartsWith("127.0.0.1:".AsSpan())
            && int.TryParse(text["127.0.0.1:".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out port);
    }

    internal sealed class ClientOptions(DefaultClientConfig configuration) : IOptionsMonitor<DefaultClientConfig>
    {
        public DefaultClientConfig CurrentValue => configuration;
        public DefaultClientConfig Get(string? name) => configuration;
        public IDisposable? OnChange(Action<DefaultClientConfig, string?> listener) => null;
    }
}
