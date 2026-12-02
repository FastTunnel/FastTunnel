using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FastTunnel.Core.Config;
using FastTunnel.Core.Tls;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Core.P2P;

/// <summary>Redeems a device enrollment code against the selected node.</summary>
public static class PeerEnrollmentClient
{
    /// <summary>Returns the device identity and access token after enrollment.</summary>
    public static async Task<(string Id, string Name, string Token)> RedeemAsync(
        SuiDaoServer server, string code, ILogger logger, CancellationToken cancellationToken = default)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        handler.ServerCertificateCustomValidationCallback =
            (_, certificate, _, errors) => TunnelCertificate.Validate(certificate, errors, server, logger);
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        var url = new UriBuilder("https", server.ServerAddr, server.ServerPort, "/api/Peers/Enroll").Uri;
        using var content = new StringContent(new JsonObject
        {
            ["code"] = code,
            ["hostname"] = Dns.GetHostName(),
        }.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(url, content, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!TryReadCredential(body, out var id, out var name, out var token, out var error)
            || !response.IsSuccessStatusCode)
            throw new InvalidOperationException($"入网失败：{error ?? $"服务端返回 {(int)response.StatusCode}"}");
        return (id, name, token);
    }

    private static bool TryReadCredential(
        string body, out string id, out string name, out string token, out string? error)
    {
        id = name = token = "";
        error = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "响应格式不正确";
                return false;
            }

            if (root.TryGetProperty("errorCode", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var errorCode) && errorCode != 0)
            {
                error = root.TryGetProperty("errorMessage", out var message) && message.ValueKind == JsonValueKind.String
                    ? message.GetString()
                    : "服务端拒绝入网";
                return false;
            }

            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("token", out var tokenNode) || tokenNode.ValueKind != JsonValueKind.String
                || !data.TryGetProperty("id", out var idNode) || idNode.ValueKind != JsonValueKind.String)
            {
                error = "响应缺少凭据字段";
                return false;
            }

            token = tokenNode.GetString()!;
            id = idNode.GetString()!;
            name = data.TryGetProperty("name", out var nameNode) && nameNode.ValueKind == JsonValueKind.String
                ? nameNode.GetString()!
                : id;
            return token.Length > 0 && id.Length > 0;
        }
        catch (JsonException)
        {
            error = "响应不是合法 JSON";
            return false;
        }
    }


}
