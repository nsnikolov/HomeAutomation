-- Web Push (prompt 0085, part 3): browser push subscriptions per user and device. The VAPID signing key is not stored here: it is an
-- installation-wide profile in the configuration vault (configuration_profiles, provider 'webpush'), sealed with the external vault key.
-- A subscription is never deleted (the runtime account has no DELETE): a removed or expired one (404/410 from the push service) is revoked.
CREATE TABLE IF NOT EXISTS push_subscriptions (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    user_id VARCHAR(64) NOT NULL,
    endpoint VARCHAR(1000) NOT NULL,
    endpoint_hash CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    p256dh VARCHAR(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    auth VARCHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    label VARCHAR(80) NOT NULL,
    created_at_utc DATETIME(6) NOT NULL,
    last_success_at_utc DATETIME(6) NULL,
    last_failure_at_utc DATETIME(6) NULL,
    failures INT NOT NULL DEFAULT 0,
    revoked_at_utc DATETIME(6) NULL,
    revoked_reason VARCHAR(24) NULL,
    UNIQUE KEY ux_push_subscription_endpoint (endpoint_hash),
    KEY ix_push_subscriptions_user (user_id, revoked_at_utc)
) ENGINE=InnoDB;
