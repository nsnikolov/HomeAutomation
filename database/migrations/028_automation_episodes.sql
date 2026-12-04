-- Automation episodes: a start trigger sheds loads, an end trigger restores what the episode changed, per action.
-- Every default is safe and keeps stage-1 rules unchanged: a rule without an end trigger fires single actions as before.

-- Episode settings on the rule. end_trigger NULL means a single-action rule (stage 1).
--   steps: optional extra stages with their own condition (for example battery below 50%), JSON.
--   restore_step_seconds: pause between devices while restoring.
--   episode_notifications: which episode events notify (start, end with a summary, restore problems), JSON.
--   recovery_label: short text for the banner, for example "стабилна мрежа".
ALTER TABLE automation_rules
    ADD COLUMN end_trigger JSON NULL,
    ADD COLUMN steps JSON NULL,
    ADD COLUMN restore_step_seconds SMALLINT UNSIGNED NOT NULL DEFAULT 45,
    ADD COLUMN episode_notifications JSON NULL,
    ADD COLUMN recovery_label VARCHAR(60) NULL;

-- Detection state per rule and trigger: 'start' (the stage-1 trigger), 'end', or 'step:N'.
ALTER TABLE automation_rule_state
    ADD COLUMN trigger_key VARCHAR(16) CHARACTER SET ascii COLLATE ascii_bin NOT NULL DEFAULT 'start',
    ADD KEY ix_automation_rule_state_rule (rule_id);
ALTER TABLE automation_rule_state DROP PRIMARY KEY, ADD PRIMARY KEY (rule_id, trigger_key);

-- One open episode per rule. status: active (loads shed), restoring (end detected, restoring device by device), closed.
-- mode is the effective mode when the episode started; restore decisions use the mode in effect at each step.
CREATE TABLE automation_episodes (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    property_id BIGINT NOT NULL,
    rule_id BIGINT NOT NULL,
    rule_name VARCHAR(120) NOT NULL,
    mode VARCHAR(8) NOT NULL,
    status VARCHAR(10) NOT NULL,
    started_at_utc DATETIME(6) NOT NULL,
    start_detail JSON NULL,
    fired_steps VARCHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL DEFAULT '',
    end_detected_at_utc DATETIME(6) NULL,
    restore_next_at_utc DATETIME(6) NULL,
    interruptions INT NOT NULL DEFAULT 0,
    closed_at_utc DATETIME(6) NULL,
    close_reason VARCHAR(24) NULL,
    open_rule BIGINT GENERATED ALWAYS AS (IF(status <> 'closed', rule_id, NULL)) STORED,
    UNIQUE KEY ux_automation_episode_open (open_rule),
    KEY ix_automation_episodes_property (property_id, started_at_utc),
    CONSTRAINT fk_automation_episodes_rule FOREIGN KEY (rule_id) REFERENCES automation_rules(id),
    CONSTRAINT ck_automation_episodes_mode CHECK (mode IN ('simulate', 'live')),
    CONSTRAINT ck_automation_episodes_status CHECK (status IN ('active', 'restoring', 'closed'))
) ENGINE=InnoDB;

-- The state before an episode changed a device, one row per device and operation. The first value is kept: a repeated start
-- during restoring re-applies the actions but never overwrites before_value, so "off" is never remembered as normal.
-- status: applied, restoring (command awaiting readback), retry, restored, would_restore (simulation), kept (restore mode none),
-- not_restored (with a reason, for example a manual change during the episode) or failed (after three attempts).
CREATE TABLE automation_snapshots (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    episode_id BIGINT NOT NULL,
    property_id BIGINT NOT NULL,
    rule_id BIGINT NOT NULL,
    device_id BIGINT NOT NULL,
    device_name VARCHAR(160) NOT NULL,
    operation VARCHAR(16) NOT NULL,
    stage TINYINT UNSIGNED NOT NULL,
    sequence INT NOT NULL,
    before_value VARCHAR(32) NULL,
    applied_value VARCHAR(32) NOT NULL,
    applied_at_utc DATETIME(6) NOT NULL,
    restore_mode VARCHAR(16) NOT NULL,
    restore_value VARCHAR(32) NULL,
    status VARCHAR(14) NOT NULL,
    reason VARCHAR(32) NULL,
    attempts TINYINT UNSIGNED NOT NULL DEFAULT 0,
    next_attempt_at_utc DATETIME(6) NULL,
    command_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NULL,
    restored_value VARCHAR(32) NULL,
    restored_at_utc DATETIME(6) NULL,
    consumed_at_utc DATETIME(6) NULL,
    UNIQUE KEY ux_automation_snapshot (episode_id, device_id, operation),
    KEY ix_automation_snapshots_property (property_id, applied_at_utc),
    CONSTRAINT fk_automation_snapshots_episode FOREIGN KEY (episode_id) REFERENCES automation_episodes(id),
    CONSTRAINT ck_automation_snapshots_restore CHECK (restore_mode IN ('restorePrevious', 'none', 'setSpecific'))
) ENGINE=InnoDB;

-- Runs name their episode and phase: single (stage 1), start, step, reapply or restore.
ALTER TABLE automation_runs
    ADD COLUMN episode_id BIGINT NULL,
    ADD COLUMN phase VARCHAR(8) NOT NULL DEFAULT 'single',
    ADD KEY ix_automation_runs_episode (episode_id, id);
ALTER TABLE automation_runs DROP CHECK ck_automation_runs_result;
ALTER TABLE automation_runs MODIFY COLUMN result VARCHAR(14) NOT NULL;
ALTER TABLE automation_runs ADD CONSTRAINT ck_automation_runs_result
    CHECK (result IN ('would_run', 'would_restore', 'sent', 'confirmed', 'failed', 'skipped'));
