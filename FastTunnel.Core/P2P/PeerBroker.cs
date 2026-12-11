using System.Buffers;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Http;

namespace FastTunnel.Core.P2P;

internal sealed class PeerBroker
{
    private readonly object gate = new();
    private readonly Dictionary<(string Owner, string Service, bool Test), List<Slot>> waiting = new();
    private readonly Dictionary<(string Id, bool Test), int> open = new();
    private readonly Dictionary<Slot, int> cloudPorts = new();
    private int total;

    internal CloudPeerPort[] CloudPorts(string account, string device, Func<PeerIdentity, bool> authorized)
    {
        lock (gate)
        {
            return [.. cloudPorts.Where(item => item.Key.Credential.MeshAccountId == account
                    && item.Key.Credential.Id != device && authorized(item.Key.Credential))
                .Select(item => new CloudPeerPort(item.Key.Credential.Id, item.Value)).Distinct()
                .OrderBy(item => item.DeviceId, StringComparer.Ordinal).ThenBy(item => item.Port)];
        }
    }

    /// <summary>当前所有正在对外共享的 P2P 端口（归属账号、设备号、端口），供节点管理台在线视图按设备展示。</summary>
    internal (string Account, string DeviceId, int Port)[] SharedPorts()
    {
        lock (gate)
            return [.. cloudPorts
                .Select(item => (item.Key.Credential.MeshAccountId ?? string.Empty, item.Key.Credential.Id, item.Value))
                .Distinct()];
    }

    /// <summary>
    /// 一条 P2P 通道的服务端中继。
    /// <paramref name="authorized"/> 判定单个主体是否仍可入网（凭据有效、未被吊销），
    /// <paramref name="granted"/> 判定这一对主体之间的授权是否仍然存在——默认隔离下
    /// 后者由入网台账把关，撤销授权后进行中的通道在下一次复检时关闭。
    /// </summary>
    internal async Task RunAsync(HttpContext context, PeerIdentity credential, Func<PeerIdentity, bool> authorized,
        Func<PeerIdentity, PeerIdentity, string, bool> granted)
    {
        var service = PeerProtocol.GetService(context.Request.Headers);
        var cloudPort = PeerProtocol.TryCloudPort(service, out var port);
        var mesh = cloudPort || service == PeerProtocol.MeshService;
        var provider = context.Request.Headers[mesh ? PeerProtocol.MeshProviderHeader : PeerProtocol.Provider].ToString();
        var visitors = context.Request.Headers[mesh ? PeerProtocol.MeshVisitorsHeader : PeerProtocol.Visitors].ToString();
        var direct = cloudPort ? PeerProtocol.DirectVersion
            : context.Request.Headers[mesh ? PeerProtocol.MeshDirectHeader : PeerProtocol.Direct].ToString();
        if (service == PeerProtocol.MeshService && direct != PeerProtocol.DirectVersion)
            direct = string.Empty;
        if (!PeerProtocol.IsName(service) || !PeerProtocol.IsName(credential.Id)
            || (provider.Length == 0 ? visitors.Length > 4096 : !PeerProtocol.IsName(provider) || visitors.Length != 0))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (cloudPort && (credential.MeshAccountId is null || credential.MeshFingerprint is not { Length: 64 }
            || visitors.Length != 0))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var allowed = visitors.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (credential.Invite is { } invite
            && (service != invite.Service || (invite.Provider
                ? provider.Length != 0 || allowed.Length != 1 || !Matches(allowed[0], invite.VisitorId)
                : !Matches(provider, invite.ProviderId))))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var owner = (Id: credential.Id.ToUpperInvariant(), Test: credential.Invite != null);
        lock (gate)
        {
            var count = open.GetValueOrDefault(owner);
            if (total >= 4096 || count >= (owner.Test ? 8 : 128))
            {
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                return;
            }
            open[owner] = count + 1;
            total++;
        }

        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            if (provider.Length == 0)
            {
                if (!cloudPort && (allowed.Length == 0 || !allowed.All(PeerProtocol.IsName)))
                    return;

                await PublishAsync((owner.Id, service, owner.Test), new Slot(socket, credential, allowed, direct),
                    cloudPort ? port : null, context.RequestAborted);
            }
            else
            {
                await VisitAsync((provider.ToUpperInvariant(), service, owner.Test), socket, credential, direct,
                    authorized, granted, cloudPort, context.RequestAborted);
            }
        }
        catch (WebSocketException)
        {
            // Either peer may disappear while pairing or forwarding.
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
        finally
        {
            lock (gate)
            {
                if (--open[owner] == 0)
                    open.Remove(owner);
                total--;
            }
        }
    }

