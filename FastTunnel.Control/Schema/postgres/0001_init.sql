CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL,
    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
);

START TRANSACTION;
CREATE TABLE account (
    id character varying(40) NOT NULL,
    email character varying(320) NOT NULL,
    normalized_email character varying(320) NOT NULL,
    display_name character varying(200),
    password_hash character varying(512),
    security_stamp character varying(128),
    email_confirmed boolean NOT NULL,
    email_confirmed_at timestamp with time zone,
    two_factor_enabled boolean NOT NULL,
    authenticator_key character varying(128),
    status character varying(32) NOT NULL,
    activation_expires_at timestamp with time zone,
    lockout_enabled boolean NOT NULL,
    access_failed_count integer NOT NULL,
    lockout_end timestamp with time zone,
    deletion_requested_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    last_login_at timestamp with time zone,
    version bigint NOT NULL,
    CONSTRAINT "PK_account" PRIMARY KEY (id)
);

CREATE TABLE audit_entry (
    id character varying(40) NOT NULL,
    tenant_id character varying(40),
    actor_type character varying(16) NOT NULL,
    actor_id character varying(40),
    ticket_id character varying(40),
    action character varying(64) NOT NULL,
    target_type character varying(32),
    target_id character varying(253),
    detail text,
    ip character varying(45),
    request_id character varying(64),
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT "PK_audit_entry" PRIMARY KEY (id)
);

CREATE TABLE auth_key (
    id character varying(40) NOT NULL,
    tenant_id character varying(40) NOT NULL,
    kind character varying(16) NOT NULL,
    label character varying(200) NOT NULL,
    secret_digest character varying(80) NOT NULL,
    secret_hint character varying(32) NOT NULL,
    scopes text[] NOT NULL,
    owner_account_id character varying(40),
    created_by_account_id character varying(40),
    single_use boolean NOT NULL,
    used_at timestamp with time zone,
    used_device_id character varying(40),
    expires_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    last_used_at timestamp with time zone,
    revoked_at timestamp with time zone,
    revoked_reason character varying(500),
    affected_summary character varying(500),
    version bigint NOT NULL,
    CONSTRAINT "PK_auth_key" PRIMARY KEY (id),
    CONSTRAINT "AK_auth_key_tenant_id_id" UNIQUE (tenant_id, id)
);

CREATE TABLE background_operation (
    id character varying(40) NOT NULL,
    tenant_id character varying(40),
    kind character varying(48) NOT NULL,
    target_type character varying(32),
    target_id character varying(253),
    event_id character varying(128) NOT NULL,
    state character varying(16) NOT NULL,
    attempts integer NOT NULL,
    max_attempts integer NOT NULL,
    next_attempt_at timestamp with time zone,
    started_at timestamp with time zone,
    finished_at timestamp with time zone,
    last_error character varying(1000),
    result character varying(1000),
    payload text,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT "PK_background_operation" PRIMARY KEY (id)
);

CREATE TABLE data_node (
    id character varying(40) NOT NULL,
    name character varying(200) NOT NULL,
    region character varying(64),
    public_addr character varying(253) NOT NULL,
    bin_port integer NOT NULL,
    edge_domain character varying(253),
    port_pool_start integer NOT NULL,
    port_pool_end integer NOT NULL,
    listen_domain character varying(253) NOT NULL,
    role character varying(16) NOT NULL,
    capabilities text[] NOT NULL,
    secret_digest character varying(80),
    pending_secret_digest character varying(80),
    secret_rotated_at timestamp with time zone,
    bootstrap_key_id character varying(40),
    secret_fingerprint character varying(80),
    status character varying(16) NOT NULL,
    status_reason character varying(500),
    client_version character varying(64) NOT NULL,
    enrolled_at timestamp with time zone NOT NULL,
    last_heartbeat_at timestamp with time zone,
    snapshot_version bigint NOT NULL,
    applied_policy_version bigint NOT NULL,
    online_devices integer NOT NULL,
    active_edges integer NOT NULL,
    active_connections integer NOT NULL,
    bytes_in bigint NOT NULL,
    bytes_out bigint NOT NULL,
    last_error character varying(1000),
    tenant_count integer NOT NULL,
    version bigint NOT NULL,
    CONSTRAINT "PK_data_node" PRIMARY KEY (id)
);

