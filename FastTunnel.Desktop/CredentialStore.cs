using System.Text.RegularExpressions;

namespace FastTunnel.Desktop;

internal static partial class CredentialStore
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FastTunnel.Desktop");
    private static readonly string TokenPath = Path.Combine(DirectoryPath, "access-token");

    internal static string? ExtractToken(string text)
    {
        var matches = CloudTokenPattern().Matches(text);
        return matches.Count == 1 ? matches[0].Value : null;
    }

    internal static string? Read() => File.Exists(TokenPath) ? ExtractToken(File.ReadAllText(TokenPath)) : null;

    internal static void Save(string token)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(DirectoryPath);
        else
            Directory.CreateDirectory(DirectoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var temporary = Path.Combine(DirectoryPath, $"{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        try
        {
            using (var writer = new StreamWriter(new FileStream(temporary, options)))
                writer.Write(token);
            File.Move(temporary, TokenPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9_])ftk_tunnel_[0-9a-f]{48}(?![A-Za-z0-9_])")]
    private static partial Regex CloudTokenPattern();

    private static readonly string AccountPath = Path.Combine(DirectoryPath, "account");

    /// <summary>
    /// 登录身份（工作空间名）单独一个文件：令牌是凭据、身份只是提示文案，
    /// 换账号重新配对时整行覆盖，留旧身份比不显示身份更容易把人带错工作空间。
    /// </summary>
    internal static void SaveAccount(string? workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace))
        {
            File.Delete(AccountPath);
            return;
        }
        EnsureDirectory();
        File.WriteAllText(AccountPath, workspace.Trim());
    }

    internal static string? ReadAccount()
    {
        if (!File.Exists(AccountPath))
            return null;

        var text = File.ReadAllText(AccountPath).Trim();
        return text.Length == 0 ? null : text;
    }

    private static void EnsureDirectory()
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(DirectoryPath);
        else
            Directory.CreateDirectory(DirectoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
