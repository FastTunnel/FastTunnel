CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
    "ProductVersion" TEXT NOT NULL
);

BEGIN TRANSACTION;
CREATE TABLE "account" (
    "id" TEXT NOT NULL CONSTRAINT "PK_account" PRIMARY KEY,
    "email" TEXT NOT NULL,
    "normalized_email" TEXT NOT NULL,
    "display_name" TEXT NULL,
    "password_hash" TEXT NULL,
    "security_stamp" TEXT NULL,
    "email_confirmed" INTEGER NOT NULL,
    "email_confirmed_at" TEXT NULL,
    "two_factor_enabled" INTEGER NOT NULL,
    "authenticator_key" TEXT NULL,
    "status" TEXT NOT NULL,
    "activation_expires_at" TEXT NULL,
    "lockout_enabled" INTEGER NOT NULL,
    "access_failed_count" INTEGER NOT NULL,
    "lockout_end" TEXT NULL,
    "deletion_requested_at" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "last_login_at" TEXT NULL,
    "version" INTEGER NOT NULL
);

CREATE TABLE "audit_entry" (
    "id" TEXT NOT NULL CONSTRAINT "PK_audit_entry" PRIMARY KEY,
    "tenant_id" TEXT NULL,
    "actor_type" TEXT NOT NULL,
    "actor_id" TEXT NULL,
    "ticket_id" TEXT NULL,
    "action" TEXT NOT NULL,
    "target_type" TEXT NULL,
    "target_id" TEXT NULL,
    "detail" TEXT NULL,
    "ip" TEXT NULL,
    "request_id" TEXT NULL,
    "created_at" TEXT NOT NULL
);

CREATE TABLE "auth_key" (
    "id" TEXT NOT NULL CONSTRAINT "PK_auth_key" PRIMARY KEY,
    "tenant_id" TEXT NOT NULL,
    "kind" TEXT NOT NULL,
    "label" TEXT NOT NULL,
    "secret_digest" TEXT NOT NULL,
    "secret_hint" TEXT NOT NULL,
    "scopes" TEXT NOT NULL,
    "owner_account_id" TEXT NULL,
    "created_by_account_id" TEXT NULL,
    "single_use" INTEGER NOT NULL,
    "used_at" TEXT NULL,
    "used_device_id" TEXT NULL,
    "expires_at" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "last_used_at" TEXT NULL,
    "revoked_at" TEXT NULL,
    "revoked_reason" TEXT NULL,
    "affected_summary" TEXT NULL,
    "version" INTEGER NOT NULL,
    CONSTRAINT "AK_auth_key_tenant_id_id" UNIQUE ("tenant_id", "id")
);

CREATE TABLE "background_operation" (
    "id" TEXT NOT NULL CONSTRAINT "PK_background_operation" PRIMARY KEY,
    "tenant_id" TEXT NULL,
    "kind" TEXT NOT NULL,
    "target_type" TEXT NULL,
    "target_id" TEXT NULL,
    "event_id" TEXT NOT NULL,
    "state" TEXT NOT NULL,
    "attempts" INTEGER NOT NULL,
    "max_attempts" INTEGER NOT NULL,
    "next_attempt_at" TEXT NULL,
    "started_at" TEXT NULL,
    "finished_at" TEXT NULL,
    "last_error" TEXT NULL,
    "result" TEXT NULL,
    "payload" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL
);

