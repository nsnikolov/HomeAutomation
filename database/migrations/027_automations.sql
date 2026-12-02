-- Automation rules, stage 1: trigger + conditions + device actions + safety settings, with a run history.
-- Every default is safe: no device may be targeted (allow_automation = FALSE), every rule simulates, and live execution is
-- off for every property (automation_settings.live = FALSE, or no row at all). Nothing in this migration sends a command.

-- Per-device automation settings, provider-neutral, next to require_confirmation (migration 022).
--   allow_automation: only devices with TRUE can be the target of an automatic action. Independent of manual confirmation and
--   of provider relay write enablement. Altherma, Tuya and Growatt devices are never targets, whatever this flag says.
--   min_on_minutes / min_off_minutes: minimum time a device stays on or off before an automation may switch it again.
ALTER TABLE devices
    ADD COLUMN allow_automation BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN min_on_minutes SMALLINT UNSIGNED NOT NULL DEFAULT 0,
    ADD COLUMN min_off_minutes SMALLINT UNSIGNED NOT NULL DEFAULT 0;

-- Per-property switches. A missing row means the defaults: simulation only, not stopped, manual commands win for 60 minutes.
CREATE TABLE automation_settings (
    property_id BIGINT NOT NULL PRIMARY KEY,
    live BOOLEAN NOT NULL DEFAULT FALSE,
    stopped BOOLEAN NOT NULL DEFAULT FALSE,
    stopped_at_utc DATETIME(6) NULL,
    stopped_by VARCHAR(64) NULL,
    manual_hold_minutes SMALLINT UNSIGNED NOT NULL DEFAULT 60,
    updated_by VARCHAR(64) NULL,
    updated_at_utc DATETIME(6) NULL,
    CONSTRAINT fk_automation_settings_property FOREIGN KEY (property_id) REFERENCES properties(id)
) ENGINE=InnoDB;

CREATE TABLE automation_rules (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    property_id BIGINT NOT NULL,
    name VARCHAR(120) NOT NULL,
    description VARCHAR(500) NULL,
    enabled BOOLEAN NOT NULL DEFAULT FALSE,
    mode VARCHAR(8) NOT NULL DEFAULT 'simulate',
    trigger_definition JSON NOT NULL,
    actions JSON NOT NULL,
    cooldown_minutes SMALLINT UNSIGNED NOT NULL DEFAULT 0,
    max_runs_per_hour SMALLINT UNSIGNED NOT NULL DEFAULT 4,
    priority SMALLINT NOT NULL DEFAULT 0,
    template_code VARCHAR(48) NULL,
    revision INT NOT NULL DEFAULT 1,
    created_by VARCHAR(64) NOT NULL,
    created_at_utc DATETIME(6) NOT NULL,
    updated_by VARCHAR(64) NOT NULL,
    updated_at_utc DATETIME(6) NOT NULL,
    deleted_at_utc DATETIME(6) NULL,
    KEY ix_automation_rules_property (property_id, deleted_at_utc, enabled),
    CONSTRAINT fk_automation_rules_property FOREIGN KEY (property_id) REFERENCES properties(id),
    CONSTRAINT ck_automation_rules_mode CHECK (mode IN ('simulate', 'live'))
) ENGINE=InnoDB;

-- Detection state per rule: the condition phase (as for alert rules), the last schedule slot taken and the last incident event seen,
-- so a restart neither repeats nor skips a firing.
CREATE TABLE automation_rule_state (
    rule_id BIGINT NOT NULL PRIMARY KEY,
    property_id BIGINT NOT NULL,
    revision INT NOT NULL,
    phase VARCHAR(12) NOT NULL DEFAULT 'inactive',
    truth VARCHAR(8) NOT NULL DEFAULT 'unknown',
    true_since_utc DATETIME(6) NULL,
    false_since_utc DATETIME(6) NULL,
    active_since_utc DATETIME(6) NULL,
    inputs_observed_at_utc DATETIME(6) NULL,
    schedule_slot_utc DATETIME(6) NULL,
    incident_event_id BIGINT NULL,
    last_evaluated_at_utc DATETIME(6) NULL,
    last_fired_at_utc DATETIME(6) NULL,
    evidence JSON NULL,
    KEY ix_automation_rule_state_property (property_id),
    CONSTRAINT fk_automation_rule_state_rule FOREIGN KEY (rule_id) REFERENCES automation_rules(id)
) ENGINE=InnoDB;

-- One row per action decision. result: would_run (simulation), sent, confirmed, failed or skipped (with a reason code).
CREATE TABLE automation_runs (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    property_id BIGINT NOT NULL,
    rule_id BIGINT NOT NULL,
    rule_revision INT NOT NULL,
    rule_name VARCHAR(120) NOT NULL,
    fire_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    occurred_at_utc DATETIME(6) NOT NULL,
    trigger_kind VARCHAR(12) NOT NULL,
    trigger_detail JSON NULL,
    action_index TINYINT UNSIGNED NOT NULL,
    device_id BIGINT NOT NULL,
    device_name VARCHAR(160) NOT NULL,
    operation VARCHAR(16) NOT NULL,
    value VARCHAR(32) NOT NULL,
    mode VARCHAR(8) NOT NULL,
    result VARCHAR(12) NOT NULL,
    reason VARCHAR(32) NULL,
    reason_detail VARCHAR(300) NULL,
    command_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NULL,
    resolved_at_utc DATETIME(6) NULL,
    KEY ix_automation_runs_property (property_id, occurred_at_utc),
    KEY ix_automation_runs_rule (rule_id, occurred_at_utc),
    KEY ix_automation_runs_device (device_id, occurred_at_utc),
    KEY ix_automation_runs_open (result, occurred_at_utc),
    CONSTRAINT fk_automation_runs_rule FOREIGN KEY (rule_id) REFERENCES automation_rules(id),
    CONSTRAINT ck_automation_runs_mode CHECK (mode IN ('simulate', 'live')),
    CONSTRAINT ck_automation_runs_result CHECK (result IN ('would_run', 'sent', 'confirmed', 'failed', 'skipped'))
) ENGINE=InnoDB;

CREATE TABLE automation_evaluation_locks (
    property_id BIGINT NOT NULL PRIMARY KEY,
    last_evaluated_at_utc DATETIME(6) NULL,
    CONSTRAINT fk_automation_locks_property FOREIGN KEY (property_id) REFERENCES properties(id)
) ENGINE=InnoDB;

-- Command audits name the automation rule that sent a command; NULL means a manual command from a provider page.
ALTER TABLE daikin_commands ADD COLUMN automation_rule_id BIGINT NULL;
ALTER TABLE ewelink_relay_commands ADD COLUMN automation_rule_id BIGINT NULL;

ALTER TABLE management_audit DROP CHECK ck_management_audit_action;
ALTER TABLE management_audit ADD CONSTRAINT ck_management_audit_action CHECK (action IN (
    'propertyCreated', 'propertyUpdated', 'propertyDeleted', 'roomCreated', 'roomUpdated', 'roomDeleted',
    'deviceAssigned', 'deviceRoomChanged', 'deviceRenamed', 'deviceTransferredOut', 'deviceTransferredIn',
    'roomAssignmentsCleared', 'deviceConfirmationChanged', 'deviceAutomationChanged', 'automationsLiveChanged',
    'automationsStopped', 'automationsResumed'));
