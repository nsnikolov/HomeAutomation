-- Energy per device and property-local day, computed from stored telemetry at most every 15 minutes (DeviceEnergyDays).
-- source: measured (a device energy counter series), estimated (active power integrated over covered time, as History does)
--         or none (no usable reading yet). Measured and estimated values are never combined.
-- coverage: covered seconds / elapsed seconds of the local day (0–1); kwh integrates covered time only, never extrapolates.
-- day_start_utc/day_end_utc: the local day's bounds, 23 or 25 hours on a daylight-saving day.
CREATE TABLE IF NOT EXISTS device_energy_days (
    device_id BIGINT NOT NULL,
    property_id BIGINT NOT NULL,
    local_date DATE NOT NULL,
    source VARCHAR(16) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    kwh DECIMAL(12,4) NULL,
    status VARCHAR(16) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    coverage DECIMAL(6,5) NOT NULL,
    covered_seconds INT UNSIGNED NOT NULL,
    elapsed_seconds INT UNSIGNED NOT NULL,
    series_id BIGINT NULL,
    day_start_utc DATETIME(6) NOT NULL,
    day_end_utc DATETIME(6) NOT NULL,
    computed_at_utc DATETIME(6) NOT NULL,
    PRIMARY KEY (device_id, local_date),
    KEY ix_device_energy_property (property_id, local_date),
    CONSTRAINT fk_device_energy_device FOREIGN KEY (device_id) REFERENCES devices(id),
    CONSTRAINT fk_device_energy_property FOREIGN KEY (property_id) REFERENCES properties(id),
    CONSTRAINT ck_device_energy_source CHECK (source IN ('measured', 'estimated', 'none')),
    CONSTRAINT ck_device_energy_coverage CHECK (coverage >= 0 AND coverage <= 1),
    CONSTRAINT ck_device_energy_kwh CHECK (kwh IS NULL OR kwh >= 0)
) ENGINE=InnoDB;
