using System.Text.Json;
using FastTunnel.Core.P2P;

namespace FastTunnel.Desktop;

internal sealed record DesktopPreferences(
    bool SelfHosted = false,
    bool CloudPeer = false,
    bool CloudL3 = false,
    bool NodePeer = false,
    bool NodeL3 = false,
    DesktopPreferences.PeerShare[]? SharedPorts = null,
    CloudPeerPort? PeerTarget = null,
    string? ConfigPath = null,
    bool ConfigEnabled = false,
    int PeerListenPort = 0,
    bool UnattendedMesh = false,
    bool SuspendAutomaticSignIn = false,
    Dictionary<string, string>? MeshDeviceLabels = null)
{
    private static readonly string FilePath = Path.Combine(CredentialStore.DirectoryPath, "preferences.json");

    internal static DesktopPreferences Read()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), DesktopJsonContext.Default.DesktopPreferences) ?? new() : new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    internal sealed record PeerShare(int Port, bool Enabled);

    internal void Save() => CloudDeviceFiles.WritePrivate(FilePath, JsonSerializer.SerializeToUtf8Bytes(this, DesktopJsonContext.Default.DesktopPreferences));
}
