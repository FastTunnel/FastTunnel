using System.ComponentModel;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Interactivity;
using FastTunnel.Core.Config;
using FastTunnel.Core.P2P;
using static FastTunnel.Desktop.MeshServiceProtocol;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow
{
    private enum UnixMeshSource { Cloud, Node, Config }

    private sealed record UnixMeshTarget(UnixMeshSource Source, string Token, string Host, int Port,
        string Protocol, string? Fingerprint, bool AllowUntrusted, int? DiscoveryPort, PeerOptions? Options)
    {
        internal static UnixMeshTarget From(UnixMeshSource source, SuiDaoServer server, string token, PeerOptions? options = null) =>
            new(source, token, server.ServerAddr, server.ServerPort, server.Protocol, server.CertificateFingerprint,
                server.AllowUntrustedCertificate, server.P2PDiscoveryPort, options);

        internal SuiDaoServer CreateServer() => new()
        {
            ServerAddr = Host, ServerPort = Port, Protocol = Protocol, CertificateFingerprint = Fingerprint!,
            AllowUntrustedCertificate = AllowUntrusted, P2PDiscoveryPort = DiscoveryPort,
        };
    }

    private UnixMeshTarget? unixConfigMesh;
    private UnixMeshTarget? activeUnixMesh;

    private UnixMeshTarget? GetUnixMeshTarget(UnixMeshSource source) => source switch
    {
        UnixMeshSource.Config when preferences.ConfigEnabled => unixConfigMesh,
        UnixMeshSource.Node when SelfHosted && preferences.NodeL3 && node is { } credential =>
            UnixMeshTarget.From(source, credential.ToServer(), credential.Token),
        UnixMeshSource.Cloud when preferences.CloudL3 && profileReady && profileSupportsMesh && savedToken is { } token =>
            UnixMeshTarget.From(source, agent, token),
        _ => null,
    };

    private void ApplyUnixMesh()
    {
        if (activeUnixMesh is { } active && active != GetUnixMeshTarget(active.Source))
        {
            meshLifetime?.Cancel();
            meshLifetime = null;
            activeUnixMesh = null;
        }

        var cloud = GetUnixMeshTarget(UnixMeshSource.Cloud);
        var selfHosted = GetUnixMeshTarget(UnixMeshSource.Node);
        var imported = GetUnixMeshTarget(UnixMeshSource.Config);
        MeshStatusGroup.IsVisible = preferences.CloudL3;
        if (activeUnixMesh?.Source != UnixMeshSource.Cloud)
            SetMeshStatus(CloudMeshView, cloud is null ? "L3 等待已开通私网的账号登录。" : "授权后加入个人私网。");
        MeshPermissionButton.IsVisible = cloud is not null && activeUnixMesh?.Source != UnixMeshSource.Cloud;
        NodeMeshPermissionButton.IsVisible = selfHosted is not null && activeUnixMesh?.Source != UnixMeshSource.Node;
        ConfigMeshPermissionButton.IsVisible = imported is not null && activeUnixMesh?.Source != UnixMeshSource.Config;
        NodeMeshStatusGroup.IsVisible = selfHosted is not null;
        ConfigMeshStatusGroup.IsVisible = imported is not null;
        if (activeUnixMesh?.Source != UnixMeshSource.Node)
            SetMeshStatus(NodeMeshView, "授权后启动自托管 L3。");
        if (activeUnixMesh?.Source != UnixMeshSource.Config)
            SetMeshStatus(ConfigMeshView, "授权后启动配置文件中的 L3。");
    }

    private void GrantUnixMeshPermission(object? sender, RoutedEventArgs e)
    {
        if (closing)
            return;
        var source = ReferenceEquals(sender, ConfigMeshPermissionButton) ? UnixMeshSource.Config
            : ReferenceEquals(sender, NodeMeshPermissionButton) ? UnixMeshSource.Node : UnixMeshSource.Cloud;
        var target = GetUnixMeshTarget(source);
        if (target is null || target == activeUnixMesh)
            return;

        meshLifetime?.Cancel();
        var lifetime = new CancellationTokenSource();
        meshLifetime = lifetime;
        activeUnixMesh = target;
        var view = source switch
        {
            UnixMeshSource.Node => NodeMeshView,
            UnixMeshSource.Config => ConfigMeshView,
            _ => CloudMeshView,
        };
        SetMeshStatus(view, "正在等待管理员授权…");
        ApplyUnixMesh();
        meshTask = RunUnixMeshAsync(meshTask, target, (message, peers) => SetMeshStatus(view, message, peers), lifetime);
    }

    private async Task RunUnixMeshAsync(Task previous, UnixMeshTarget target, Action<string, MeshPeer[]?> report,
        CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        byte[]? certificate = null;
        string? failure = null;
        try
        {
            await previous;
            token.ThrowIfCancellationRequested();
            var cloud = target.Source == UnixMeshSource.Cloud;
            if (cloud)
            {
                using var device = CredentialStore.SigningCertificate();
                certificate = await File.ReadAllBytesAsync(Path.Combine(CredentialStore.DirectoryPath, "mesh-device.pfx"), token);
            }
            var options = target.Options;
            var peer = new PeerOptions
            {
                EnableL3 = true,
                EnableDirect = options?.EnableDirect ?? true,
                EnableUdpDirect = options?.EnableUdpDirect ?? true,
                StunServers = options?.StunServers ?? [],
                DirectUdpPort = options?.DirectUdpPort ?? 0,
                DirectTcpPort = options?.DirectTcpPort ?? 0,
                DirectTcpEndpoint = options?.DirectTcpEndpoint,
                AutoMapPort = options?.AutoMapPort ?? false,
                AdditionalRelays = options?.AdditionalRelays ?? [],
                LogConnectionPath = options?.LogConnectionPath ?? false,
                L3Interface = options?.L3Interface ?? (cloud ? CloudMeshClient.InterfaceName : null),
                L3Mtu = options?.L3Mtu ?? 0,
                L3Dns = options?.L3Dns ?? true,
            };
            var settings = new UnixMeshProcess.Settings(target.CreateServer(), target.Token, peer, cloud, certificate);
            var progress = new Progress<(string Message, MeshPeer[]? Peers)>(update =>
            {
                if (meshLifetime == lifetime)
                    report(update.Message, update.Peers);
            });
            await UnixMeshProcess.RunAsync(settings, (message, peers) => ((IProgress<(string, MeshPeer[]?)>)progress).Report((message, peers)), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (OperationCanceledException) { failure = "管理员授权超时，请重试。"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or SocketException
            or InvalidOperationException or CryptographicException or ArgumentException or JsonException)
        {
            failure = $"L3 启动失败：{ex.Message}";
        }
        finally
        {
            if (certificate is not null)
                CryptographicOperations.ZeroMemory(certificate);
            if (meshLifetime == lifetime)
            {
                meshLifetime = null;
                activeUnixMesh = null;
                ApplyUnixMesh();
                if (failure is not null)
                    report(failure, []);
            }
            lifetime.Dispose();
        }
    }
}
