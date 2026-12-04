using System.Security.Cryptography;
using Avalonia.Interactivity;
using FastTunnel.Core.Config;
using static FastTunnel.Desktop.MeshServiceProtocol;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow
{
    private bool installedMesh;
    private CancellationTokenSource? installedMeshLifetime;
    private Task installedMeshTask = Task.CompletedTask;
    private SuiDaoServer? configMeshServer;
    private string? configMeshToken;

    private void InitializeInstalledMesh()
    {
        installedMesh = OperatingSystem.IsWindows() && MeshServiceClient.IsInstalled();
        UnattendedMeshSwitch.IsVisible = installedMesh;
        UnattendedMeshSwitch.IsChecked = preferences.UnattendedMesh;
    }

    private void UnattendedMeshChanged(object? sender, RoutedEventArgs e)
    {
        if (initializingPreferences || updatingSwitches || !installedMesh)
            return;
        var previous = preferences;
        preferences = preferences with { UnattendedMesh = UnattendedMeshSwitch.IsChecked == true };
        if (!SavePreferences())
        {
            preferences = previous;
            updatingSwitches = true;
            UnattendedMeshSwitch.IsChecked = previous.UnattendedMesh;
            updatingSwitches = false;
            return;
        }
        ApplyInstalledMesh();
    }

    private void ApplyInstalledMesh()
    {
        if (!installedMesh || closing)
            return;
        installedMeshLifetime?.Cancel();
        installedMeshLifetime = null;
        MeshPermissionButton.IsVisible = false;
        var cloud = preferences.CloudL3;
        var nodeL3 = SelfHosted && preferences.NodeL3;
        MeshStatusGroup.IsVisible = cloud || nodeL3 || configMeshServer is not null;
        if (cloud && (!profileReady || !profileSupportsMesh || savedToken is null))
        {
            SetMeshStatus(CloudMeshView, "L3 等待已开通私网的账号登录。");
            // A service already running unattended must survive the profile lookup.
            if (savedToken is not null && !profileReady)
                return;
        }
        var previous = installedMeshTask;
        var lifetime = new CancellationTokenSource();
        installedMeshLifetime = lifetime;
        installedMeshTask = RunInstalledMeshAsync(previous, lifetime);
    }

    private async Task RunInstalledMeshAsync(Task previous, CancellationTokenSource lifetime)
    {
        try
        {
            await previous;
            lifetime.Token.ThrowIfCancellationRequested();
            var requested = CreateMeshSettings();
            if (requested is null)
            {
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        var reply = await SendAsync(new("stop"), lifetime.Token);
                        if (!reply.Ok)
                            throw new IOException(reply.Status);
                        return;
                    }
                    catch (Exception error) when (attempt < 2 && !lifetime.IsCancellationRequested
                        && (error is IOException or UnauthorizedAccessException or OperationCanceledException))
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), lifetime.Token);
                    }
                }
            }

            while (!lifetime.IsCancellationRequested)
            {
                try
                {
                    var reply = await SendAsync(new("start", requested), lifetime.Token);
                    if (installedMeshLifetime == lifetime)
                        SetMeshStatus(CloudMeshView, reply.Status, reply.Peers);
                }
                catch (Exception error) when (!lifetime.IsCancellationRequested
                    && (error is IOException or UnauthorizedAccessException or OperationCanceledException))
                {
                    if (installedMeshLifetime == lifetime)
                        SetMeshStatus(CloudMeshView, "无法连接 FastTunnel L3 服务。请确认服务正在运行，且当前 Windows 用户是安装用户。");
                }
                await Task.Delay(TimeSpan.FromSeconds(4), lifetime.Token);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException
            or CryptographicException or FormatException or ArgumentException)
        {
            if (installedMeshLifetime == lifetime)
            {
                MeshStatusGroup.IsVisible = true;
                SetMeshStatus(CloudMeshView, "L3 服务未能应用设置，请检查服务和登录状态。");
            }
        }
        finally
        {
            if (installedMeshLifetime == lifetime)
                installedMeshLifetime = null;
            lifetime.Dispose();
        }
    }

    private Settings? CreateMeshSettings()
    {
        if (preferences.CloudL3 && profileReady && profileSupportsMesh && savedToken is { } token)
        {
            using var certificate = CredentialStore.SigningCertificate();
            var bytes = File.ReadAllBytes(Path.Combine(CredentialStore.DirectoryPath, "mesh-device.pfx"));
            try
            {
                return new(agent.ServerAddr, agent.ServerPort, token, Convert.ToBase64String(bytes), null,
                    preferences.UnattendedMesh);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }

        var nodeServer = SelfHosted && preferences.NodeL3 ? node?.ToServer() : null;
        var server = configMeshServer ?? nodeServer;
        var credential = configMeshServer is null ? node?.Token : configMeshToken;
        if (server is null || string.IsNullOrWhiteSpace(credential))
            return null;
        if (!server.UseTls || server.AllowUntrustedCertificate)
            throw new ArgumentException("Windows L3 service requires verified TLS.");

        var fingerprint = server.CertificateFingerprint?.Replace(":", "").Replace("-", "").Trim();
        return new(server.ServerAddr, server.ServerPort, credential, null, fingerprint, preferences.UnattendedMesh);
    }

    private static Task<Reply> SendAsync(Request request, CancellationToken token) =>
        OperatingSystem.IsWindows() ? MeshServiceClient.RequestAsync(request, token)
        : throw new PlatformNotSupportedException();
}