CREATE TABLE device_challenge (
    id character varying(40) NOT NULL,
    token_digest character varying(80) NOT NULL,
    tenant_id character varying(40),
    device_id character varying(40),
    session_public_key character varying(64),
    approved_by_account_id character varying(40),
    state character varying(16) NOT NULL,
    consumed_at timestamp with time zone,
    expires_at timestamp with time zone NOT NULL,
    created_at timestamp with time zone NOT NULL,
    client_ip character varying(45),
    CONSTRAINT "PK_device_challenge" PRIMARY KEY (id)
);

CREATE TABLE global_sequence (
    id character varying(40) NOT NULL,
    policy_revision bigint NOT NULL,
    snapshot_revision bigint NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    version bigint NOT NULL,
    CONSTRAINT "PK_global_sequence" PRIMARY KEY (id)
);

CREATE TABLE idempotency_record (
    id character varying(40) NOT NULL,
    scope character varying(160) NOT NULL,
    key character varying(128) NOT NULL,
    request_digest character varying(80) NOT NULL,
    http_status integer NOT NULL,
    response_body text,
    expires_at timestamp with time zone NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT "PK_idempotency_record" PRIMARY KEY (id)
);

CREATE TABLE lease (
    id character varying(40) NOT NULL,
    tenant_id character varying(40),
    edge_id character varying(40),
    device_id character varying(40),
    node_id character varying(40),
    kind character varying(16) NOT NULL,
    value character varying(253) NOT NULL,
    state character varying(16) NOT NULL,
    epoch bigint NOT NULL,
    acquired_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    confirmed_at timestamp with time zone,
    released_at timestamp with time zone,
    isolation_until timestamp with time zone,
    CONSTRAINT "PK_lease" PRIMARY KEY (id)
);

CREATE TABLE platform_setting (
    id character varying(40) NOT NULL,
    key character varying(64) NOT NULL,
    value character varying(2000) NOT NULL,
    scope_tenant_ids character varying(2000) NOT NULL,
    revision integer NOT NULL,
    change_reason character varying(500),
    changed_by_account_id character varying(40),
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT "PK_platform_setting" PRIMARY KEY (id)
);

CREATE TABLE report (
    id character varying(40) NOT NULL,
    reference character varying(32) NOT NULL,
    target_url character varying(2000) NOT NULL,
    normalized_host character varying(253) NOT NULL,
    tenant_id character varying(40),
    edge_id character varying(40),
    node_id character varying(40),
    reason character varying(24) NOT NULL,
    detail text NOT NULL,
    contact character varying(320),
    state character varying(24) NOT NULL,
    priority character varying(16) NOT NULL,
    assignee_account_id character varying(40),
    evidence_summary character varying(2000),
    resolution_note character varying(2000),
    disposal character varying(24),
    edge_confirmed_at timestamp with time zone,
    lease_hard_stop_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    version bigint NOT NULL,
    CONSTRAINT "PK_report" PRIMARY KEY (id)
);

CREATE TABLE revocation (
    id character varying(40) NOT NULL,
    tenant_id character varying(40) NOT NULL,
    device_id character varying(40) NOT NULL,
    wire_guard_public_key character varying(64),
    kind character varying(16) NOT NULL,
    revoked_at timestamp with time zone NOT NULL,
    purge_at timestamp with time zone NOT NULL,
    reason character varying(500),
    CONSTRAINT "PK_revocation" PRIMARY KEY (id)
);

CREATE TABLE tls_certificate (
    id character varying(40) NOT NULL,
    tenant_id character varying(40),
    hostname character varying(253) NOT NULL,
    chain_pem text NOT NULL,
    private_key_ref character varying(500),
    issuer character varying(200) NOT NULL,
    state character varying(16) NOT NULL,
    last_error character varying(1000),
    not_before timestamp with time zone NOT NULL,
    not_after timestamp with time zone NOT NULL,
    renewed_at timestamp with time zone,
    next_retry_at timestamp with time zone,
    deployed_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT "PK_tls_certificate" PRIMARY KEY (id)
);

