// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using FastTunnel.Control.Modules.Gateway.Domain;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Network.Domain;
using FastTunnel.Control.Modules.Nodes.Domain;
using FastTunnel.Control.Modules.Ops.Domain;
using FastTunnel.Control.Modules.Telemetry.Domain;
using Microsoft.EntityFrameworkCore;

namespace FastTunnel.Control.Data;

/// <summary>
/// 控制面持久化上下文（基础设施层）。
///
/// 三条跨提供方的统一约定：
/// <list type="number">
/// <item>标识符一律 snake_case，未加引号的标识符在 SQLite 与 PostgreSQL 里都会大小写折叠，
/// 用默认 PascalName 会被 Npgsql 加引号，运维手写查询与线上库就对不上。</item>
/// <item>枚举落成字符串：库里能直接读懂，租户排障时不必对照数字。部分唯一索引的 WHERE 条件
/// 直接引用这些字符串，因此两侧必须一致。</item>
/// <item>时间是 UTC <see cref="DateTime"/>。SQLite 侧映射成可字典序比较的 TEXT，
/// Npgsql 侧映射成 <c>timestamptz</c>（Kind 非 Utc 写入即抛）。不用 <see cref="DateTimeOffset"/>，
/// 因为 SQLite 上它的比较语义不可靠。</item>
/// </list>
/// </summary>
public abstract class ControlDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<TenantMember> TenantMembers => Set<TenantMember>();
    public DbSet<LoginToken> LoginTokens => Set<LoginToken>();

    public DbSet<Device> Devices => Set<Device>();
    public DbSet<AuthKey> AuthKeys => Set<AuthKey>();
    public DbSet<DeviceChallenge> DeviceChallenges => Set<DeviceChallenge>();
    public DbSet<AclRule> AclRules => Set<AclRule>();
    public DbSet<Revocation> Revocations => Set<Revocation>();

    public DbSet<DomainReservation> DomainReservations => Set<DomainReservation>();
    public DbSet<TcpAddressReservation> TcpAddresses => Set<TcpAddressReservation>();
    public DbSet<Edge> Edges => Set<Edge>();
    public DbSet<Lease> Leases => Set<Lease>();
    public DbSet<TlsCertificate> Certificates => Set<TlsCertificate>();

    public DbSet<DataNode> Nodes => Set<DataNode>();
    public DbSet<GlobalSequence> GlobalSequences => Set<GlobalSequence>();

    public DbSet<UsageHourly> Usage => Set<UsageHourly>();
    public DbSet<UsageBatch> UsageBatches => Set<UsageBatch>();
    public DbSet<BrowserSession> Sessions => Set<BrowserSession>();
    public DbSet<AuditEntry> AuditEvents => Set<AuditEntry>();
    public DbSet<BackgroundOperation> Operations => Set<BackgroundOperation>();
    public DbSet<IdempotencyRecord> IdempotencyKeys => Set<IdempotencyRecord>();

    public DbSet<Report> Reports => Set<Report>();
    public DbSet<PlatformMember> PlatformMembers => Set<PlatformMember>();
    public DbSet<PlatformSetting> PlatformSettings => Set<PlatformSetting>();

    /// <summary>
    /// 乐观并发列由这里统一递增，业务代码不再手写 <c>Version + 1</c>：漏一次就等于
    /// 该实体的版本前置条件永久失效，而「客户端刷新后仍覆盖别人的写入」这类问题在测试里看不出来。
    /// 只处理 Modified：新增行由实体自身赋初值，删除行不再需要版本。
    /// </summary>
    private void BumpConcurrencyTokens()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State != EntityState.Modified)
            {
                continue;
            }
            var property = entry.Metadata.FindProperty("Version");
            if (property is not { IsConcurrencyToken: true })
            {
                continue;
            }
            var current = entry.Property("Version").CurrentValue;
            entry.Property("Version").CurrentValue = current is long value ? checked(value + 1) : 1L;
        }
    }

    public override int SaveChanges()
    {
        BumpConcurrencyTokens();
        return base.SaveChanges();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        BumpConcurrencyTokens();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        BumpConcurrencyTokens();
        return base.SaveChangesAsync(cancellationToken);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        BumpConcurrencyTokens();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        // 命名约定在末尾统一套用：索引名要拿到 ToTable 之后的表名，先跑会生成旧名。

        model.Entity<Account>(x =>
        {
            x.ToTable("account");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.Email).HasMaxLength(320).IsRequired();
            x.Property(e => e.NormalizedEmail).HasMaxLength(320).IsRequired();
            x.Property(e => e.DisplayName).HasMaxLength(200);
            x.Property(e => e.PasswordHash).HasMaxLength(512);
            x.Property(e => e.SecurityStamp).HasMaxLength(128);
            x.Property(e => e.AuthenticatorKey).HasMaxLength(128);
            x.Property(e => e.Status).HasConversion<string>().HasMaxLength(32);
            // 唯一性建在规范化列上：原始邮箱保留用户写法，判定只看规范形式。
            x.HasIndex(e => e.NormalizedEmail).IsUnique();
            x.HasIndex(e => e.Status);
            x.Property(e => e.Version).IsConcurrencyToken();
        });

        model.Entity<Tenant>(x =>
        {
            x.ToTable("tenant");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.Slug).HasMaxLength(63).IsRequired();
            x.Property(e => e.Name).HasMaxLength(200).IsRequired();
            x.Property(e => e.OwnerAccountId).HasMaxLength(40).IsRequired();
            x.Property(e => e.Plan).HasMaxLength(32);
            x.Property(e => e.Cidr).HasMaxLength(64);
            x.Property(e => e.Status).HasConversion<string>().HasMaxLength(32);
            x.Property(e => e.SuspensionReason).HasMaxLength(500);
            x.HasIndex(e => e.Slug).IsUnique();
            x.HasIndex(e => e.OwnerAccountId);
            x.HasAlternateKey(e => new { e.Id, e.Slug });
            x.HasOne(e => e.Owner).WithMany().HasForeignKey(e => e.OwnerAccountId).OnDelete(DeleteBehavior.Restrict);
            x.Property(e => e.Version).IsConcurrencyToken();
        });

        model.Entity<TenantMember>(x =>
        {
            x.ToTable("tenant_member");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40).IsRequired();
            x.Property(e => e.AccountId).HasMaxLength(40).IsRequired();
            x.Property(e => e.Role).HasConversion<string>().HasMaxLength(16);
            x.HasIndex(e => new { e.TenantId, e.AccountId }).IsUnique();
            x.HasIndex(e => e.AccountId);
            x.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
            x.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<LoginToken>(x =>
        {
            x.ToTable("login_token");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.AccountId).HasMaxLength(40).IsRequired();
            x.Property(e => e.Purpose).HasConversion<string>().HasMaxLength(32);
            x.Property(e => e.TokenDigest).HasMaxLength(80).IsRequired();
            x.Property(e => e.Ip).HasMaxLength(45);
            x.HasIndex(e => e.TokenDigest).IsUnique();
            x.HasIndex(e => new { e.AccountId, e.Purpose });
            x.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<Device>(x =>
        {
            x.ToTable("device");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40).IsRequired();
            x.Property(e => e.Name).HasMaxLength(63).IsRequired();
            x.Property(e => e.Hostname).HasMaxLength(253);
            x.Property(e => e.Os).HasMaxLength(64);
            x.Property(e => e.Arch).HasMaxLength(32);
            x.Property(e => e.ClientVersion).HasMaxLength(64);
            x.Property(e => e.VirtualIp).HasMaxLength(45);
            x.Property(e => e.NodeId).HasMaxLength(40);
            x.Property(e => e.WireGuardPublicKey).HasMaxLength(64).IsRequired();
            x.Property(e => e.SessionPublicKey).HasMaxLength(64).IsRequired();
            x.Property(e => e.EnrollKeyId).HasMaxLength(40);
            x.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.RevokedReason).HasMaxLength(500);
            // 设备名按网络唯一（撤销后可回收），公钥全局唯一（名册按公钥寻址）。
            x.HasIndex(e => new { e.TenantId, e.Name }).IsUnique().HasFilter("revoked_at IS NULL");
            x.HasIndex(e => e.WireGuardPublicKey).IsUnique();
            // 入网幂等：同一入网码 + 同一公钥只能落一条记录，响应丢失后重试恢复同一设备。
            x.HasIndex(e => new { e.EnrollKeyId, e.WireGuardPublicKey }).IsUnique().HasFilter("enroll_key_id IS NOT NULL");
            x.HasIndex(e => e.TenantId);
            x.HasIndex(e => e.NodeId);
            x.HasAlternateKey(e => new { e.TenantId, e.Id });
            x.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
            x.Property(e => e.Version).IsConcurrencyToken();
        });

        model.Entity<AuthKey>(x =>
        {
            x.ToTable("auth_key");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40);
            x.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.Label).HasMaxLength(200);
            x.Property(e => e.SecretDigest).HasMaxLength(80).IsRequired();
            x.Property(e => e.SecretHint).HasMaxLength(32).IsRequired();
            x.Property(e => e.UsedDeviceId).HasMaxLength(40);
            x.Property(e => e.OwnerAccountId).HasMaxLength(40);
            x.Property(e => e.CreatedByAccountId).HasMaxLength(40);
            x.Property(e => e.RevokedReason).HasMaxLength(500);
            x.Property(e => e.AffectedSummary).HasMaxLength(500);
            x.HasIndex(e => e.SecretDigest).IsUnique();
            x.HasIndex(e => new { e.TenantId, e.Kind });
            x.HasAlternateKey(e => new { e.TenantId, e.Id });
            x.Property(e => e.Version).IsConcurrencyToken();
        });

        model.Entity<DeviceChallenge>(x =>
        {
            x.ToTable("device_challenge");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TokenDigest).HasMaxLength(80).IsRequired();
            x.Property(e => e.TenantId).HasMaxLength(40);
            x.Property(e => e.DeviceId).HasMaxLength(40);
            x.Property(e => e.SessionPublicKey).HasMaxLength(64);
            x.Property(e => e.ApprovedByAccountId).HasMaxLength(40);
            x.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.ClientIp).HasMaxLength(45);
            x.HasIndex(e => e.TokenDigest).IsUnique();
            x.HasIndex(e => new { e.State, e.ExpiresAt });
        });

        model.Entity<AclRule>(x =>
        {
            x.ToTable("acl_rule");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40).IsRequired();
            x.Property(e => e.Action).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.Description).HasMaxLength(500);
            x.HasIndex(e => new { e.TenantId, e.Priority });
            x.HasAlternateKey(e => new { e.TenantId, e.Id });
            x.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
            x.Property(e => e.Version).IsConcurrencyToken();
        });

        model.Entity<Revocation>(x =>
        {
            x.ToTable("revocation");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40).IsRequired();
            x.Property(e => e.DeviceId).HasMaxLength(40).IsRequired();
            x.Property(e => e.WireGuardPublicKey).HasMaxLength(64);
            x.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.Reason).HasMaxLength(500);
            // 快照按 (租户, 撤销时间) 取增量，清理作业按 PurgeAt 扫描。
            x.HasIndex(e => new { e.TenantId, e.RevokedAt });
            x.HasIndex(e => e.PurgeAt);
        });

        model.Entity<DomainReservation>(x =>
        {
            x.ToTable("domain_reservation");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40).IsRequired();
            x.Property(e => e.Hostname).HasMaxLength(253).IsRequired();
            x.Property(e => e.Kind).HasConversion<string>().HasMaxLength(24);
            x.Property(e => e.State).HasConversion<string>().HasMaxLength(32);
            x.Property(e => e.UsageState).HasConversion<string>().HasMaxLength(24);
            x.Property(e => e.CnameTarget).HasMaxLength(253);
            x.Property(e => e.LastDnsError).HasMaxLength(1000);
            x.Property(e => e.NeedsActionReason).HasMaxLength(500);
            x.Property(e => e.Description).HasMaxLength(500);
            x.Property(e => e.CertificateId).HasMaxLength(40);
            // 规范化域名全局唯一：并发申请同名只成功一次，由数据库裁决。
            x.HasIndex(e => e.Hostname).IsUnique();
            x.HasIndex(e => new { e.TenantId, e.State });
            x.HasIndex(e => e.CnameTarget).IsUnique().HasFilter("cname_target IS NOT NULL");
            x.HasAlternateKey(e => new { e.TenantId, e.Id });
            x.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
            x.Property(e => e.Version).IsConcurrencyToken();
        });

        model.Entity<TcpAddressReservation>(x =>
        {
            x.ToTable("tcp_address_reservation");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40).IsRequired();
            x.Property(e => e.Region).HasMaxLength(64).IsRequired();
            x.Property(e => e.Hostname).HasMaxLength(253).IsRequired();
            x.Property(e => e.ListenDomain).HasMaxLength(253).IsRequired();
            x.Property(e => e.State).HasConversion<string>().HasMaxLength(24);
            x.Property(e => e.UsageState).HasConversion<string>().HasMaxLength(24);
            x.Property(e => e.Description).HasMaxLength(500);
            x.Property(e => e.NeedsActionReason).HasMaxLength(500);
            // 端口池按真实监听冲突域约束，防止不同 DNS 名解析到同一监听地址时重复占用。
            x.HasIndex(e => new { e.ListenDomain, e.Port }).IsUnique().HasFilter("released_at IS NULL");
            x.HasIndex(e => new { e.TenantId, e.Region });
            x.HasAlternateKey(e => new { e.TenantId, e.Id });
            x.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
            x.Property(e => e.Version).IsConcurrencyToken();
        });

        model.Entity<Edge>(x =>
        {
            x.ToTable("edge");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40).IsRequired();
            x.Property(e => e.DeviceId).HasMaxLength(40).IsRequired();
            x.Property(e => e.Protocol).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.Name).HasMaxLength(200);
            x.Property(e => e.LocalAddr).HasMaxLength(253);
            x.Property(e => e.BasicAuthUser).HasMaxLength(200);
            x.Property(e => e.BasicAuthHash).HasMaxLength(512);
            x.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.DesiredState).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.DisabledBy).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.StateReason).HasMaxLength(1000);
            x.Property(e => e.Description).HasMaxLength(500);
            x.Property(e => e.DomainReservationId).HasMaxLength(40);
            x.Property(e => e.TcpAddressId).HasMaxLength(40);
            x.Property(e => e.NodeId).HasMaxLength(40);
            x.Property(e => e.LeaseId).HasMaxLength(40);
            // 首批每个地址只允许一个有效端点，同一地址并发绑定返回当前冲突。
            x.HasIndex(e => e.DomainReservationId).IsUnique()
                .HasFilter("domain_reservation_id IS NOT NULL AND state IN ('Pending','Active') AND deleted_at IS NULL");
            x.HasIndex(e => e.TcpAddressId).IsUnique()
                .HasFilter("tcp_address_id IS NOT NULL AND state IN ('Pending','Active') AND deleted_at IS NULL");
            x.HasIndex(e => new { e.TenantId, e.State });
            x.HasIndex(e => e.DeviceId);
            // 含租户的复合外键：入口不能指向其他租户的设备或地址资源。
            x.HasOne<Device>().WithMany().HasForeignKey(e => new { e.TenantId, e.DeviceId })
                .HasPrincipalKey("TenantId", "Id").OnDelete(DeleteBehavior.Cascade);
            x.HasOne<DomainReservation>().WithMany().HasForeignKey(e => new { e.TenantId, e.DomainReservationId })
                .HasPrincipalKey("TenantId", "Id").OnDelete(DeleteBehavior.Restrict);
            x.HasOne<TcpAddressReservation>().WithMany().HasForeignKey(e => new { e.TenantId, e.TcpAddressId })
                .HasPrincipalKey("TenantId", "Id").OnDelete(DeleteBehavior.Restrict);
            x.Property(e => e.Version).IsConcurrencyToken();
        });

        model.Entity<Lease>(x =>
        {
            x.ToTable("lease");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40);
            x.Property(e => e.NodeId).HasMaxLength(40);
            x.Property(e => e.EdgeId).HasMaxLength(40);
            x.Property(e => e.DeviceId).HasMaxLength(40);
            x.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.Value).HasMaxLength(253).IsRequired();
            // 部分唯一索引：同一个值只能有一个未释放租约，历史记录仍可保留。
            // WHERE 语法在 SQLite 与 PostgreSQL 一致。
            x.HasIndex(e => new { e.Kind, e.Value }).IsUnique().HasFilter("released_at IS NULL");
            x.HasIndex(e => e.TenantId);
            x.HasIndex(e => e.ExpiresAt);
            x.HasIndex(e => e.EdgeId);
        });

        model.Entity<TlsCertificate>(x =>
        {
            x.ToTable("certificate");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40);
            x.Property(e => e.Hostname).HasMaxLength(253).IsRequired();
            x.Property(e => e.ChainPem).IsRequired();
            x.Property(e => e.PrivateKeyRef).HasMaxLength(500);
            x.Property(e => e.Issuer).HasMaxLength(200);
            x.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.LastError).HasMaxLength(1000);
            x.HasIndex(e => new { e.Hostname, e.NotAfter });
            x.HasIndex(e => e.State);
        });

        model.Entity<DataNode>(x =>
        {
            x.ToTable("node");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.Name).HasMaxLength(200).IsRequired();
            x.Property(e => e.Region).HasMaxLength(64);
            x.Property(e => e.PublicAddr).HasMaxLength(253).IsRequired();
            x.Property(e => e.EdgeDomain).HasMaxLength(253);
            x.Property(e => e.ListenDomain).HasMaxLength(253).IsRequired();
            x.Property(e => e.Role).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.SecretDigest).HasMaxLength(80);
            x.Property(e => e.PendingSecretDigest).HasMaxLength(80);
            x.Property(e => e.BootstrapKeyId).HasMaxLength(40);
            x.Property(e => e.SecretFingerprint).HasMaxLength(80);
            x.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.StatusReason).HasMaxLength(500);
            x.Property(e => e.ClientVersion).HasMaxLength(64);
            x.Property(e => e.LastError).HasMaxLength(1000);
            x.HasIndex(e => e.Name).IsUnique();
            x.HasIndex(e => e.SecretDigest).IsUnique().HasFilter("secret_digest IS NOT NULL");
            x.HasIndex(e => e.Status);
            x.HasIndex(e => new { e.Region, e.Status });
            x.Property(e => e.Version).IsConcurrencyToken();
        });

        model.Entity<GlobalSequence>(x =>
        {
            x.ToTable("global_sequence");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.Version).IsConcurrencyToken();
        });

        model.Entity<UsageHourly>(x =>
        {
            x.ToTable("usage_hourly");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(48);
            x.Property(e => e.TenantId).HasMaxLength(40).IsRequired();
            // 可空列参与唯一约束时 PostgreSQL 视 NULL 互不相等、SQLite 视相等，
            // 所以这两列用空串表示「无归属」，两侧才能得到同一条聚合记录。
            x.Property(e => e.NodeId).HasMaxLength(40).IsRequired();
            x.Property(e => e.DeviceId).HasMaxLength(40).IsRequired();
            x.Property(e => e.Protocol).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.Kind).HasConversion<string>().HasMaxLength(24);
            x.HasIndex(e => new { e.TenantId, e.NodeId, e.DeviceId, e.Protocol, e.Kind, e.BucketStart }).IsUnique();
            x.HasIndex(e => new { e.TenantId, e.BucketStart });
        });

        model.Entity<UsageBatch>(x =>
        {
            x.ToTable("usage_batch");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(48);
            x.Property(e => e.BatchId).HasMaxLength(64).IsRequired();
            x.Property(e => e.NodeId).HasMaxLength(40).IsRequired();
            x.HasIndex(e => e.BatchId).IsUnique();
            x.HasIndex(e => e.AcceptedAt);
        });

        model.Entity<BrowserSession>(x =>
        {
            x.ToTable("browser_session");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.AccountId).HasMaxLength(40).IsRequired();
            x.Property(e => e.FamilyId).HasMaxLength(40).IsRequired();
            x.Property(e => e.RefreshDigest).HasMaxLength(80).IsRequired();
            x.Property(e => e.PreviousRefreshDigest).HasMaxLength(80);
            x.Property(e => e.CsrfDigest).HasMaxLength(80);
            x.Property(e => e.Ip).HasMaxLength(45);
            x.Property(e => e.UserAgent).HasMaxLength(512);
            x.Property(e => e.RevokedReason).HasMaxLength(500);
            x.HasIndex(e => e.RefreshDigest).IsUnique();
            x.HasIndex(e => new { e.AccountId, e.FamilyId });
            x.HasIndex(e => e.ExpiresAt);
            x.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<AuditEntry>(x =>
        {
            x.ToTable("audit_event");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40);
            x.Property(e => e.ActorType).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.ActorId).HasMaxLength(40);
            x.Property(e => e.TicketId).HasMaxLength(40);
            x.Property(e => e.Action).HasMaxLength(64).IsRequired();
            x.Property(e => e.TargetType).HasMaxLength(32);
            x.Property(e => e.TargetId).HasMaxLength(253);
            x.Property(e => e.Ip).HasMaxLength(45);
            x.Property(e => e.RequestId).HasMaxLength(64);
            x.HasIndex(e => new { e.TenantId, e.CreatedAt });
            x.HasIndex(e => e.CreatedAt);
            x.HasIndex(e => e.RequestId);
            x.HasIndex(e => e.TicketId);
        });

        model.Entity<BackgroundOperation>(x =>
        {
            x.ToTable("background_operation");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.TenantId).HasMaxLength(40);
            x.Property(e => e.Kind).HasMaxLength(48).IsRequired();
            x.Property(e => e.EventId).HasMaxLength(128).IsRequired();
            x.Property(e => e.TargetType).HasMaxLength(32);
            x.Property(e => e.TargetId).HasMaxLength(253);
            x.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.LastError).HasMaxLength(1000);
            x.Property(e => e.Result).HasMaxLength(1000);
            // 事件 ID 唯一是「按事件 ID 去重」的落点：重复入队不会重复执行外部调用。
            x.HasIndex(e => e.EventId).IsUnique();
            x.HasIndex(e => new { e.State, e.NextAttemptAt });
            x.HasIndex(e => new { e.TenantId, e.CreatedAt });
        });

        model.Entity<IdempotencyRecord>(x =>
        {
            x.ToTable("idempotency_record");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.Scope).HasMaxLength(160).IsRequired();
            x.Property(e => e.Key).HasMaxLength(128).IsRequired();
            x.Property(e => e.RequestDigest).HasMaxLength(80).IsRequired();
            x.HasIndex(e => new { e.Scope, e.Key }).IsUnique();
            x.HasIndex(e => e.ExpiresAt);
        });

        model.Entity<Report>(x =>
        {
            x.ToTable("report");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.Reference).HasMaxLength(32).IsRequired();
            x.Property(e => e.TargetUrl).HasMaxLength(2000).IsRequired();
            x.Property(e => e.NormalizedHost).HasMaxLength(253).IsRequired();
            x.Property(e => e.TenantId).HasMaxLength(40);
            x.Property(e => e.EdgeId).HasMaxLength(40);
            x.Property(e => e.NodeId).HasMaxLength(40);
            x.Property(e => e.Reason).HasConversion<string>().HasMaxLength(24);
            x.Property(e => e.State).HasConversion<string>().HasMaxLength(24);
            x.Property(e => e.Priority).HasConversion<string>().HasMaxLength(16);
            x.Property(e => e.Disposal).HasConversion<string>().HasMaxLength(24);
            x.Property(e => e.Contact).HasMaxLength(320);
            x.Property(e => e.EvidenceSummary).HasMaxLength(2000);
            x.Property(e => e.ResolutionNote).HasMaxLength(2000);
            x.Property(e => e.AssigneeAccountId).HasMaxLength(40);
            x.HasIndex(e => e.Reference).IsUnique();
            x.HasIndex(e => new { e.State, e.Priority, e.CreatedAt });
            x.HasIndex(e => e.NormalizedHost);
            x.HasIndex(e => e.TenantId);
            x.Property(e => e.Version).IsConcurrencyToken();
        });

        model.Entity<PlatformMember>(x =>
        {
            x.ToTable("platform_member");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.AccountId).HasMaxLength(40).IsRequired();
            x.Property(e => e.Role).HasConversion<string>().HasMaxLength(24);
            x.HasIndex(e => e.AccountId).IsUnique();
            x.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<PlatformSetting>(x =>
        {
            x.ToTable("platform_setting");
            x.HasKey(e => e.Id);
            x.Property(e => e.Id).HasMaxLength(40);
            x.Property(e => e.Key).HasMaxLength(64).IsRequired();
            x.Property(e => e.Value).HasMaxLength(2000).IsRequired();
            x.Property(e => e.ScopeTenantIds).HasMaxLength(2000);
            x.Property(e => e.ChangeReason).HasMaxLength(500);
            x.Property(e => e.ChangedByAccountId).HasMaxLength(40);
            x.HasIndex(e => e.Key).IsUnique();
        });

        model.SnakeCase();
    }
}

/// <summary>
/// SQLite 提供方的上下文。规范第 4 节要求「同一模型变更同步生成两套迁移」，
/// 而 EF Core 按迁移类的 <c>MigrationAttribute.Context</c> 过滤，所以两个提供方各用一个上下文类、
/// 各自一套迁移与快照，共用上面这一份模型配置。默认部署形态：单实例 + 持久卷。
/// </summary>
public sealed class SqliteControlDbContext(DbContextOptions<SqliteControlDbContext> options) : ControlDbContext(options);

/// <summary>PostgreSQL 提供方的上下文，供部署者接入自运维数据库；连接串由环境或机密配置提供。</summary>
public sealed class PostgresControlDbContext(DbContextOptions<PostgresControlDbContext> options) : ControlDbContext(options);
