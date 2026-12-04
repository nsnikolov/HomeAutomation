-- Automation effect checks, time windows and yielding (prompt 0085, part 1). Additive; every default keeps existing rules unchanged.

-- Episode options: time window, rules this one yields to, minimum episode time and the wait after a failed effect check, JSON.
ALTER TABLE automation_rules
    ADD COLUMN episode_options JSON NULL;

-- Property coordinates for sun-based windows (sunrise + offset .. sunset - offset). NULL: the fixed local times are used.
ALTER TABLE automation_settings
    ADD COLUMN latitude DECIMAL(8,5) NULL,
    ADD COLUMN longitude DECIMAL(8,5) NULL;

-- Effect check of an episode: when it is due, the watched values before the episode with their limits, the outcome and its detail.
-- load_watts is the power of the switched device used for the limits and the energy estimate.
ALTER TABLE automation_episodes
    ADD COLUMN effect_status VARCHAR(8) NULL,
    ADD COLUMN effect_due_at_utc DATETIME(6) NULL,
    ADD COLUMN effect_baseline JSON NULL,
    ADD COLUMN effect_detail VARCHAR(300) NULL,
    ADD COLUMN load_watts DOUBLE NULL,
    ADD KEY ix_automation_episodes_rule (rule_id, closed_at_utc),
    ADD CONSTRAINT ck_automation_episodes_effect CHECK (effect_status IS NULL OR effect_status IN ('pending', 'passed', 'failed', 'skipped'));