CREATE TABLE usage_batch (
    id character varying(48) NOT NULL,
    batch_id character varying(64) NOT NULL,
    node_id character varying(40) NOT NULL,
    item_count integer NOT NULL,
    total_bytes bigint NOT NULL,
    accepted_at timestamp with time zone NOT NULL,
    first_seen_at timestamp with time zone,
    CONSTRAINT "PK_usage_batch" PRIMARY KEY (id)
);

CREATE TABLE usage_hourly (
    id character varying(48) NOT NULL,
    tenant_id character varying(40) NOT NULL,
    node_id character varying(40) NOT NULL,
    device_id character varying(40) NOT NULL,
    protocol character varying(16) NOT NULL,
    kind character varying(24) NOT NULL,
    bucket_start timestamp with time zone NOT NULL,
    bytes_in bigint NOT NULL,
    bytes_out bigint NOT NULL,
    requests bigint NOT NULL,
    peak_connections integer NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT "PK_usage_hourly" PRIMARY KEY (id)
);

CREATE TABLE browser_session (
    id character varying(40) NOT NULL,
    account_id character varying(40) NOT NULL,
    family_id character varying(40) NOT NULL,
    refresh_digest character varying(80) NOT NULL,
    previous_refresh_digest character varying(80),
    previous_expires_at timestamp with time zone,
    csrf_digest character varying(80),
    created_at timestamp with time zone NOT NULL,
    last_used_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone,
    revoked_reason character varying(500),
    ip character varying(45),
    user_agent character varying(512),
    CONSTRAINT "PK_browser_session" PRIMARY KEY (id),
    CONSTRAINT "FK_browser_session_account_account_id" FOREIGN KEY (account_id) REFERENCES account (id) ON DELETE CASCADE
);

CREATE TABLE login_token (
    id character varying(40) NOT NULL,
    account_id character varying(40) NOT NULL,
    purpose character varying(32) NOT NULL,
    token_digest character varying(80) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    created_at timestamp with time zone NOT NULL,
    consumed_at timestamp with time zone,
    ip character varying(45),
    CONSTRAINT "PK_login_token" PRIMARY KEY (id),
    CONSTRAINT "FK_login_token_account_account_id" FOREIGN KEY (account_id) REFERENCES account (id) ON DELETE CASCADE
);

CREATE TABLE platform_member (
    id character varying(40) NOT NULL,
    account_id character varying(40) NOT NULL,
    role character varying(24) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone,
    CONSTRAINT "PK_platform_member" PRIMARY KEY (id),
    CONSTRAINT "FK_platform_member_account_account_id" FOREIGN KEY (account_id) REFERENCES account (id) ON DELETE CASCADE
);

CREATE TABLE tenant (
    id character varying(40) NOT NULL,
    slug character varying(63) NOT NULL,
    name character varying(200) NOT NULL,
    owner_account_id character varying(40) NOT NULL,
    plan character varying(32) NOT NULL,
    cidr character varying(64),
    status character varying(32) NOT NULL,
    p2p_enabled boolean NOT NULL,
    tcp_enabled boolean NOT NULL,
    suspension_reason character varying(500),
    max_devices integer NOT NULL,
    max_edges integer NOT NULL,
    max_tcp_udp_ports integer NOT NULL,
    max_domains integer NOT NULL,
    max_bandwidth_mbps integer NOT NULL,
    max_monthly_bytes bigint NOT NULL,
    max_concurrent_sessions integer NOT NULL,
    max_relay_monthly_bytes bigint NOT NULL,
    policy_version bigint NOT NULL,
    created_at timestamp with time zone NOT NULL,
    version bigint NOT NULL,
    CONSTRAINT "PK_tenant" PRIMARY KEY (id),
    CONSTRAINT "AK_tenant_id_slug" UNIQUE (id, slug),
    CONSTRAINT "FK_tenant_account_owner_account_id" FOREIGN KEY (owner_account_id) REFERENCES account (id) ON DELETE RESTRICT
);

CREATE TABLE acl_rule (
    id character varying(40) NOT NULL,
    tenant_id character varying(40) NOT NULL,
    action character varying(16) NOT NULL,
    priority integer NOT NULL,
    enabled boolean NOT NULL,
    src text[] NOT NULL,
    dst text[] NOT NULL,
    ports text[] NOT NULL,
    description character varying(500) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone,
    version bigint NOT NULL,
    CONSTRAINT "PK_acl_rule" PRIMARY KEY (id),
    CONSTRAINT "AK_acl_rule_tenant_id_id" UNIQUE (tenant_id, id),
    CONSTRAINT "FK_acl_rule_tenant_tenant_id" FOREIGN KEY (tenant_id) REFERENCES tenant (id) ON DELETE CASCADE
);

