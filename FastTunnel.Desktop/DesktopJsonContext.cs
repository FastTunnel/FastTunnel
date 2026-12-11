using System.Text.Json;
using System.Text.Json.Serialization;

namespace FastTunnel.Desktop;

[JsonSerializable(typeof(DesktopPreferences))]
[JsonSerializable(typeof(MainWindow.NodeCredential))]
[JsonSerializable(typeof(List<TunnelDraft>))]
[JsonSerializable(typeof(IReadOnlyList<TunnelDraft>))]
internal sealed partial class DesktopJsonContext : JsonSerializerContext;

internal sealed record TokenRequest(string Token);
internal sealed record PairingStartRequest(string Fingerprint);
internal sealed record PairingPollRequest(string Pairing, string Certificate, string Proof,
    string Hostname, string Os, string Arch, string ClientVersion);
internal sealed record HeartbeatRequest(string Token);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(TokenRequest))]
[JsonSerializable(typeof(PairingStartRequest))]
[JsonSerializable(typeof(PairingPollRequest))]
[JsonSerializable(typeof(HeartbeatRequest))]
[JsonSerializable(typeof(DesktopUpdates.GitHubRelease))]
internal sealed partial class DesktopWebJsonContext : JsonSerializerContext;
