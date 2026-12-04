-- Energy report (prompt 0085, part 2): daily totals per property, report settings and notifications that are not incidents.

-- One row per property and local date. The main totals are columns; the detail (sources, coverage, devices, statistics) is JSON.
-- closed: the day ended and was computed once more from its last values; open rows are today's running totals.
CREATE TABLE IF NOT EXISTS property_energy_days (
    property_id BIGINT NOT NULL,
    local_date DATE NOT NULL,
    day_start_utc DATETIME(6) NOT NULL,
    day_end_utc DATETIME(6) NOT NULL,
    solar_kwh DECIMAL(12,3) NULL,
    consumption_kwh DECIMAL(12,3) NULL,
    grid_import_kwh DECIMAL(12,3) NULL,
    detail JSON NOT NULL,
    closed BOOLEAN NOT NULL DEFAULT FALSE,
    computed_at_utc DATETIME(6) NOT NULL,
    PRIMARY KEY (property_id, local_date),
    CONSTRAINT fk_property_energy_days_property FOREIGN KEY (property_id) REFERENCES properties(id)
) ENGINE=InnoDB;

-- Report settings per property: one grid tariff in euro per kWh, and when the daily and weekly summaries are sent (local time).
-- weekly_day: 1 = Monday .. 7 = Sunday. The last sent dates keep each summary to one per day or week.
CREATE TABLE IF NOT EXISTS energy_settings (
    property_id BIGINT NOT NULL PRIMARY KEY,
    grid_price_eur_per_kwh DECIMAL(8,4) NULL,
    daily_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    daily_time CHAR(5) CHARACTER SET ascii COLLATE ascii_bin NOT NULL DEFAULT '08:00',
    weekly_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    weekly_day TINYINT UNSIGNED NOT NULL DEFAULT 1,
    weekly_time CHAR(5) CHARACTER SET ascii COLLATE ascii_bin NOT NULL DEFAULT '08:00',
    last_daily_date DATE NULL,
    last_weekly_date DATE NULL,
    updated_by VARCHAR(64) NULL,
    updated_at_utc DATETIME(6) NULL,
    CONSTRAINT fk_energy_settings_property FOREIGN KEY (property_id) REFERENCES properties(id),
    CONSTRAINT ck_energy_settings_values CHECK (weekly_day BETWEEN 1 AND 7 AND (grid_price_eur_per_kwh IS NULL OR grid_price_eur_per_kwh >= 0))
) ENGINE=InnoDB;

-- Notifications that belong to no incident (the energy summaries) carry a category and a link instead. Existing rows stay incidents.
-- category: incident, report, gridEpisode, surplusEpisode, automationEpisode or automationProblem.
ALTER TABLE notifications
    MODIFY COLUMN incident_id BIGINT NULL,
    MODIFY COLUMN event_id BIGINT NULL,
    ADD COLUMN category VARCHAR(24) CHARACTER SET ascii COLLATE ascii_bin NOT NULL DEFAULT 'incident',
    ADD COLUMN link VARCHAR(200) NULL;