CREATE TABLE "data_node" (
    "id" TEXT NOT NULL CONSTRAINT "PK_data_node" PRIMARY KEY,
    "name" TEXT NOT NULL,
    "region" TEXT NULL,
    "public_addr" TEXT NOT NULL,
    "bin_port" INTEGER NOT NULL,
    "edge_domain" TEXT NULL,
    "port_pool_start" INTEGER NOT NULL,
    "port_pool_end" INTEGER NOT NULL,
    "listen_domain" TEXT NOT NULL,
    "role" TEXT NOT NULL,
    "capabilities" TEXT NOT NULL,
    "secret_digest" TEXT NULL,
    "pending_secret_digest" TEXT NULL,
    "secret_rotated_at" TEXT NULL,
    "bootstrap_key_id" TEXT NULL,
    "secret_fingerprint" TEXT NULL,
    "status" TEXT NOT NULL,
    "status_reason" TEXT NULL,
    "client_version" TEXT NOT NULL,
    "enrolled_at" TEXT NOT NULL,
    "last_heartbeat_at" TEXT NULL,
    "snapshot_version" INTEGER NOT NULL,
    "applied_policy_version" INTEGER NOT NULL,
    "online_devices" INTEGER NOT NULL,
    "active_edges" INTEGER NOT NULL,
    "active_connections" INTEGER NOT NULL,
    "bytes_in" INTEGER NOT NULL,
    "bytes_out" INTEGER NOT NULL,
    "last_error" TEXT NULL,
    "tenant_count" INTEGER NOT NULL,
    "version" INTEGER NOT NULL
);

CREATE TABLE "device_challenge" (
    "id" TEXT NOT NULL CONSTRAINT "PK_device_challenge" PRIMARY KEY,
    "token_digest" TEXT NOT NULL,
    "tenant_id" TEXT NULL,
    "device_id" TEXT NULL,
    "session_public_key" TEXT NULL,
    "approved_by_account_id" TEXT NULL,
    "state" TEXT NOT NULL,
    "consumed_at" TEXT NULL,
    "expires_at" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "client_ip" TEXT NULL
);

CREATE TABLE "global_sequence" (
    "id" TEXT NOT NULL CONSTRAINT "PK_global_sequence" PRIMARY KEY,
    "policy_revision" INTEGER NOT NULL,
    "snapshot_revision" INTEGER NOT NULL,
    "updated_at" TEXT NOT NULL,
    "version" INTEGER NOT NULL
);

CREATE TABLE "idempotency_record" (
    "id" TEXT NOT NULL CONSTRAINT "PK_idempotency_record" PRIMARY KEY,
    "scope" TEXT NOT NULL,
    "key" TEXT NOT NULL,
    "request_digest" TEXT NOT NULL,
    "http_status" INTEGER NOT NULL,
    "response_body" TEXT NULL,
    "expires_at" TEXT NOT NULL,
    "created_at" TEXT NOT NULL
);

CREATE TABLE "lease" (
    "id" TEXT NOT NULL CONSTRAINT "PK_lease" PRIMARY KEY,
    "tenant_id" TEXT NULL,
    "edge_id" TEXT NULL,
    "device_id" TEXT NULL,
    "node_id" TEXT NULL,
    "kind" TEXT NOT NULL,
    "value" TEXT NOT NULL,
    "state" TEXT NOT NULL,
    "epoch" INTEGER NOT NULL,
    "acquired_at" TEXT NOT NULL,
    "expires_at" TEXT NOT NULL,
    "confirmed_at" TEXT NULL,
    "released_at" TEXT NULL,
    "isolation_until" TEXT NULL
);

CREATE TABLE "platform_setting" (
    "id" TEXT NOT NULL CONSTRAINT "PK_platform_setting" PRIMARY KEY,
    "key" TEXT NOT NULL,
    "value" TEXT NOT NULL,
    "scope_tenant_ids" TEXT NOT NULL,
    "revision" INTEGER NOT NULL,
    "change_reason" TEXT NULL,
    "changed_by_account_id" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL
);

CREATE TABLE "report" (
    "id" TEXT NOT NULL CONSTRAINT "PK_report" PRIMARY KEY,
    "reference" TEXT NOT NULL,
    "target_url" TEXT NOT NULL,
    "normalized_host" TEXT NOT NULL,
    "tenant_id" TEXT NULL,
    "edge_id" TEXT NULL,
    "node_id" TEXT NULL,
    "reason" TEXT NOT NULL,
    "detail" TEXT NOT NULL,
    "contact" TEXT NULL,
    "state" TEXT NOT NULL,
    "priority" TEXT NOT NULL,
    "assignee_account_id" TEXT NULL,
    "evidence_summary" TEXT NULL,
    "resolution_note" TEXT NULL,
    "disposal" TEXT NULL,
    "edge_confirmed_at" TEXT NULL,
    "lease_hard_stop_at" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "version" INTEGER NOT NULL
);

