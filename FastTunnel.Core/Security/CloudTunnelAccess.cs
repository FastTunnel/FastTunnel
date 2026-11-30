#pragma warning disable CS1591

using System.Threading;
using System.Threading.Tasks;

namespace FastTunnel.Core.Security;

public interface ICloudTunnelAccess
{
    public const string TokenPrefix = "ftk_tunnel_";

    bool RequiresAuthentication { get; }

    Task<CloudTunnelGrant?> ResolveAsync(string token, CancellationToken cancellationToken);
}

public sealed record CloudTunnelGrant(string TenantId, string[] Hosts, int[] Ports, int MaxEndpoints, long? BandwidthLimit,
    string? DefaultHost, string? MeshAccountId = null, string? MeshDeviceId = null, string? MeshFingerprint = null);