    private static bool Matches(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private async Task PublishAsync((string, string, bool) key, Slot slot, int? cloudPort, CancellationToken token)
    {
        // The provider sends nothing until it is paired. Start reading now so a dead
        // socket is removed immediately. The visitor handler takes over this read.
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var first = new byte[PeerProtocol.ChunkSize];
        slot.FirstBuffer = first;
        slot.FirstRead = slot.Socket.ReceiveAsync(first.AsMemory(), lifetime.Token).AsTask();
        lock (gate)
        {
            if (cloudPort is { } port)
                cloudPorts.Add(slot, port);
            if (!waiting.TryGetValue(key, out var slots))
                waiting.Add(key, slots = []);
            slots.Add(slot);
        }
        try
        {
            if (cloudPort is not null)
            {
                await PeerProtocol.SendTextAsync(slot.Socket, "published", token);
                slot.Ready.TrySetResult(true);
            }
            var idle = Task.Delay(CheckInterval(slot.Credential, TimeSpan.FromMinutes(3)), lifetime.Token);
            var next = await Task.WhenAny(slot.Claimed.Task, slot.FirstRead, idle);
            lock (gate)
            {
                if (waiting.TryGetValue(key, out var slots))
                {
                    slots.Remove(slot);
                    if (slots.Count == 0)
                        waiting.Remove(key);
                }
            }
            if (slot.Claimed.Task.IsCompleted)
                await slot.Finished.Task;
            else if (next == idle && !token.IsCancellationRequested && slot.Socket.State == WebSocketState.Open)
                await slot.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", token);
        }
        finally
        {
            slot.Ready.TrySetResult(false);
            lock (gate)
            {
                cloudPorts.Remove(slot);
                if (waiting.TryGetValue(key, out var slots) && slots.Remove(slot) && slots.Count == 0)
                    waiting.Remove(key);
            }
            lifetime.Cancel();
            try { await slot.FirstRead; }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException) { }
        }
    }

