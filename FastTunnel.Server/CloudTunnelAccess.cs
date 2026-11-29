using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using FastTunnel.Core.Security;

namespace FastTunnel.Server;

internal sealed class CloudTunnelAccess : ICloudTunnelAccess, IDisposable
{
    private readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(5),
    };
    private readonly Uri? endpoint;
    private readonly string secret;

    public CloudTunnelAccess(IConfiguration configuration)
    {
        secret = configuration["TunnelAccess:NodeSecret"] ?? string.Empty;
        var baseUrl = configuration["TunnelAccess:ControlUrl"];
        RequiresAuthentication = !string.IsNullOrWhiteSpace(baseUrl) || !string.IsNullOrWhiteSpace(secret);
        if (secret.Length >= 32 && Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0)
        {
            endpoint = new Uri(uri, "/internal/tunnel-access/resolve");
        }
    }

    public bool RequiresAuthentication { get; }

    public async Task<CloudTunnelGrant?> ResolveAsync(string token, CancellationToken cancellationToken)
    {
        if (endpoint is null || token.Length != ICloudTunnelAccess.TokenPrefix.Length + 48)
        {
            return null;
        }

        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Add("X-FastTunnel-Node-Secret", secret);
        request.Content = JsonContent.Create(new CloudTunnelDigest(digest), CloudTunnelJson.Default.CloudTunnelDigest);
        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync(CloudTunnelJson.Default.CloudTunnelGrant, cancellationToken)
                : null;
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException
            || error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public void Dispose() => client.Dispose();
}

internal sealed record CloudTunnelDigest(string Digest);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CloudTunnelDigest))]
[JsonSerializable(typeof(CloudTunnelGrant))]
internal sealed partial class CloudTunnelJson : JsonSerializerContext;
