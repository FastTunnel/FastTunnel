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
    private readonly int port;

    internal event Action<Uri>? Published;
    internal event Action? Disconnected;
    internal event Action? ConnectionFailed;
    internal event Action<string>? Rejected;

    internal TunnelSession(string token, int port, SuiDaoServer server)
    {
        this.port = port;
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
                Webs = [new WebConfig { LocalIp = "127.0.0.1", LocalPort = port }],
            }));
        client.Disconnected += () => Disconnected?.Invoke();
        client.ConnectionFailed += () => ConnectionFailed?.Invoke();
    }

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

        // Older nodes report the assigned URL in this mapping line.
        var line = message.Text.AsSpan().Trim();
        var divider = line.IndexOf('|');
        var arrow = line.IndexOf("=>", StringComparison.Ordinal);
        if (divider >= 0 && arrow > divider && line[..divider].Trim().SequenceEqual("HTTP")
            && line[(arrow + 2)..].Trim().SequenceEqual($"127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}")
            && Uri.TryCreate(line[(divider + 1)..arrow].Trim().ToString(), UriKind.Absolute, out var address)
            && address.Scheme == Uri.UriSchemeHttps && address.UserInfo.Length == 0)
        {
            Published?.Invoke(address);
        }
        else if (line.Contains("未登记", StringComparison.Ordinal)
            || (divider >= 0 && arrow < divider && line[..divider].Trim().SequenceEqual("HTTP")))
        {
            // 节点对每一条映射单独回执：带 => 的是成功，只有说明文字的是这条被跳过了。
            // 不把它当失败的话，界面会永远停在「正在连接」。
            Rejected?.Invoke(message.Text.Trim());
        }
    }

    private sealed class ClientOptions(DefaultClientConfig configuration) : IOptionsMonitor<DefaultClientConfig>
    {
        public DefaultClientConfig CurrentValue => configuration;
        public DefaultClientConfig Get(string? name) => configuration;
        public IDisposable? OnChange(Action<DefaultClientConfig, string?> listener) => null;
    }
}
