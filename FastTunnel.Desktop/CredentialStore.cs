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
}