CREATE TABLE device (
    id character varying(40) NOT NULL,
    tenant_id character varying(40) NOT NULL,
    name character varying(63) NOT NULL,
    hostname character varying(253),
    os character varying(64),
    arch character varying(32),
    client_version character varying(64),
    wire_guard_public_key character varying(64) NOT NULL,
    session_public_key character varying(64) NOT NULL,
    enroll_key_id character varying(40),
    virtual_ip character varying(45),
    node_id character varying(40),
    state character varying(16) NOT NULL,
    ephemeral boolean NOT NULL,
    expires_at timestamp with time zone,
    tags text[] NOT NULL,
    applied_policy_version bigint NOT NULL,
    created_at timestamp with time zone NOT NULL,
    last_seen_at timestamp with time zone,
    revoked_at timestamp with time zone,
    revoked_reason character varying(500),
    version bigint NOT NULL,
    CONSTRAINT "PK_device" PRIMARY KEY (id),
    CONSTRAINT "AK_device_tenant_id_id" UNIQUE (tenant_id, id),
    CONSTRAINT "FK_device_tenant_tenant_id" FOREIGN KEY (tenant_id) REFERENCES tenant (id) ON DELETE CASCADE
);

CREATE TABLE domain_reservation (
    id character varying(40) NOT NULL,
    tenant_id character varying(40) NOT NULL,
    hostname character varying(253) NOT NULL,
    kind character varying(24) NOT NULL,
    state character varying(32) NOT NULL,
    usage_state character varying(24) NOT NULL,
    cname_target character varying(253),
    cname_requested_at timestamp with time zone,
    cname_checked_at timestamp with time zone,
    last_dns_error character varying(1000),
    certificate_id character varying(40),
    verified_at timestamp with time zone,
    available_at timestamp with time zone,
    needs_action_reason character varying(500),
    description character varying(500) NOT NULL,
    isolation_until timestamp with time zone,
    released_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    version bigint NOT NULL,
    CONSTRAINT "PK_domain_reservation" PRIMARY KEY (id),
    CONSTRAINT "AK_domain_reservation_tenant_id_id" UNIQUE (tenant_id, id),
    CONSTRAINT "FK_domain_reservation_tenant_tenant_id" FOREIGN KEY (tenant_id) REFERENCES tenant (id) ON DELETE CASCADE
);

CREATE TABLE tcp_address_reservation (
    id character varying(40) NOT NULL,
    tenant_id character varying(40) NOT NULL,
    region character varying(64) NOT NULL,
    hostname character varying(253) NOT NULL,
    port integer NOT NULL,
    listen_domain character varying(253) NOT NULL,
    state character varying(24) NOT NULL,
    usage_state character varying(24) NOT NULL,
    description character varying(500) NOT NULL,
    needs_action_reason character varying(500),
    isolation_until timestamp with time zone,
    released_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    version bigint NOT NULL,
    CONSTRAINT "PK_tcp_address_reservation" PRIMARY KEY (id),
    CONSTRAINT "AK_tcp_address_reservation_tenant_id_id" UNIQUE (tenant_id, id),
    CONSTRAINT "FK_tcp_address_reservation_tenant_tenant_id" FOREIGN KEY (tenant_id) REFERENCES tenant (id) ON DELETE CASCADE
);

CREATE TABLE tenant_member (
    id character varying(40) NOT NULL,
    tenant_id character varying(40) NOT NULL,
    account_id character varying(40) NOT NULL,
    role character varying(16) NOT NULL,
    allow_self_enroll boolean NOT NULL,
    allow_endpoint_publish boolean NOT NULL,
    created_at timestamp with time zone NOT NULL,
    invited_at timestamp with time zone,
    revoked_at timestamp with time zone,
    CONSTRAINT "PK_tenant_member" PRIMARY KEY (id),
    CONSTRAINT "FK_tenant_member_account_account_id" FOREIGN KEY (account_id) REFERENCES account (id) ON DELETE CASCADE,
    CONSTRAINT "FK_tenant_member_tenant_tenant_id" FOREIGN KEY (tenant_id) REFERENCES tenant (id) ON DELETE CASCADE
);

