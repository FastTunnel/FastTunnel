using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using FastTunnel.Core.Config;
using FastTunnel.Core.P2P;
using FastTunnel.Desktop;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static FastTunnel.Desktop.MeshServiceProtocol;

namespace FastTunnel.WindowsService;

internal sealed partial class MeshWorker(ILoggerFactory logs, ILogger<MeshWorker> logger) : BackgroundService
{
    private readonly SemaphoreSlim gate = new(1);
    private Settings? active;
    private CancellationTokenSource? meshLifetime;
    private Task mesh = Task.CompletedTask;
    private string status = "L3 未开启。";
    private MeshPeer[]? meshPeers;
    private long lease;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var registry = OpenRegistry(writable: true);
        if (registry is null)
            throw new InvalidOperationException("FastTunnel MSI registry settings are missing.");
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        SecurityIdentifier owner;
        try { owner = await InstalledOwner.ResolveAsync(registry, system, stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        var access = new PipeSecurity();
        access.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        access.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        access.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));

        try
        {
            if (registry.GetValue(StateValue) is byte[] encrypted)
            {
                try
                {
                    var bytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                    try
                    {
                        var persisted = JsonSerializer.Deserialize(bytes, StoredSettingsJsonContext.Default.StoredSettings);
                        if (persisted?.Owner == owner.Value && persisted.Settings.Unattended)
                        {
                            using var certificate = Validate(persisted.Settings);
                            Start(persisted.Settings, stoppingToken);
                        }
                    }
                    finally { CryptographicOperations.ZeroMemory(bytes); }
                }
                catch (Exception error) when (error is CryptographicException or JsonException or ArgumentException or FormatException)
                {
                    logger.LogWarning("Stored L3 settings could not be restored.");
                }
            }

            using var expirationLifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var expiration = ExpireInteractiveLeaseAsync(expirationLifetime.Token);
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    using var pipe = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, access);
                    await pipe.WaitForConnectionAsync(stoppingToken);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    try
                    {
                        var request = await ReadAsync(pipe, MeshProtocolJsonContext.Default.Request, timeout.Token);
                        string? caller = null;
                        pipe.RunAsClient(() => { using var identity = WindowsIdentity.GetCurrent(); caller = identity.User?.Value; });
                        if (caller == owner.Value && request is not null)
                        {
                            var reply = await HandleAsync(request, owner, registry, stoppingToken);
                            await WriteAsync(pipe, reply, MeshProtocolJsonContext.Default.Reply, timeout.Token);
                        }
                    }
                    catch (Exception error) when (error is IOException or JsonException or OperationCanceledException
                        or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
                }
            }
            finally
            {
                await expirationLifetime.CancelAsync();
                await expiration.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { await StopMeshAsync(); }
    }

    private async Task<Reply> HandleAsync(Request request, SecurityIdentifier owner, Microsoft.Win32.RegistryKey registry,
        CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            switch (request.Operation)
            {
                case "status":
                    if (active is not null)
                        lease = Environment.TickCount64 + 20_000;
                    break;
                case "stop":
                    registry.DeleteValue(StateValue, throwOnMissingValue: false);
                    await StopMeshAsync();
                    break;
                case "start" when request.Settings is { } requested:
                    if (requested != active || mesh.IsCompleted)
                    {
                        using (Validate(requested)) { }
                        if (requested.Unattended)
                        {
                            var bytes = JsonSerializer.SerializeToUtf8Bytes(new StoredSettings(owner.Value, requested), StoredSettingsJsonContext.Default.StoredSettings);
                            try
                            {
                                registry.SetValue(StateValue, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser),
                                    Microsoft.Win32.RegistryValueKind.Binary);
                            }
                            finally { CryptographicOperations.ZeroMemory(bytes); }
                        }
                        else
                            registry.DeleteValue(StateValue, throwOnMissingValue: false);

                        await StopMeshAsync();
                        Start(requested, token);
                    }
                    lease = Environment.TickCount64 + 20_000;
                    break;
                default:
                    return new(false, "不支持的 L3 服务操作。");
            }
            return new(true, Volatile.Read(ref status), active?.Unattended == true, Volatile.Read(ref meshPeers));
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException or FormatException
            or IOException or UnauthorizedAccessException)
        {
            return new(false, "L3 服务无法应用设置。");
        }
        finally { gate.Release(); }
    }

    private async Task ExpireInteractiveLeaseAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(token))
        {
            await gate.WaitAsync(token);
            try
            {
                if (active is { Unattended: false } && Environment.TickCount64 >= lease)
                    await StopMeshAsync();
            }
            finally { gate.Release(); }
        }
    }

    private static X509Certificate2? Validate(Settings settings)
    {
        if (settings.Host is not { Length: > 0 and <= 253 } || Uri.CheckHostName(settings.Host) == UriHostNameType.Unknown
            || settings.Port is < 1 or > 65535 || settings.Token is not { Length: > 0 and <= 1024 } || settings.Token.Any(char.IsWhiteSpace)
            || (settings.NodeFingerprint is { Length: > 0 } fingerprint
                && (fingerprint.Length != 64 || !fingerprint.All(char.IsAsciiHexDigit))))
            throw new ArgumentException("Invalid L3 connection settings.");

        if (settings.Certificate is null)
            return null;
        var bytes = Convert.FromBase64String(settings.Certificate);
        try
        {
            var certificate = X509CertificateLoader.LoadPkcs12(bytes, null, X509KeyStorageFlags.MachineKeySet,
                new Pkcs12LoaderLimits { MaxCertificates = 1, MaxKeys = 1 });
            if (certificate.HasPrivateKey)
                return certificate;
            certificate.Dispose();
            throw new ArgumentException("Missing device private key.");
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private void Start(Settings settings, CancellationToken token)
    {
        active = settings;
        lease = Environment.TickCount64 + 20_000;
        Volatile.Write(ref status, "L3 正在连接…");
        Volatile.Write(ref meshPeers, []);
        meshLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var lifetime = meshLifetime;
        mesh = Task.Run(() => RunMeshAsync(settings, lifetime.Token), CancellationToken.None);
    }

    private async Task RunMeshAsync(Settings settings, CancellationToken token)
    {
        try
        {
            using var certificate = Validate(settings);
            var config = new DefaultClientConfig
            {
                Server = new SuiDaoServer { ServerAddr = settings.Host, ServerPort = settings.Port,
                    Protocol = "wss", CertificateFingerprint = settings.NodeFingerprint ?? "" },
                Token = settings.Token,
                P2P = new PeerOptions { EnableL3 = true, L3Dns = true,
                    L3Interface = certificate is null ? "FastTunnel" : CloudMeshClient.InterfaceName },
            };
            void Report(PeerNetworkRoster? roster, string? error, MeshLink[] links)
            {
                Volatile.Write(ref status, error ?? "本机 L3 已就绪。");
                Volatile.Write(ref meshPeers, error is not null || roster is null ? [] : MeshPeersOf(roster, links));
            }
            if (certificate is null)
                await CloudMeshClient.RunSelfHostedAsync(config, Report, logs, token);
            else
                await CloudMeshClient.RunAsync(new ClientOptions(config), certificate, Report, logs, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogError("L3 worker failed: {ErrorType}", error.GetType().Name);
            Volatile.Write(ref status, "L3 服务连接已中断，请重新开启。");
            Volatile.Write(ref meshPeers, []);
        }
    }

    private async Task StopMeshAsync()
    {
        active = null;
        if (meshLifetime is { } lifetime)
        {
            await lifetime.CancelAsync();
            await mesh;
            lifetime.Dispose();
            meshLifetime = null;
        }
        Volatile.Write(ref status, "L3 未开启。");
        Volatile.Write(ref meshPeers, []);
    }

    internal sealed record StoredSettings(string Owner, Settings Settings);

    [JsonSerializable(typeof(StoredSettings))]
    private sealed partial class StoredSettingsJsonContext : JsonSerializerContext;
    private sealed class ClientOptions(DefaultClientConfig config) : IOptionsMonitor<DefaultClientConfig>
    {
        public DefaultClientConfig CurrentValue => config;
        public DefaultClientConfig Get(string? name) => config;
        public IDisposable? OnChange(Action<DefaultClientConfig, string?> listener) => null;
    }
}