CREATE TABLE "revocation" (
    "id" TEXT NOT NULL CONSTRAINT "PK_revocation" PRIMARY KEY,
    "tenant_id" TEXT NOT NULL,
    "device_id" TEXT NOT NULL,
    "wire_guard_public_key" TEXT NULL,
    "kind" TEXT NOT NULL,
    "revoked_at" TEXT NOT NULL,
    "purge_at" TEXT NOT NULL,
    "reason" TEXT NULL
);

CREATE TABLE "tls_certificate" (
    "id" TEXT NOT NULL CONSTRAINT "PK_tls_certificate" PRIMARY KEY,
    "tenant_id" TEXT NULL,
    "hostname" TEXT NOT NULL,
    "chain_pem" TEXT NOT NULL,
    "private_key_ref" TEXT NULL,
    "issuer" TEXT NOT NULL,
    "state" TEXT NOT NULL,
    "last_error" TEXT NULL,
    "not_before" TEXT NOT NULL,
    "not_after" TEXT NOT NULL,
    "renewed_at" TEXT NULL,
    "next_retry_at" TEXT NULL,
    "deployed_at" TEXT NULL,
    "created_at" TEXT NOT NULL
);

CREATE TABLE "usage_batch" (
    "id" TEXT NOT NULL CONSTRAINT "PK_usage_batch" PRIMARY KEY,
    "batch_id" TEXT NOT NULL,
    "node_id" TEXT NOT NULL,
    "item_count" INTEGER NOT NULL,
    "total_bytes" INTEGER NOT NULL,
    "accepted_at" TEXT NOT NULL,
    "first_seen_at" TEXT NULL
);

CREATE TABLE "usage_hourly" (
    "id" TEXT NOT NULL CONSTRAINT "PK_usage_hourly" PRIMARY KEY,
    "tenant_id" TEXT NOT NULL,
    "node_id" TEXT NOT NULL,
    "device_id" TEXT NOT NULL,
    "protocol" TEXT NOT NULL,
    "kind" TEXT NOT NULL,
    "bucket_start" TEXT NOT NULL,
    "bytes_in" INTEGER NOT NULL,
    "bytes_out" INTEGER NOT NULL,
    "requests" INTEGER NOT NULL,
    "peak_connections" INTEGER NOT NULL,
    "updated_at" TEXT NOT NULL
);

CREATE TABLE "browser_session" (
    "id" TEXT NOT NULL CONSTRAINT "PK_browser_session" PRIMARY KEY,
    "account_id" TEXT NOT NULL,
    "family_id" TEXT NOT NULL,
    "refresh_digest" TEXT NOT NULL,
    "previous_refresh_digest" TEXT NULL,
    "previous_expires_at" TEXT NULL,
    "csrf_digest" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "last_used_at" TEXT NOT NULL,
    "expires_at" TEXT NOT NULL,
    "revoked_at" TEXT NULL,
    "revoked_reason" TEXT NULL,
    "ip" TEXT NULL,
    "user_agent" TEXT NULL,
    CONSTRAINT "FK_browser_session_account_account_id" FOREIGN KEY ("account_id") REFERENCES "account" ("id") ON DELETE CASCADE
);

CREATE TABLE "login_token" (
    "id" TEXT NOT NULL CONSTRAINT "PK_login_token" PRIMARY KEY,
    "account_id" TEXT NOT NULL,
    "purpose" TEXT NOT NULL,
    "token_digest" TEXT NOT NULL,
    "expires_at" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "consumed_at" TEXT NULL,
    "ip" TEXT NULL,
    CONSTRAINT "FK_login_token_account_account_id" FOREIGN KEY ("account_id") REFERENCES "account" ("id") ON DELETE CASCADE
);

