-- Dashboard tiles: each measurement is a tile with a variant, a size and, for sums and value-with-target tiles, extra sensors.
-- Existing rows become small single-value tiles, so saved layouts render as before without any manual step.
ALTER TABLE dashboard_values
    ADD COLUMN tile_variant VARCHAR(12) NOT NULL DEFAULT 'value',
    ADD COLUMN tile_size VARCHAR(6) NOT NULL DEFAULT 'small',
    ADD COLUMN tile_parts JSON NULL,
    ADD CONSTRAINT ck_dashboard_tile_variant CHECK (tile_variant IN ('value', 'sum', 'valueTarget', 'status')),
    ADD CONSTRAINT ck_dashboard_tile_size CHECK (tile_size IN ('small', 'wide', 'large'));
