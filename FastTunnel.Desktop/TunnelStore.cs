using System.Text.Json;

namespace FastTunnel.Desktop;

/// <summary>
/// 一台电脑上的多条转发（ngrok 的 <c>ngrok.yml tunnels</c> 在本机的对应物）：
/// 域名标签由门户预留，端口与开关由这台电脑决定，所以清单只存在本地。
/// </summary>
internal static class TunnelStore
{
    private static readonly string FilePath = Path.Combine(CredentialStore.DirectoryPath, "tunnels.json");

    internal static List<TunnelDraft> Read()
    {
        if (!File.Exists(FilePath))
            return [];

        try
        {
            var saved = JsonSerializer.Deserialize(File.ReadAllText(FilePath), DesktopJsonContext.Default.ListTunnelDraft);
            return saved?.OfType<TunnelDraft>().Select(draft => draft with
            {
                Protocol = draft.Protocol is "TCP" or "UDP" ? draft.Protocol : "HTTP",
                LocalIp = draft.LocalIp ?? "127.0.0.1",
            }).ToList() ?? [];
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            // 清单读坏了不影响登录与转发能力，回到一条空白的即可，别把整个窗口判死。
            return [];
        }
    }

    internal static void Save(IReadOnlyList<TunnelDraft> drafts)
    {
        FastTunnel.Core.P2P.CloudDeviceFiles.WritePrivate(FilePath, JsonSerializer.SerializeToUtf8Bytes(drafts, IndentedJson.IReadOnlyListTunnelDraft));
    }

    private static readonly DesktopJsonContext IndentedJson = new(new JsonSerializerOptions { WriteIndented = true });
}

internal sealed record TunnelDraft(string? Label, int Port, string Protocol = "HTTP",
    string LocalIp = "127.0.0.1", int RemotePort = 0, bool Enabled = false);
