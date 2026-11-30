using System.Text.Json;

namespace FastTunnel.Desktop;

/// <summary>
/// 一台电脑上的多条转发（ngrok 的 <c>ngrok.yml tunnels</c> 在本机的对应物）：
/// 域名标签由门户预留，端口与开关由这台电脑决定，所以清单只存在本地。
/// </summary>
internal static class TunnelStore
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FastTunnel.Desktop");
    private static readonly string FilePath = Path.Combine(DirectoryPath, "tunnels.json");

    internal static List<TunnelDraft> Read()
    {
        if (!File.Exists(FilePath))
            return [];

        try
        {
            var saved = JsonSerializer.Deserialize<List<TunnelDraft>>(File.ReadAllText(FilePath));
            return saved is { Count: > 0 } ? saved : [];
        }
        catch (JsonException)
        {
            // 清单读坏了不影响登录与转发能力，回到一条空白的即可，别把整个窗口判死。
            return [];
        }
    }

    internal static void Save(IReadOnlyList<TunnelDraft> drafts)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(DirectoryPath);
        else
            Directory.CreateDirectory(DirectoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        File.WriteAllText(FilePath, JsonSerializer.Serialize(drafts, Options));
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
}

/// <param name="Label">公网子域名标签（门户预留），为空就用默认落点。</param>
/// <param name="Port">这台电脑上服务正在监听的端口。</param>
internal sealed record TunnelDraft(string? Label, int Port);
