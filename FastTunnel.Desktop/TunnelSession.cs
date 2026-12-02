using FastTunnel.Core.Client;
using FastTunnel.Core.Config;
using FastTunnel.Core.Extensions;
using FastTunnel.Core.Handlers.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FastTunnel.Desktop;

internal sealed class TunnelSession : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly IHost host;
    private readonly FastTunnelClient client;
    private readonly bool runPublicClient;

    internal event Action<string, string, string>? Published;
    internal event Action<string>? Message;
    internal event Action<string>? Rejected;
    internal event Action<string>? MappingRejected;
    internal event Action? Connected;
    internal event Action? Disconnected;
    internal event Action? ConnectionFailed;
    internal event Action<TimeSpan>? LatencyMeasured;
    internal event Action<int>? ConnectionChanged;

    internal TunnelSession(DefaultClientConfig config)
    {
        runPublicClient = !config.P2P.Enrolled || config.Webs?.Any() == true || config.Forwards?.Any() == true;
        host = new HostBuilder()
            .ConfigureLogging(logging => logging.ClearProviders()
                .AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning)
                .AddProvider(new SessionLoggerProvider(message => Message?.Invoke(message))))
            .ConfigureServices(services =>
            {
                services.AddSingleton<IOptionsMonitor<DefaultClientConfig>>(new ClientOptions(config));
                services.AddFastTunnelClient();
                // The window owns the public client task so Stop can await it before allowing another session.
                var publicService = services.Single(service => service.ImplementationType == typeof(ServiceFastTunnelClient));
                services.Remove(publicService);
            }).Build();

        client = (FastTunnelClient)host.Services.GetRequiredService<IFastTunnelClient>();
        client.Connected += () => Connected?.Invoke();
        client.Disconnected += () => Disconnected?.Invoke();
        client.ConnectionFailed += () => ConnectionFailed?.Invoke();
        client.LatencyMeasured += value => LatencyMeasured?.Invoke(value);
        var swap = host.Services.GetRequiredService<SwapHandler>();
        swap.ConnectionStarted += () => ConnectionChanged?.Invoke(1);
        swap.ConnectionEnded += () => ConnectionChanged?.Invoke(-1);
        var log = host.Services.GetRequiredService<LogHandler>();
        log.MessageReceived += message =>
        {
            var line = message.Text.Trim();
            if (string.Equals(message.Level, "error", StringComparison.OrdinalIgnoreCase)
                && message.Code is null && line.Contains("Token", StringComparison.OrdinalIgnoreCase))
                Rejected?.Invoke(line);
            var divider = line.IndexOf('|');
            var arrow = line.IndexOf("=>", StringComparison.Ordinal);
            if (divider < 0 || arrow <= divider)
            {
                if (line == FastTunnel.Core.TunnelResource.ForwardDisabled || line == FastTunnel.Core.TunnelResource.NoTunnel
                    || (divider >= 0 && line[..divider].Trim() is "HTTP" or "TCP" or "UDP"))
                    MappingRejected?.Invoke(line);
                return;
            }
            var protocol = line[..divider].Trim();
            var address = line[(divider + 1)..arrow].Trim();
            var target = line[(arrow + 2)..].Trim();
            if (protocol is "HTTP" or "TCP" or "UDP" && address.Length > 0 && target.Length > 0)
                Published?.Invoke(protocol, address, target);
        };
        log.FatalErrorReceived += message => Rejected?.Invoke(message.Text);
    }

    internal async Task RunAsync()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token,
            host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
        Task publicTask = Task.CompletedTask;
        try
        {
            await host.StartAsync(lifetime.Token);
            if (runPublicClient)
                publicTask = client.StartAsync(lifetime.Token);
            await Task.Delay(Timeout.Infinite, lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            await lifetime.CancelAsync();
            try
            {
                await publicTask;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            finally
            {
                await client.StopAsync(CancellationToken.None);
                await host.StopAsync(CancellationToken.None);
            }
        }
    }

    internal void Stop() => cancellation.Cancel();

    public void Dispose()
    {
        host.Dispose();
        cancellation.Dispose();
    }

    private sealed class SessionLoggerProvider(Action<string> report) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new SessionLogger(report);
        public void Dispose() { }
    }

    private sealed class SessionLogger(Action<string> report) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level))
                report(formatter(state, exception));
        }
    }

    internal sealed class ClientOptions(DefaultClientConfig configuration) : IOptionsMonitor<DefaultClientConfig>
    {
        public DefaultClientConfig CurrentValue => configuration;
        public DefaultClientConfig Get(string? name) => configuration;
        public IDisposable? OnChange(Action<DefaultClientConfig, string?> listener) => null;
    }
}
