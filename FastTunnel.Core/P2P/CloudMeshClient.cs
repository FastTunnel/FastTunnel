using System.Security.Cryptography.X509Certificates;
using FastTunnel.Core.Config;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FastTunnel.Core.P2P;

/// <summary>Runs the personal L3 network independently of publicly published endpoints.</summary>
public static class CloudMeshClient
{
    public const string InterfaceName = "FastTunnelMesh";
    internal const string DefaultStunServer = "stun:stun.cloudflare.com:3478";

    public static async Task RunAsync(IOptionsMonitor<DefaultClientConfig> options, X509Certificate2 certificate,
        MeshStatusAction status, ILoggerFactory loggerFactory, CancellationToken token)
    {
        using var client = new PeerClient(options, loggerFactory.CreateLogger<PeerClient>());
        await client.RunCloudAsync(certificate, status, token);
    }

    /// <summary>Runs a self-hosted L3 channel in a desktop worker or service.</summary>
    public static async Task RunSelfHostedAsync(DefaultClientConfig config, MeshStatusAction status,
        ILoggerFactory loggerFactory, CancellationToken token)
    {
        using var client = new PeerClient(OptionsMonitor(config), loggerFactory.CreateLogger<PeerClient>());
        await client.RunManagedL3Async(config, status, token);
    }

    private static IOptionsMonitor<DefaultClientConfig> OptionsMonitor(DefaultClientConfig config) =>
        new FixedOptions(config);

    private sealed class FixedOptions(DefaultClientConfig config) : IOptionsMonitor<DefaultClientConfig>
    {
        public DefaultClientConfig CurrentValue => config;
        public DefaultClientConfig Get(string? name) => config;
        public IDisposable? OnChange(Action<DefaultClientConfig, string?> listener) => null;
    }
}