CREATE TABLE "platform_member" (
    "id" TEXT NOT NULL CONSTRAINT "PK_platform_member" PRIMARY KEY,
    "account_id" TEXT NOT NULL,
    "role" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "revoked_at" TEXT NULL,
    CONSTRAINT "FK_platform_member_account_account_id" FOREIGN KEY ("account_id") REFERENCES "account" ("id") ON DELETE CASCADE
);

CREATE TABLE "tenant" (
    "id" TEXT NOT NULL CONSTRAINT "PK_tenant" PRIMARY KEY,
    "slug" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "owner_account_id" TEXT NOT NULL,
    "plan" TEXT NOT NULL,
    "cidr" TEXT NULL,
    "status" TEXT NOT NULL,
    "p2p_enabled" INTEGER NOT NULL,
    "tcp_enabled" INTEGER NOT NULL,
    "suspension_reason" TEXT NULL,
    "max_devices" INTEGER NOT NULL,
    "max_edges" INTEGER NOT NULL,
    "max_tcp_udp_ports" INTEGER NOT NULL,
    "max_domains" INTEGER NOT NULL,
    "max_bandwidth_mbps" INTEGER NOT NULL,
    "max_monthly_bytes" INTEGER NOT NULL,
    "max_concurrent_sessions" INTEGER NOT NULL,
    "max_relay_monthly_bytes" INTEGER NOT NULL,
    "policy_version" INTEGER NOT NULL,
    "created_at" TEXT NOT NULL,
    "version" INTEGER NOT NULL,
    CONSTRAINT "AK_tenant_id_slug" UNIQUE ("id", "slug"),
    CONSTRAINT "FK_tenant_account_owner_account_id" FOREIGN KEY ("owner_account_id") REFERENCES "account" ("id") ON DELETE RESTRICT
);

CREATE TABLE "acl_rule" (
    "id" TEXT NOT NULL CONSTRAINT "PK_acl_rule" PRIMARY KEY,
    "tenant_id" TEXT NOT NULL,
    "action" TEXT NOT NULL,
    "priority" INTEGER NOT NULL,
    "enabled" INTEGER NOT NULL,
    "src" TEXT NOT NULL,
    "dst" TEXT NOT NULL,
    "ports" TEXT NOT NULL,
    "description" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "revoked_at" TEXT NULL,
    "version" INTEGER NOT NULL,
    CONSTRAINT "AK_acl_rule_tenant_id_id" UNIQUE ("tenant_id", "id"),
    CONSTRAINT "FK_acl_rule_tenant_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "tenant" ("id") ON DELETE CASCADE
);

CREATE TABLE "device" (
    "id" TEXT NOT NULL CONSTRAINT "PK_device" PRIMARY KEY,
    "tenant_id" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "hostname" TEXT NULL,
    "os" TEXT NULL,
    "arch" TEXT NULL,
    "client_version" TEXT NULL,
    "wire_guard_public_key" TEXT NOT NULL,
    "session_public_key" TEXT NOT NULL,
    "enroll_key_id" TEXT NULL,
    "virtual_ip" TEXT NULL,
    "node_id" TEXT NULL,
    "state" TEXT NOT NULL,
    "ephemeral" INTEGER NOT NULL,
    "expires_at" TEXT NULL,
    "tags" TEXT NOT NULL,
    "applied_policy_version" INTEGER NOT NULL,
    "created_at" TEXT NOT NULL,
    "last_seen_at" TEXT NULL,
    "revoked_at" TEXT NULL,
    "revoked_reason" TEXT NULL,
    "version" INTEGER NOT NULL,
    CONSTRAINT "AK_device_tenant_id_id" UNIQUE ("tenant_id", "id"),
    CONSTRAINT "FK_device_tenant_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "tenant" ("id") ON DELETE CASCADE
);

