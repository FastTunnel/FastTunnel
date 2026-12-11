// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Core.Config;
using FastTunnel.Core.Handlers.Server;
using FastTunnel.Core.Models;
using FastTunnel.Core.Models.Massage;
using FastTunnel.Core.Security;
using FastTunnel.Core.Server;
using FastTunnel.Core.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastTunnel.Core.Tests;

/// <summary>
/// 一户一 token 落地后的主体绑定：域名授权、单会话强制、按 account 熔断。
/// </summary>
public class SubjectBindingTests
{
    private static ClientCredential Named(string id) => ClientCredential.FromOptions(
        new ClientCredentialOptions { Id = id, Token = "tok-" + id })!;

    /// <summary>云控制面下发的租户授权；deviceId 为空表示普通云 token（无设备身份）。</summary>
    private static ClientCredential Cloud(string tenantId, string? deviceId) => ClientCredential.FromCloud(
        "tok-" + tenantId,
        new CloudTunnelGrant(
            tenantId, Array.Empty<string>(), Array.Empty<int>(), 16, null, null,
            MeshAccountId: "acct-" + tenantId,
            MeshDeviceId: deviceId));

    /// <summary>可直接喂给 <c>CloudMeshDirectory.Refresh</c> 的 mesh 授权：设备号须是 mesh-xxxxxx、指纹 64 位十六进制。</summary>
    private static CloudTunnelGrant MeshGrant(string tenantId, string deviceId) => new(
        tenantId, Array.Empty<string>(), Array.Empty<int>(), 16, null, null,
        MeshAccountId: "acct-" + tenantId,
        MeshDeviceId: deviceId,
        MeshFingerprint: new string('a', 64));

    private static FastTunnelServer Server()
        => new(NullLogger<FastTunnelServer>.Instance,
            new TestOptionsMonitor<DefaultServerConfig>(new DefaultServerConfig { WebDomain = "test.cc" }));

    private static TunnelClient Client(FastTunnelServer server)
        => new(new StubWebSocket(), server,
            new TestLoginHandler(), IPAddress.Loopback, NullLogger<TunnelClient>.Instance);

    private static LogInMassage Login(string subDomain, params string[] customDomains)
        => new()
        {
            ProtocolVersion = 0,
            Webs = new[]
            {
                new WebConfig
                {
                    SubDomain = subDomain,
                    LocalIp = "127.0.0.1",
                    LocalPort = 80,
                    WWW = customDomains,
                },
            },
        };

    private static ClientCredential Restricted() => ClientCredential.FromOptions(
        new ClientCredentialOptions
        {
            Id = "alice",
            Token = "tok-alice",
            SubDomain = "alice",
            AllowedHosts = new[] { "alice.test.cc", ".example.com" },
        })!;

    [Fact]
    public async Task 主体只能登记授权范围内的域名()
    {
        var server = Server();
        var client = Client(server);
        client.Credential = Restricted();

        await new TestLoginHandler().Run(server, client, Login("alice", "shop.example.com"));

        Assert.True(server.WebList.ContainsKey("alice.test.cc"));
        Assert.True(server.WebList.ContainsKey("shop.example.com"));
    }

    [Fact]
    public async Task 未授权的SubDomain与自定义域名都被跳过()
    {
        var server = Server();
        var client = Client(server);
        client.Credential = Restricted();

        await new TestLoginHandler().Run(server, client, Login("bob", "evil.example.net"));

        Assert.Empty(server.WebList);
    }

    [Fact]
    public async Task 未认证会话沿用原有不限制行为()
    {
        var server = Server();
        var client = Client(server);

        await new TestLoginHandler().Run(server, client, Login("anyone", "www.example.com"));

        Assert.Equal(2, server.WebList.Count);
    }

    [Fact]
    public void 同一具名主体重复登录会原子返回旧会话()
    {
        var server = Server();
        var first = Client(server);
        var second = Client(server);
        first.Credential = Named("alice");
        second.Credential = Named("alice");

        Assert.Null(server.OnClientLogin(first, enforceSingleSession: true));
        Assert.Same(first, server.OnClientLogin(second, enforceSingleSession: true));
        Assert.Equal(2, server.SnapshotClients().Count);
    }