CREATE TABLE edge (
    id character varying(40) NOT NULL,
    tenant_id character varying(40) NOT NULL,
    device_id character varying(40) NOT NULL,
    protocol character varying(16) NOT NULL,
    domain_reservation_id character varying(40),
    tcp_address_id character varying(40),
    name character varying(200) NOT NULL,
    local_addr character varying(253),
    require_basic_auth boolean NOT NULL,
    basic_auth_user character varying(200),
    basic_auth_hash character varying(512),
    desired_state character varying(16) NOT NULL,
    state character varying(16) NOT NULL,
    disabled_by character varying(16) NOT NULL,
    state_reason character varying(1000),
    state_observed_at timestamp with time zone,
    node_id character varying(40),
    lease_id character varying(40),
    lease_epoch bigint NOT NULL,
    description character varying(500) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    deleted_at timestamp with time zone,
    version bigint NOT NULL,
    CONSTRAINT "PK_edge" PRIMARY KEY (id),
    CONSTRAINT "FK_edge_device_tenant_id_device_id" FOREIGN KEY (tenant_id, device_id) REFERENCES device (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT "FK_edge_domain_reservation_tenant_id_domain_reservation_id" FOREIGN KEY (tenant_id, domain_reservation_id) REFERENCES domain_reservation (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT "FK_edge_tcp_address_reservation_tenant_id_tcp_address_id" FOREIGN KEY (tenant_id, tcp_address_id) REFERENCES tcp_address_reservation (tenant_id, id) ON DELETE RESTRICT
);

CREATE UNIQUE INDEX ix_account_normalized_email ON account (normalized_email);

CREATE INDEX ix_account_status ON account (status);

CREATE INDEX ix_acl_rule_tenant_id_priority ON acl_rule (tenant_id, priority);

CREATE INDEX ix_audit_entry_created_at ON audit_entry (created_at);

CREATE INDEX ix_audit_entry_request_id ON audit_entry (request_id);

CREATE INDEX ix_audit_entry_tenant_id_created_at ON audit_entry (tenant_id, created_at);

CREATE INDEX ix_audit_entry_ticket_id ON audit_entry (ticket_id);

CREATE UNIQUE INDEX ix_auth_key_secret_digest ON auth_key (secret_digest);

CREATE INDEX ix_auth_key_tenant_id_kind ON auth_key (tenant_id, kind);

CREATE UNIQUE INDEX ix_background_operation_event_id ON background_operation (event_id);

CREATE INDEX ix_background_operation_state_next_attempt_at ON background_operation (state, next_attempt_at);

CREATE INDEX ix_background_operation_tenant_id_created_at ON background_operation (tenant_id, created_at);

CREATE INDEX ix_browser_session_account_id_family_id ON browser_session (account_id, family_id);

CREATE INDEX ix_browser_session_expires_at ON browser_session (expires_at);

CREATE UNIQUE INDEX ix_browser_session_refresh_digest ON browser_session (refresh_digest);

CREATE UNIQUE INDEX ix_data_node_name ON data_node (name);

CREATE INDEX ix_data_node_region_status ON data_node (region, status);

CREATE UNIQUE INDEX ix_data_node_secret_digest ON data_node (secret_digest) WHERE secret_digest IS NOT NULL;

CREATE INDEX ix_data_node_status ON data_node (status);

CREATE UNIQUE INDEX ix_device_enroll_key_id_wire_guard_public_key ON device (enroll_key_id, wire_guard_public_key) WHERE enroll_key_id IS NOT NULL;

CREATE INDEX ix_device_node_id ON device (node_id);

CREATE INDEX ix_device_tenant_id ON device (tenant_id);

CREATE UNIQUE INDEX ix_device_tenant_id_name ON device (tenant_id, name) WHERE revoked_at IS NULL;

CREATE UNIQUE INDEX ix_device_wire_guard_public_key ON device (wire_guard_public_key);

CREATE INDEX ix_device_challenge_state_expires_at ON device_challenge (state, expires_at);

CREATE UNIQUE INDEX ix_device_challenge_token_digest ON device_challenge (token_digest);

CREATE UNIQUE INDEX ix_domain_reservation_cname_target ON domain_reservation (cname_target) WHERE cname_target IS NOT NULL;

CREATE UNIQUE INDEX ix_domain_reservation_hostname ON domain_reservation (hostname);

CREATE INDEX ix_domain_reservation_tenant_id_state ON domain_reservation (tenant_id, state);

CREATE INDEX ix_edge_device_id ON edge (device_id);

CREATE UNIQUE INDEX ix_edge_domain_reservation_id ON edge (domain_reservation_id) WHERE domain_reservation_id IS NOT NULL AND state IN ('Pending','Active') AND deleted_at IS NULL;

CREATE UNIQUE INDEX ix_edge_tcp_address_id ON edge (tcp_address_id) WHERE tcp_address_id IS NOT NULL AND state IN ('Pending','Active') AND deleted_at IS NULL;

CREATE INDEX ix_edge_tenant_id_device_id ON edge (tenant_id, device_id);

CREATE INDEX ix_edge_tenant_id_domain_reservation_id ON edge (tenant_id, domain_reservation_id);

CREATE INDEX ix_edge_tenant_id_state ON edge (tenant_id, state);

CREATE INDEX ix_edge_tenant_id_tcp_address_id ON edge (tenant_id, tcp_address_id);

CREATE INDEX ix_idempotency_record_expires_at ON idempotency_record (expires_at);

CREATE UNIQUE INDEX ix_idempotency_record_scope_key ON idempotency_record (scope, key);

CREATE INDEX ix_lease_edge_id ON lease (edge_id);

CREATE INDEX ix_lease_expires_at ON lease (expires_at);

CREATE UNIQUE INDEX ix_lease_kind_value ON lease (kind, value) WHERE released_at IS NULL;

CREATE INDEX ix_lease_tenant_id ON lease (tenant_id);

CREATE INDEX ix_login_token_account_id_purpose ON login_token (account_id, purpose);

CREATE UNIQUE INDEX ix_login_token_token_digest ON login_token (token_digest);

CREATE UNIQUE INDEX ix_platform_member_account_id ON platform_member (account_id);

CREATE UNIQUE INDEX ix_platform_setting_key ON platform_setting (key);

CREATE INDEX ix_report_normalized_host ON report (normalized_host);

CREATE UNIQUE INDEX ix_report_reference ON report (reference);

CREATE INDEX ix_report_state_priority_created_at ON report (state, priority, created_at);

CREATE INDEX ix_report_tenant_id ON report (tenant_id);

CREATE INDEX ix_revocation_purge_at ON revocation (purge_at);

CREATE INDEX ix_revocation_tenant_id_revoked_at ON revocation (tenant_id, revoked_at);

CREATE UNIQUE INDEX ix_tcp_address_reservation_listen_domain_port ON tcp_address_reservation (listen_domain, port) WHERE released_at IS NULL;

CREATE INDEX ix_tcp_address_reservation_tenant_id_region ON tcp_address_reservation (tenant_id, region);

CREATE INDEX ix_tenant_owner_account_id ON tenant (owner_account_id);

CREATE UNIQUE INDEX ix_tenant_slug ON tenant (slug);

CREATE INDEX ix_tenant_member_account_id ON tenant_member (account_id);

CREATE UNIQUE INDEX ix_tenant_member_tenant_id_account_id ON tenant_member (tenant_id, account_id);

CREATE INDEX ix_tls_certificate_hostname_not_after ON tls_certificate (hostname, not_after);

CREATE INDEX ix_tls_certificate_state ON tls_certificate (state);

CREATE INDEX ix_usage_batch_accepted_at ON usage_batch (accepted_at);

CREATE UNIQUE INDEX ix_usage_batch_batch_id ON usage_batch (batch_id);

CREATE INDEX ix_usage_hourly_tenant_id_bucket_start ON usage_hourly (tenant_id, bucket_start);

CREATE UNIQUE INDEX ix_usage_hourly_tenant_id_node_id_device_id_protocol_kind_bucket_start ON usage_hourly (tenant_id, node_id, device_id, protocol, kind, bucket_start);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261128152052_Init', '10.0.12');

COMMIT;

