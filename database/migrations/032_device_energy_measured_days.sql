-- Measured daily energy per device and property-local day (prompt 0094): closed days only, never today's open day.
-- source: device (the relay's own hundredDaysKwh statistics, eWeLink UIID 5/32) or export (a manual export from the eWeLink app).
--         A device value replaces an export value; an export never replaces a device value.
-- fetched_at_utc: the last time the device reported this day (updated on every successful fetch, even when unchanged);
-- imported_at_utc: when an export row was imported; updated_at_utc: when kwh or source last changed.
-- device_time_zone: the relay's own timeZone parameter (hours from UTC) at the fetch, when the inventory had it.
-- Kept apart from device_energy_days (estimates from power), so measured and estimated values are never mixed.
CREATE TABLE IF NOT EXISTS device_energy_measured_days (
    device_id BIGINT NOT NULL,
    property_id BIGINT NOT NULL,
    local_date DATE NOT NULL,
    kwh DECIMAL(8,2) NOT NULL,
    source VARCHAR(8) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    fetched_at_utc DATETIME(6) NULL,
    imported_at_utc DATETIME(6) NULL,
    updated_at_utc DATETIME(6) NOT NULL,
    device_time_zone DECIMAL(4,2) NULL,
    PRIMARY KEY (device_id, local_date),
    KEY ix_device_energy_measured_property (property_id, local_date),
    KEY ix_device_energy_measured_fetched (device_id, fetched_at_utc),
    CONSTRAINT fk_device_energy_measured_device FOREIGN KEY (device_id) REFERENCES devices(id),
    CONSTRAINT fk_device_energy_measured_property FOREIGN KEY (property_id) REFERENCES properties(id),
    CONSTRAINT ck_device_energy_measured_source CHECK (source IN ('device', 'export')),
    CONSTRAINT ck_device_energy_measured_kwh CHECK (kwh >= 0)
) ENGINE=InnoDB;