    [Fact]
    public void 同租户不同设备云客户端各自在线不互踢()
    {
        var server = Server();
        var devA = Client(server);
        devA.Credential = Cloud("ten_alice", "dev-A");
        var devB = Client(server);
        devB.Credential = Cloud("ten_alice", "dev-B");

        // 即便 enforce 配置为 true，云凭据也只在同设备时顶号；不同设备必须共存
        Assert.Null(server.OnClientLogin(devA, enforceSingleSession: true));
        Assert.Null(server.OnClientLogin(devB, enforceSingleSession: true));

        Assert.Equal(2, server.ConnectedClientCount);

        var summary = server.BuildOnlineSummary();
        Assert.Equal(1, summary.UsersOnline);
        Assert.Equal(2, summary.ClientsOnline);
        var user = Assert.Single(summary.Users);
        // 云凭据按登录账号（MeshAccountId）归组，不再是租户 Id
        Assert.Equal("acct-ten_alice", user.Subject);
        Assert.Equal(2, user.Clients);
    }

    [Fact]
    public void 同租户同设备云客户端重连顶掉旧会话()
    {
        var server = Server();
        var first = Client(server);
        first.Credential = Cloud("ten_alice", "dev-A");
        var again = Client(server);
        again.Credential = Cloud("ten_alice", "dev-A");

        Assert.Null(server.OnClientLogin(first, enforceSingleSession: true));
        var displaced = server.OnClientLogin(again, enforceSingleSession: true);
        Assert.Same(first, displaced);
    }

    [Fact]
    public void 普通云token无设备号时多实例共存不顶号()
    {
        var server = Server();
        var one = Client(server);
        one.Credential = Cloud("ten_bob", deviceId: null);
        var two = Client(server);
        two.Credential = Cloud("ten_bob", deviceId: null);

        Assert.Null(server.OnClientLogin(one, enforceSingleSession: true));
        Assert.Null(server.OnClientLogin(two, enforceSingleSession: true));
        Assert.Equal(2, server.ConnectedClientCount);
        var summary = server.BuildOnlineSummary();
        Assert.Equal(1, summary.UsersOnline);
        Assert.Equal(2, summary.ClientsOnline);
    }

    [Fact]
    public void 仅登录心跳无隧道的云设备也计入在线客户端()
    {
        var server = Server();
        // 没有任何隧道控制会话，只有登录后周期心跳进云 mesh 名册的两台设备
        Assert.NotNull(server.CloudMesh.Refresh(MeshGrant("ten_carol", "mesh-000001")));
        Assert.NotNull(server.CloudMesh.Refresh(MeshGrant("ten_carol", "mesh-000002")));
        Assert.Equal(0, server.ConnectedClientCount);

        var summary = server.BuildOnlineSummary();
        Assert.Equal(1, summary.UsersOnline);
        Assert.Equal(2, summary.ClientsOnline);
        var user = Assert.Single(summary.Users);
        Assert.Equal("acct-ten_carol", user.Subject);
        Assert.Equal(2, user.Clients);
    }

    [Fact]
    public void 同设备既有隧道会话又有mesh心跳只计一次()
    {
        var server = Server();
        var client = Client(server);
        client.Credential = Cloud("ten_dave", "mesh-000003");
        server.OnClientLogin(client, enforceSingleSession: true);
        server.CloudMesh.Refresh(MeshGrant("ten_dave", "mesh-000003"));

        var summary = server.BuildOnlineSummary();
        Assert.Equal(1, summary.ClientsOnline);
        Assert.Equal(1, summary.UsersOnline);
    }

    [Fact]
    public void 在线视图带出每台客户端打开的服务()
    {
        var server = Server();
        var client = Client(server);
        client.Credential = Cloud("ten_eve", "mesh-00000a");
        client.AddWeb(new WebInfo
        {
            Host = "shop.test.cc",
            WebConfig = new WebConfig { LocalIp = "127.0.0.1", LocalPort = 3000 },
        });
        client.AddForward(new ForwardInfo<ForwardHandlerArg>
        {
            SSHConfig = new ForwardConfig { RemotePort = 2222, Protocol = ProtocolEnum.TCP, LocalIp = "127.0.0.1", LocalPort = 22 },
        });
        server.OnClientLogin(client, enforceSingleSession: true);
        // 同设备也在 mesh 名册里 → 应带出 L3 虚拟 IP
        server.CloudMesh.Refresh(MeshGrant("ten_eve", "mesh-00000a"));

        var summary = server.BuildOnlineSummary();
        Assert.Equal(1, summary.ClientsOnline);
        var session = Assert.Single(summary.Users[0].Sessions);
        Assert.Contains("shop.test.cc", session.Services.Webs);
        var forward = Assert.Single(session.Services.Forwards);
        Assert.Equal(2222, forward.RemotePort);
        Assert.Equal("TCP", forward.Protocol);
        Assert.NotNull(session.Services.L3Address);
    }

