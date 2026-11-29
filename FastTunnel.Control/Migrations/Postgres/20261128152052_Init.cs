using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FastTunnel.Control.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class Init : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "account",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    normalized_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    password_hash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    security_stamp = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    email_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    email_confirmed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    two_factor_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    authenticator_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    activation_expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    lockout_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    access_failed_count = table.Column<int>(type: "integer", nullable: false),
                    lockout_end = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deletion_requested_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_login_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_account", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "audit_entry",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    actor_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    actor_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ticket_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    target_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    target_id = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    detail = table.Column<string>(type: "text", nullable: true),
                    ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                    request_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_entry", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "auth_key",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    secret_digest = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    secret_hint = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    scopes = table.Column<List<string>>(type: "text[]", nullable: false),
                    owner_account_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    created_by_account_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    single_use = table.Column<bool>(type: "boolean", nullable: false),
                    used_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    used_device_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_used_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    affected_summary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_auth_key", x => x.id);
                    table.UniqueConstraint("AK_auth_key_tenant_id_id", x => new { x.tenant_id, x.id });
                });

            migrationBuilder.CreateTable(
                name: "background_operation",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    kind = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    target_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    target_id = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    event_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    max_attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    result = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    payload = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_background_operation", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "data_node",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    region = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    public_addr = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    bin_port = table.Column<int>(type: "integer", nullable: false),
                    edge_domain = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    port_pool_start = table.Column<int>(type: "integer", nullable: false),
                    port_pool_end = table.Column<int>(type: "integer", nullable: false),
                    listen_domain = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    capabilities = table.Column<List<string>>(type: "text[]", nullable: false),
                    secret_digest = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    pending_secret_digest = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    secret_rotated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    bootstrap_key_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    secret_fingerprint = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    client_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    enrolled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_heartbeat_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    snapshot_version = table.Column<long>(type: "bigint", nullable: false),
                    applied_policy_version = table.Column<long>(type: "bigint", nullable: false),
                    online_devices = table.Column<int>(type: "integer", nullable: false),
                    active_edges = table.Column<int>(type: "integer", nullable: false),
                    active_connections = table.Column<int>(type: "integer", nullable: false),
                    bytes_in = table.Column<long>(type: "bigint", nullable: false),
                    bytes_out = table.Column<long>(type: "bigint", nullable: false),
                    last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    tenant_count = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_data_node", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "device_challenge",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    token_digest = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    device_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    session_public_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    approved_by_account_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    consumed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    client_ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_challenge", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "global_sequence",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    policy_revision = table.Column<long>(type: "bigint", nullable: false),
                    snapshot_revision = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_global_sequence", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "idempotency_record",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    scope = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    request_digest = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    http_status = table.Column<int>(type: "integer", nullable: false),
                    response_body = table.Column<string>(type: "text", nullable: true),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_idempotency_record", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "lease",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    edge_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    device_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    node_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    value = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    epoch = table.Column<long>(type: "bigint", nullable: false),
                    acquired_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    confirmed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    released_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    isolation_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lease", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "platform_setting",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    value = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    scope_tenant_ids = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    change_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    changed_by_account_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_setting", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "report",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    reference = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    target_url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    normalized_host = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    edge_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    node_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    reason = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    detail = table.Column<string>(type: "text", nullable: false),
                    contact = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    priority = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    assignee_account_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    evidence_summary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    resolution_note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    disposal = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    edge_confirmed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    lease_hard_stop_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_report", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "revocation",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    device_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    wire_guard_public_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    purge_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_revocation", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tls_certificate",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    hostname = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    chain_pem = table.Column<string>(type: "text", nullable: false),
                    private_key_ref = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    issuer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    not_before = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    not_after = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    renewed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    next_retry_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deployed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tls_certificate", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "usage_batch",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    batch_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    node_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    item_count = table.Column<int>(type: "integer", nullable: false),
                    total_bytes = table.Column<long>(type: "bigint", nullable: false),
                    accepted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    first_seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_usage_batch", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "usage_hourly",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    node_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    device_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    protocol = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    bucket_start = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    bytes_in = table.Column<long>(type: "bigint", nullable: false),
                    bytes_out = table.Column<long>(type: "bigint", nullable: false),
                    requests = table.Column<long>(type: "bigint", nullable: false),
                    peak_connections = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_usage_hourly", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "browser_session",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    account_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    family_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    refresh_digest = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    previous_refresh_digest = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    previous_expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    csrf_digest = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_used_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                    user_agent = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_browser_session", x => x.id);
                    table.ForeignKey(
                        name: "FK_browser_session_account_account_id",
                        column: x => x.account_id,
                        principalTable: "account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "login_token",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    account_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    purpose = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    token_digest = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    consumed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_login_token", x => x.id);
                    table.ForeignKey(
                        name: "FK_login_token_account_account_id",
                        column: x => x.account_id,
                        principalTable: "account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "platform_member",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    account_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    role = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_member", x => x.id);
                    table.ForeignKey(
                        name: "FK_platform_member_account_account_id",
                        column: x => x.account_id,
                        principalTable: "account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tenant",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    slug = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    owner_account_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    plan = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    cidr = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    p2p_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    tcp_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    suspension_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    max_devices = table.Column<int>(type: "integer", nullable: false),
                    max_edges = table.Column<int>(type: "integer", nullable: false),
                    max_tcp_udp_ports = table.Column<int>(type: "integer", nullable: false),
                    max_domains = table.Column<int>(type: "integer", nullable: false),
                    max_bandwidth_mbps = table.Column<int>(type: "integer", nullable: false),
                    max_monthly_bytes = table.Column<long>(type: "bigint", nullable: false),
                    max_concurrent_sessions = table.Column<int>(type: "integer", nullable: false),
                    max_relay_monthly_bytes = table.Column<long>(type: "bigint", nullable: false),
                    policy_version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant", x => x.id);
                    table.UniqueConstraint("AK_tenant_id_slug", x => new { x.id, x.slug });
                    table.ForeignKey(
                        name: "FK_tenant_account_owner_account_id",
                        column: x => x.owner_account_id,
                        principalTable: "account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "acl_rule",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    src = table.Column<List<string>>(type: "text[]", nullable: false),
                    dst = table.Column<List<string>>(type: "text[]", nullable: false),
                    ports = table.Column<List<string>>(type: "text[]", nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_acl_rule", x => x.id);
                    table.UniqueConstraint("AK_acl_rule_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "FK_acl_rule_tenant_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenant",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "device",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    hostname = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    os = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    arch = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    client_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    wire_guard_public_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    session_public_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    enroll_key_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    virtual_ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                    node_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ephemeral = table.Column<bool>(type: "boolean", nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    tags = table.Column<List<string>>(type: "text[]", nullable: false),
                    applied_policy_version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device", x => x.id);
                    table.UniqueConstraint("AK_device_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "FK_device_tenant_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenant",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "domain_reservation",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    hostname = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    usage_state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    cname_target = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    cname_requested_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cname_checked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_dns_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    certificate_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    verified_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    available_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    needs_action_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    isolation_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    released_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_domain_reservation", x => x.id);
                    table.UniqueConstraint("AK_domain_reservation_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "FK_domain_reservation_tenant_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenant",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tcp_address_reservation",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    region = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    hostname = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    port = table.Column<int>(type: "integer", nullable: false),
                    listen_domain = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    usage_state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    needs_action_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    isolation_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    released_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tcp_address_reservation", x => x.id);
                    table.UniqueConstraint("AK_tcp_address_reservation_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "FK_tcp_address_reservation_tenant_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenant",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tenant_member",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    account_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    allow_self_enroll = table.Column<bool>(type: "boolean", nullable: false),
                    allow_endpoint_publish = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    invited_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_member", x => x.id);
                    table.ForeignKey(
                        name: "FK_tenant_member_account_account_id",
                        column: x => x.account_id,
                        principalTable: "account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_tenant_member_tenant_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenant",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "edge",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    device_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    protocol = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    domain_reservation_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    tcp_address_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    local_addr = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    require_basic_auth = table.Column<bool>(type: "boolean", nullable: false),
                    basic_auth_user = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    basic_auth_hash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    desired_state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    disabled_by = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    state_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    state_observed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    node_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    lease_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    lease_epoch = table.Column<long>(type: "bigint", nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_edge", x => x.id);
                    table.ForeignKey(
                        name: "FK_edge_device_tenant_id_device_id",
                        columns: x => new { x.tenant_id, x.device_id },
                        principalTable: "device",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_edge_domain_reservation_tenant_id_domain_reservation_id",
                        columns: x => new { x.tenant_id, x.domain_reservation_id },
                        principalTable: "domain_reservation",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_edge_tcp_address_reservation_tenant_id_tcp_address_id",
                        columns: x => new { x.tenant_id, x.tcp_address_id },
                        principalTable: "tcp_address_reservation",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_account_normalized_email",
                table: "account",
                column: "normalized_email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_account_status",
                table: "account",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_acl_rule_tenant_id_priority",
                table: "acl_rule",
                columns: new[] { "tenant_id", "priority" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_entry_created_at",
                table: "audit_entry",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_audit_entry_request_id",
                table: "audit_entry",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "ix_audit_entry_tenant_id_created_at",
                table: "audit_entry",
                columns: new[] { "tenant_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_entry_ticket_id",
                table: "audit_entry",
                column: "ticket_id");

            migrationBuilder.CreateIndex(
                name: "ix_auth_key_secret_digest",
                table: "auth_key",
                column: "secret_digest",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_auth_key_tenant_id_kind",
                table: "auth_key",
                columns: new[] { "tenant_id", "kind" });

            migrationBuilder.CreateIndex(
                name: "ix_background_operation_event_id",
                table: "background_operation",
                column: "event_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_background_operation_state_next_attempt_at",
                table: "background_operation",
                columns: new[] { "state", "next_attempt_at" });

            migrationBuilder.CreateIndex(
                name: "ix_background_operation_tenant_id_created_at",
                table: "background_operation",
                columns: new[] { "tenant_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_browser_session_account_id_family_id",
                table: "browser_session",
                columns: new[] { "account_id", "family_id" });

            migrationBuilder.CreateIndex(
                name: "ix_browser_session_expires_at",
                table: "browser_session",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_browser_session_refresh_digest",
                table: "browser_session",
                column: "refresh_digest",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_data_node_name",
                table: "data_node",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_data_node_region_status",
                table: "data_node",
                columns: new[] { "region", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_data_node_secret_digest",
                table: "data_node",
                column: "secret_digest",
                unique: true,
                filter: "secret_digest IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_data_node_status",
                table: "data_node",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_device_enroll_key_id_wire_guard_public_key",
                table: "device",
                columns: new[] { "enroll_key_id", "wire_guard_public_key" },
                unique: true,
                filter: "enroll_key_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_device_node_id",
                table: "device",
                column: "node_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_tenant_id",
                table: "device",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_tenant_id_name",
                table: "device",
                columns: new[] { "tenant_id", "name" },
                unique: true,
                filter: "revoked_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_device_wire_guard_public_key",
                table: "device",
                column: "wire_guard_public_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_device_challenge_state_expires_at",
                table: "device_challenge",
                columns: new[] { "state", "expires_at" });

            migrationBuilder.CreateIndex(
                name: "ix_device_challenge_token_digest",
                table: "device_challenge",
                column: "token_digest",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_domain_reservation_cname_target",
                table: "domain_reservation",
                column: "cname_target",
                unique: true,
                filter: "cname_target IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_domain_reservation_hostname",
                table: "domain_reservation",
                column: "hostname",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_domain_reservation_tenant_id_state",
                table: "domain_reservation",
                columns: new[] { "tenant_id", "state" });

            migrationBuilder.CreateIndex(
                name: "ix_edge_device_id",
                table: "edge",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "ix_edge_domain_reservation_id",
                table: "edge",
                column: "domain_reservation_id",
                unique: true,
                filter: "domain_reservation_id IS NOT NULL AND state IN ('Pending','Active') AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_edge_tcp_address_id",
                table: "edge",
                column: "tcp_address_id",
                unique: true,
                filter: "tcp_address_id IS NOT NULL AND state IN ('Pending','Active') AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_edge_tenant_id_device_id",
                table: "edge",
                columns: new[] { "tenant_id", "device_id" });

            migrationBuilder.CreateIndex(
                name: "ix_edge_tenant_id_domain_reservation_id",
                table: "edge",
                columns: new[] { "tenant_id", "domain_reservation_id" });

            migrationBuilder.CreateIndex(
                name: "ix_edge_tenant_id_state",
                table: "edge",
                columns: new[] { "tenant_id", "state" });

            migrationBuilder.CreateIndex(
                name: "ix_edge_tenant_id_tcp_address_id",
                table: "edge",
                columns: new[] { "tenant_id", "tcp_address_id" });

            migrationBuilder.CreateIndex(
                name: "ix_idempotency_record_expires_at",
                table: "idempotency_record",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_idempotency_record_scope_key",
                table: "idempotency_record",
                columns: new[] { "scope", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_lease_edge_id",
                table: "lease",
                column: "edge_id");

            migrationBuilder.CreateIndex(
                name: "ix_lease_expires_at",
                table: "lease",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_lease_kind_value",
                table: "lease",
                columns: new[] { "kind", "value" },
                unique: true,
                filter: "released_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_lease_tenant_id",
                table: "lease",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_login_token_account_id_purpose",
                table: "login_token",
                columns: new[] { "account_id", "purpose" });

            migrationBuilder.CreateIndex(
                name: "ix_login_token_token_digest",
                table: "login_token",
                column: "token_digest",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_platform_member_account_id",
                table: "platform_member",
                column: "account_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_platform_setting_key",
                table: "platform_setting",
                column: "key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_report_normalized_host",
                table: "report",
                column: "normalized_host");

            migrationBuilder.CreateIndex(
                name: "ix_report_reference",
                table: "report",
                column: "reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_report_state_priority_created_at",
                table: "report",
                columns: new[] { "state", "priority", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_report_tenant_id",
                table: "report",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_revocation_purge_at",
                table: "revocation",
                column: "purge_at");

            migrationBuilder.CreateIndex(
                name: "ix_revocation_tenant_id_revoked_at",
                table: "revocation",
                columns: new[] { "tenant_id", "revoked_at" });

            migrationBuilder.CreateIndex(
                name: "ix_tcp_address_reservation_listen_domain_port",
                table: "tcp_address_reservation",
                columns: new[] { "listen_domain", "port" },
                unique: true,
                filter: "released_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_tcp_address_reservation_tenant_id_region",
                table: "tcp_address_reservation",
                columns: new[] { "tenant_id", "region" });

            migrationBuilder.CreateIndex(
                name: "ix_tenant_owner_account_id",
                table: "tenant",
                column: "owner_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_tenant_slug",
                table: "tenant",
                column: "slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tenant_member_account_id",
                table: "tenant_member",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_tenant_member_tenant_id_account_id",
                table: "tenant_member",
                columns: new[] { "tenant_id", "account_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tls_certificate_hostname_not_after",
                table: "tls_certificate",
                columns: new[] { "hostname", "not_after" });

            migrationBuilder.CreateIndex(
                name: "ix_tls_certificate_state",
                table: "tls_certificate",
                column: "state");

            migrationBuilder.CreateIndex(
                name: "ix_usage_batch_accepted_at",
                table: "usage_batch",
                column: "accepted_at");

            migrationBuilder.CreateIndex(
                name: "ix_usage_batch_batch_id",
                table: "usage_batch",
                column: "batch_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_usage_hourly_tenant_id_bucket_start",
                table: "usage_hourly",
                columns: new[] { "tenant_id", "bucket_start" });

            migrationBuilder.CreateIndex(
                name: "ix_usage_hourly_tenant_id_node_id_device_id_protocol_kind_bucket_start",
                table: "usage_hourly",
                columns: new[] { "tenant_id", "node_id", "device_id", "protocol", "kind", "bucket_start" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "acl_rule");

            migrationBuilder.DropTable(
                name: "audit_entry");

            migrationBuilder.DropTable(
                name: "auth_key");

            migrationBuilder.DropTable(
                name: "background_operation");

            migrationBuilder.DropTable(
                name: "browser_session");

            migrationBuilder.DropTable(
                name: "data_node");

            migrationBuilder.DropTable(
                name: "device_challenge");

            migrationBuilder.DropTable(
                name: "edge");

            migrationBuilder.DropTable(
                name: "global_sequence");

            migrationBuilder.DropTable(
                name: "idempotency_record");

            migrationBuilder.DropTable(
                name: "lease");

            migrationBuilder.DropTable(
                name: "login_token");

            migrationBuilder.DropTable(
                name: "platform_member");

            migrationBuilder.DropTable(
                name: "platform_setting");

            migrationBuilder.DropTable(
                name: "report");

            migrationBuilder.DropTable(
                name: "revocation");

            migrationBuilder.DropTable(
                name: "tenant_member");

            migrationBuilder.DropTable(
                name: "tls_certificate");

            migrationBuilder.DropTable(
                name: "usage_batch");

            migrationBuilder.DropTable(
                name: "usage_hourly");

            migrationBuilder.DropTable(
                name: "device");

            migrationBuilder.DropTable(
                name: "domain_reservation");

            migrationBuilder.DropTable(
                name: "tcp_address_reservation");

            migrationBuilder.DropTable(
                name: "tenant");

            migrationBuilder.DropTable(
                name: "account");
        }
    }
}