    private async Task VisitAsync((string, string, bool) key, WebSocket visitor, PeerIdentity credential,
        string direct, Func<PeerIdentity, bool> authorized,
        Func<PeerIdentity, PeerIdentity, string, bool> granted, bool cloudPort, CancellationToken token)
    {
        Slot? slot;
        lock (gate)
        {
            slot = waiting.GetValueOrDefault(key)?.FirstOrDefault(candidate =>
                !candidate.Claimed.Task.IsCompleted
                && candidate.FirstRead?.IsCompleted != true
                && (cloudPort || candidate.Allowed.Contains(credential.Id, StringComparer.OrdinalIgnoreCase))
                && authorized(candidate.Credential)
                && granted(candidate.Credential, credential, key.Item2));
            slot?.Claimed.TrySetResult();
        }

        if (slot is null)
        {
            await visitor.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Service unavailable", token);
            return;
        }

        try
        {
            using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (cloudPort && !await slot.Ready.Task.WaitAsync(session.Token))
                return;
            var paired = direct is PeerProtocol.DirectVersion or "3" or "2" && direct == slot.Direct ? "direct" : "relay";
            await Task.WhenAll(PeerProtocol.SendTextAsync(slot.Socket, cloudPort ? Introduction(credential) : paired, session.Token),
                PeerProtocol.SendTextAsync(visitor, cloudPort ? Introduction(slot.Credential) : paired, session.Token));

            using var providerWrite = new SemaphoreSlim(1);
            using var visitorWrite = new SemaphoreSlim(1);
            var signalsOnly = cloudPort || (key.Item2 == PeerProtocol.MeshService && paired == "direct");
            var uplink = CopyAsync(visitor, slot.Socket, providerWrite, session.Token, signalsOnly: signalsOnly);
            var downlink = CopyAsync(slot.Socket, visitor, visitorWrite, session.Token, slot, signalsOnly: signalsOnly);
            var authorization = MonitorAsync(slot.Credential, credential, key.Item2, authorized, granted, session.Token);
            try
            {
                var finished = await Task.WhenAny(uplink, downlink, authorization);
                await finished;
                if (finished == authorization)
                {
                    using var revoke = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                    revoke.CancelAfter(TimeSpan.FromSeconds(1));
                    await Task.WhenAll(CloseRevokedAsync(visitor, visitorWrite, revoke.Token),
                        CloseRevokedAsync(slot.Socket, providerWrite, revoke.Token))
                        .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    // Give the close frames time to reach the peers before canceling a
                    // pending receive, which can reset the underlying TCP connection.
                    await Task.WhenAll(uplink, downlink).WaitAsync(revoke.Token)
                        .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }
            finally
            {
                session.Cancel();
                await Task.WhenAll(uplink, downlink, authorization).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        finally { slot.Finished.TrySetResult(); }
    }

    private static string Introduction(PeerIdentity identity) => $"direct\n{identity.Id}\n{identity.MeshFingerprint}";

    private static async Task CloseRevokedAsync(WebSocket socket, SemaphoreSlim sendGate, CancellationToken token)
    {
        await sendGate.WaitAsync(token);
        try { await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Authorization revoked", token); }
        finally { sendGate.Release(); }
    }

    private static async Task MonitorAsync(PeerIdentity provider, PeerIdentity visitor, string service,
        Func<PeerIdentity, bool> authorized, Func<PeerIdentity, PeerIdentity, string, bool> granted,
        CancellationToken token)
    {
        while (authorized(provider) && authorized(visitor) && granted(provider, visitor, service))
        {
            var interval = CheckInterval(visitor, CheckInterval(provider, TimeSpan.FromSeconds(10)));
            await Task.Delay(interval, token);
        }
    }

    private static TimeSpan CheckInterval(PeerIdentity peer, TimeSpan maximum)
    {
        if (peer.Invite is not { } invite)
            return maximum;
        var remaining = invite.Expires - DateTimeOffset.UtcNow;
        return remaining < maximum ? TimeSpan.FromMilliseconds(Math.Max(1, remaining.TotalMilliseconds)) : maximum;
    }

    private static async Task CopyAsync(WebSocket from, WebSocket to, SemaphoreSlim sendGate,
        CancellationToken token, Slot? provider = null, bool signalsOnly = false)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(PeerProtocol.ChunkSize);
        try
        {
            if (provider != null && !await Forward(await provider.FirstRead!.WaitAsync(token), provider.FirstBuffer!))
                return;

            while (await Forward(await from.ReceiveAsync(buffer.AsMemory(0, PeerProtocol.ChunkSize), token), buffer))
            {
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }

        async ValueTask<bool> Forward(ValueWebSocketReceiveResult frame, byte[] bytes)
        {
            if (frame.MessageType == WebSocketMessageType.Close || signalsOnly && frame.MessageType != WebSocketMessageType.Text)
                return false;
            await sendGate.WaitAsync(token);
            try { await to.SendAsync(bytes.AsMemory(0, frame.Count), frame.MessageType, frame.EndOfMessage, token); }
            finally { sendGate.Release(); }
            return true;
        }
    }

    private sealed class Slot(WebSocket socket, PeerIdentity credential, string[] allowed, string direct)
    {
        internal WebSocket Socket { get; } = socket;
        internal PeerIdentity Credential { get; } = credential;
        internal string[] Allowed { get; } = allowed;
        internal string Direct { get; } = direct;
        internal TaskCompletionSource Claimed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal byte[]? FirstBuffer { get; set; }
        internal Task<ValueWebSocketReceiveResult>? FirstRead { get; set; }
    }
}