CREATE TABLE "domain_reservation" (
    "id" TEXT NOT NULL CONSTRAINT "PK_domain_reservation" PRIMARY KEY,
    "tenant_id" TEXT NOT NULL,
    "hostname" TEXT NOT NULL,
    "kind" TEXT NOT NULL,
    "state" TEXT NOT NULL,
    "usage_state" TEXT NOT NULL,
    "cname_target" TEXT NULL,
    "cname_requested_at" TEXT NULL,
    "cname_checked_at" TEXT NULL,
    "last_dns_error" TEXT NULL,
    "certificate_id" TEXT NULL,
    "verified_at" TEXT NULL,
    "available_at" TEXT NULL,
    "needs_action_reason" TEXT NULL,
    "description" TEXT NOT NULL,
    "isolation_until" TEXT NULL,
    "released_at" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "version" INTEGER NOT NULL,
    CONSTRAINT "AK_domain_reservation_tenant_id_id" UNIQUE ("tenant_id", "id"),
    CONSTRAINT "FK_domain_reservation_tenant_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "tenant" ("id") ON DELETE CASCADE
);

CREATE TABLE "tcp_address_reservation" (
    "id" TEXT NOT NULL CONSTRAINT "PK_tcp_address_reservation" PRIMARY KEY,
    "tenant_id" TEXT NOT NULL,
    "region" TEXT NOT NULL,
    "hostname" TEXT NOT NULL,
    "port" INTEGER NOT NULL,
    "listen_domain" TEXT NOT NULL,
    "state" TEXT NOT NULL,
    "usage_state" TEXT NOT NULL,
    "description" TEXT NOT NULL,
    "needs_action_reason" TEXT NULL,
    "isolation_until" TEXT NULL,
    "released_at" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "version" INTEGER NOT NULL,
    CONSTRAINT "AK_tcp_address_reservation_tenant_id_id" UNIQUE ("tenant_id", "id"),
    CONSTRAINT "FK_tcp_address_reservation_tenant_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "tenant" ("id") ON DELETE CASCADE
);

CREATE TABLE "tenant_member" (
    "id" TEXT NOT NULL CONSTRAINT "PK_tenant_member" PRIMARY KEY,
    "tenant_id" TEXT NOT NULL,
    "account_id" TEXT NOT NULL,
    "role" TEXT NOT NULL,
    "allow_self_enroll" INTEGER NOT NULL,
    "allow_endpoint_publish" INTEGER NOT NULL,
    "created_at" TEXT NOT NULL,
    "invited_at" TEXT NULL,
    "revoked_at" TEXT NULL,
    CONSTRAINT "FK_tenant_member_account_account_id" FOREIGN KEY ("account_id") REFERENCES "account" ("id") ON DELETE CASCADE,
    CONSTRAINT "FK_tenant_member_tenant_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "tenant" ("id") ON DELETE CASCADE
);