    [Fact]
    public void 强制断开对在线计数幂等只回收一次()
    {
        var server = Server();
        var client = Client(server);
        client.Credential = Named("alice");

        server.OnClientLogin(client, enforceSingleSession: false);
        Assert.Equal(1, server.ConnectedClientCount);

        // 第一次断开：减计数 + 摘表
        server.TerminateClient(client, "访问阻断");
        Assert.Equal(0, server.ConnectedClientCount);
        Assert.Empty(server.SnapshotClients());

        // 第二次断开（模拟被踢会话自身收尾再触发）：不得把计数压到 0 以下
        server.TerminateClient(client, "访问阻断");
        Assert.Equal(0, server.ConnectedClientCount);
    }

    [Fact]
    public void 旧版共享凭据与不同主体不触发单会话强制()
    {
        var server = Server();
        var legacy1 = Client(server);
        var legacy2 = Client(server);
        legacy1.Credential = ClientCredential.Legacy("shared");
        legacy2.Credential = ClientCredential.Legacy("shared");

        Assert.Null(server.OnClientLogin(legacy1, enforceSingleSession: true));
        Assert.Null(server.OnClientLogin(legacy2, enforceSingleSession: true));

        var bob = Client(server);
        bob.Credential = Named("bob");
        Assert.Null(server.OnClientLogin(bob, enforceSingleSession: true));
    }

    [Fact]
    public void 按account熔断只影响该主体并撤销其全部域名()
    {
        var bans = new BanRegistry(NullLogger<BanRegistry>.Instance, (string?)null);
        var audit = new AuditLog(NullLogger<AuditLog>.Instance, (DefaultServerConfig.AuditOptions?)null);
        var server = new FastTunnelServer(
            NullLogger<FastTunnelServer>.Instance,
            new TestOptionsMonitor<DefaultServerConfig>(new DefaultServerConfig { WebDomain = "test.cc" }),
            bans);
        var service = new BanService(server, bans, audit, NullLogger<BanService>.Instance);

        var alice = Client(server);
        alice.Credential = Named("alice");
        alice.Token = "tok-alice";
        var web = new WebInfo
        {
            Host = "a.test.cc", Socket = alice.webSocket,
            WebConfig = new WebConfig { LocalIp = "127.0.0.1", LocalPort = 80 }, Client = alice,
        };
        alice.AddWeb(web);
        Assert.True(server.TryRegisterWeb(web.Host, web, out _));

        var bob = Client(server);
        bob.Credential = Named("bob");
        bob.Token = "tok-bob";
        server.OnClientLogin(bob, false);
        server.OnClientLogin(alice, false);

        var result = service.Ban(new BanCommand
        {
            SubjectType = BanSubjectType.Account,
            Subject = "alice",
            Reason = "手工阻断",
        });

        Assert.True(result.Success);
        Assert.Equal(1, result.DisconnectedClients);
        Assert.True(bans.IsAccountBanned("alice"));
        Assert.False(bans.IsAccountBanned("bob"));
        Assert.False(server.WebList.ContainsKey("a.test.cc"));
        Assert.True(alice.IsOffline);
        Assert.False(bob.IsOffline);
    }

    private sealed class TestLoginHandler : LoginHandler
    {
        public TestLoginHandler() : base(NullLogger<LoginHandler>.Instance)
        {
        }

        public Task Run(FastTunnelServer server, TunnelClient client, LogInMassage message)
            => HandleLoginAsync(server, client, message, CancellationToken.None);
    }

    /// <summary>不会真正收发的最小 WebSocket：让登录流程里的日志回写能通过。</summary>
    private sealed class StubWebSocket : WebSocket
    {
        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => WebSocketState.Open;

        public override string? SubProtocol => null;

        public override void Abort()
        {
        }

        public override Task CloseAsync(
            WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public override Task CloseOutputAsync(
            WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public override void Dispose()
        {
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(
            ArraySegment<byte> buffer, CancellationToken cancellationToken)
            => Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Text, true));

        public override Task SendAsync(
            ArraySegment<byte> buffer, WebSocketMessageType messageType,
            bool endOfMessage, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public override ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(
            Memory<byte> buffer, CancellationToken cancellationToken)
            => new(new ValueWebSocketReceiveResult(0, WebSocketMessageType.Text, true));

        public override ValueTask SendAsync(
            ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType,
            bool endOfMessage, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }
}
