-- Heat-pump energy buckets from the ONECTA consumptionData arrays, kept beyond the provider's short windows.
-- One row per device, kind, resolution and local slot start; every poll upserts the arrays it received, so a repeated
-- poll never duplicates and the newest value of a slot wins.
--   kind: electricalHeating (consumptionData.electrical.heating) or heatProduced (a heat series, when a source provides one)
--   resolution: 2h (array d), day (array w) or month (array m)
--   local_start: wall-clock start in the property's time zone; start_utc/end_utc are the matching instants, so a DST day keeps
--     its 12 local two-hour slots, one of which lasts 1 or 3 hours
--   preliminary: the slot was not yet closed when it was last written
CREATE TABLE IF NOT EXISTS heatpump_energy_slots (
    device_key CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    kind VARCHAR(24) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    resolution VARCHAR(8) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    local_start DATETIME NOT NULL,
    start_utc DATETIME(6) NOT NULL,
    end_utc DATETIME(6) NOT NULL,
    value_kwh DECIMAL(12,3) NOT NULL,
    preliminary BOOLEAN NOT NULL,
    source_array CHAR(1) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    source_index TINYINT UNSIGNED NOT NULL,
    updated_at_utc DATETIME(6) NOT NULL,
    PRIMARY KEY (device_key, kind, resolution, local_start),
    KEY ix_heatpump_energy_utc (device_key, kind, resolution, start_utc),
    CONSTRAINT fk_heatpump_energy_device FOREIGN KEY (device_key) REFERENCES daikin_devices(public_id),
    CONSTRAINT ck_heatpump_energy_kind CHECK (kind IN ('electricalHeating', 'heatProduced')),
    CONSTRAINT ck_heatpump_energy_resolution CHECK (resolution IN ('2h', 'day', 'month')),
    CONSTRAINT ck_heatpump_energy_source CHECK (source_array IN ('d', 'w', 'm')),
    CONSTRAINT ck_heatpump_energy_value CHECK (value_kwh >= 0)
) ENGINE=InnoDB;