CREATE TABLE "edge" (
    "id" TEXT NOT NULL CONSTRAINT "PK_edge" PRIMARY KEY,
    "tenant_id" TEXT NOT NULL,
    "device_id" TEXT NOT NULL,
    "protocol" TEXT NOT NULL,
    "domain_reservation_id" TEXT NULL,
    "tcp_address_id" TEXT NULL,
    "name" TEXT NOT NULL,
    "local_addr" TEXT NULL,
    "require_basic_auth" INTEGER NOT NULL,
    "basic_auth_user" TEXT NULL,
    "basic_auth_hash" TEXT NULL,
    "desired_state" TEXT NOT NULL,
    "state" TEXT NOT NULL,
    "disabled_by" TEXT NOT NULL,
    "state_reason" TEXT NULL,
    "state_observed_at" TEXT NULL,
    "node_id" TEXT NULL,
    "lease_id" TEXT NULL,
    "lease_epoch" INTEGER NOT NULL,
    "description" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "version" INTEGER NOT NULL,
    CONSTRAINT "FK_edge_device_tenant_id_device_id" FOREIGN KEY ("tenant_id", "device_id") REFERENCES "device" ("tenant_id", "id") ON DELETE CASCADE,
    CONSTRAINT "FK_edge_domain_reservation_tenant_id_domain_reservation_id" FOREIGN KEY ("tenant_id", "domain_reservation_id") REFERENCES "domain_reservation" ("tenant_id", "id") ON DELETE RESTRICT,
    CONSTRAINT "FK_edge_tcp_address_reservation_tenant_id_tcp_address_id" FOREIGN KEY ("tenant_id", "tcp_address_id") REFERENCES "tcp_address_reservation" ("tenant_id", "id") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "ix_account_normalized_email" ON "account" ("normalized_email");

CREATE INDEX "ix_account_status" ON "account" ("status");

CREATE INDEX "ix_acl_rule_tenant_id_priority" ON "acl_rule" ("tenant_id", "priority");

CREATE INDEX "ix_audit_entry_created_at" ON "audit_entry" ("created_at");

CREATE INDEX "ix_audit_entry_request_id" ON "audit_entry" ("request_id");

CREATE INDEX "ix_audit_entry_tenant_id_created_at" ON "audit_entry" ("tenant_id", "created_at");

CREATE INDEX "ix_audit_entry_ticket_id" ON "audit_entry" ("ticket_id");

CREATE UNIQUE INDEX "ix_auth_key_secret_digest" ON "auth_key" ("secret_digest");

CREATE INDEX "ix_auth_key_tenant_id_kind" ON "auth_key" ("tenant_id", "kind");

CREATE UNIQUE INDEX "ix_background_operation_event_id" ON "background_operation" ("event_id");

CREATE INDEX "ix_background_operation_state_next_attempt_at" ON "background_operation" ("state", "next_attempt_at");

CREATE INDEX "ix_background_operation_tenant_id_created_at" ON "background_operation" ("tenant_id", "created_at");

CREATE INDEX "ix_browser_session_account_id_family_id" ON "browser_session" ("account_id", "family_id");

CREATE INDEX "ix_browser_session_expires_at" ON "browser_session" ("expires_at");

CREATE UNIQUE INDEX "ix_browser_session_refresh_digest" ON "browser_session" ("refresh_digest");

CREATE UNIQUE INDEX "ix_data_node_name" ON "data_node" ("name");

CREATE INDEX "ix_data_node_region_status" ON "data_node" ("region", "status");

CREATE UNIQUE INDEX "ix_data_node_secret_digest" ON "data_node" ("secret_digest") WHERE secret_digest IS NOT NULL;

CREATE INDEX "ix_data_node_status" ON "data_node" ("status");

CREATE UNIQUE INDEX "ix_device_enroll_key_id_wire_guard_public_key" ON "device" ("enroll_key_id", "wire_guard_public_key") WHERE enroll_key_id IS NOT NULL;

CREATE INDEX "ix_device_node_id" ON "device" ("node_id");

CREATE INDEX "ix_device_tenant_id" ON "device" ("tenant_id");

CREATE UNIQUE INDEX "ix_device_tenant_id_name" ON "device" ("tenant_id", "name") WHERE revoked_at IS NULL;

CREATE UNIQUE INDEX "ix_device_wire_guard_public_key" ON "device" ("wire_guard_public_key");

CREATE INDEX "ix_device_challenge_state_expires_at" ON "device_challenge" ("state", "expires_at");

CREATE UNIQUE INDEX "ix_device_challenge_token_digest" ON "device_challenge" ("token_digest");

CREATE UNIQUE INDEX "ix_domain_reservation_cname_target" ON "domain_reservation" ("cname_target") WHERE cname_target IS NOT NULL;

CREATE UNIQUE INDEX "ix_domain_reservation_hostname" ON "domain_reservation" ("hostname");

CREATE INDEX "ix_domain_reservation_tenant_id_state" ON "domain_reservation" ("tenant_id", "state");

CREATE INDEX "ix_edge_device_id" ON "edge" ("device_id");

CREATE UNIQUE INDEX "ix_edge_domain_reservation_id" ON "edge" ("domain_reservation_id") WHERE domain_reservation_id IS NOT NULL AND state IN ('Pending','Active') AND deleted_at IS NULL;

CREATE UNIQUE INDEX "ix_edge_tcp_address_id" ON "edge" ("tcp_address_id") WHERE tcp_address_id IS NOT NULL AND state IN ('Pending','Active') AND deleted_at IS NULL;

CREATE INDEX "ix_edge_tenant_id_device_id" ON "edge" ("tenant_id", "device_id");

CREATE INDEX "ix_edge_tenant_id_domain_reservation_id" ON "edge" ("tenant_id", "domain_reservation_id");

CREATE INDEX "ix_edge_tenant_id_state" ON "edge" ("tenant_id", "state");

CREATE INDEX "ix_edge_tenant_id_tcp_address_id" ON "edge" ("tenant_id", "tcp_address_id");

CREATE INDEX "ix_idempotency_record_expires_at" ON "idempotency_record" ("expires_at");

CREATE UNIQUE INDEX "ix_idempotency_record_scope_key" ON "idempotency_record" ("scope", "key");

CREATE INDEX "ix_lease_edge_id" ON "lease" ("edge_id");

CREATE INDEX "ix_lease_expires_at" ON "lease" ("expires_at");

CREATE UNIQUE INDEX "ix_lease_kind_value" ON "lease" ("kind", "value") WHERE released_at IS NULL;

CREATE INDEX "ix_lease_tenant_id" ON "lease" ("tenant_id");

CREATE INDEX "ix_login_token_account_id_purpose" ON "login_token" ("account_id", "purpose");

CREATE UNIQUE INDEX "ix_login_token_token_digest" ON "login_token" ("token_digest");

CREATE UNIQUE INDEX "ix_platform_member_account_id" ON "platform_member" ("account_id");

CREATE UNIQUE INDEX "ix_platform_setting_key" ON "platform_setting" ("key");

CREATE INDEX "ix_report_normalized_host" ON "report" ("normalized_host");

CREATE UNIQUE INDEX "ix_report_reference" ON "report" ("reference");

CREATE INDEX "ix_report_state_priority_created_at" ON "report" ("state", "priority", "created_at");

CREATE INDEX "ix_report_tenant_id" ON "report" ("tenant_id");

CREATE INDEX "ix_revocation_purge_at" ON "revocation" ("purge_at");

CREATE INDEX "ix_revocation_tenant_id_revoked_at" ON "revocation" ("tenant_id", "revoked_at");

CREATE UNIQUE INDEX "ix_tcp_address_reservation_listen_domain_port" ON "tcp_address_reservation" ("listen_domain", "port") WHERE released_at IS NULL;

CREATE INDEX "ix_tcp_address_reservation_tenant_id_region" ON "tcp_address_reservation" ("tenant_id", "region");

CREATE INDEX "ix_tenant_owner_account_id" ON "tenant" ("owner_account_id");

CREATE UNIQUE INDEX "ix_tenant_slug" ON "tenant" ("slug");

CREATE INDEX "ix_tenant_member_account_id" ON "tenant_member" ("account_id");

CREATE UNIQUE INDEX "ix_tenant_member_tenant_id_account_id" ON "tenant_member" ("tenant_id", "account_id");

CREATE INDEX "ix_tls_certificate_hostname_not_after" ON "tls_certificate" ("hostname", "not_after");

CREATE INDEX "ix_tls_certificate_state" ON "tls_certificate" ("state");

CREATE INDEX "ix_usage_batch_accepted_at" ON "usage_batch" ("accepted_at");

CREATE UNIQUE INDEX "ix_usage_batch_batch_id" ON "usage_batch" ("batch_id");

CREATE INDEX "ix_usage_hourly_tenant_id_bucket_start" ON "usage_hourly" ("tenant_id", "bucket_start");

CREATE UNIQUE INDEX "ix_usage_hourly_tenant_id_node_id_device_id_protocol_kind_bucket_start" ON "usage_hourly" ("tenant_id", "node_id", "device_id", "protocol", "kind", "bucket_start");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261128152046_Init', '10.0.12');

COMMIT;

