using System.Security.Cryptography.X509Certificates;
using FastTunnel.Core.Config;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FastTunnel.Core.P2P;

/// <summary>Runs the personal L3 network independently of publicly published endpoints.</summary>
public static class CloudMeshClient
{
    public const string InterfaceName = "FastTunnelMesh";

    public static async Task RunAsync(IOptionsMonitor<DefaultClientConfig> options, X509Certificate2 certificate,
        Action<PeerNetworkRoster?, string?> status, ILoggerFactory loggerFactory, CancellationToken token)
    {
        using var client = new PeerClient(options, loggerFactory.CreateLogger<PeerClient>());
        await client.RunCloudAsync(certificate, status, token);
    }
}
