-- One-time data defaults for the Countryside House eWeLink devices. The ledger runs this script once, and every statement
-- is a no-op when its device is absent, so a fresh installation or a later rerun changes nothing.
-- Devices are matched by their stable inventory key, "ewelink:" + SHA-256 of the eWeLink device id, never by name.
-- Migrations.ReportDeviceDefaultsAsync logs a warning for each device it could not find.

-- The boiler relay switches without a confirmation prompt.
UPDATE devices d JOIN properties p ON p.id = d.property_id
SET d.require_confirmation = FALSE
WHERE p.name = 'Countryside House' AND d.retired_at_utc IS NULL
  AND d.inventory_key = 'ewelink:90F0AD47A72CD97011719462C3EF1438B9560B94611BCBDB4222F6876F622941';

-- Icons for the six devices, only where the operator has not chosen one.
UPDATE devices d JOIN properties p ON p.id = d.property_id
SET d.icon = CASE d.inventory_key
    WHEN 'ewelink:72BD6F11611F81297E7CA3F5E507DCC4B4D0259F09BE2E332F19C1A879BD4048' THEN 'inverterIn'
    WHEN 'ewelink:9A50B6D1CAB9BB60B660157C4AC746665D68A4F27B2C4E1784018DC302926F5F' THEN 'inverterOut'
    WHEN 'ewelink:90F0AD47A72CD97011719462C3EF1438B9560B94611BCBDB4222F6876F622941' THEN 'boiler'
    WHEN 'ewelink:5C42A7E2E514C5BCAE96D7E07E797A639249976849498AECD62292E9672A08A1' THEN 'heatPump'
    WHEN 'ewelink:04D2999A54D12F5DCC076496FFC70458B0B1B3AC64C4ED3F951C1DF1277D8291' THEN 'cooker'
    WHEN 'ewelink:32A2D9E645DC577C2B319EDD335363644F04BAAD59BFFB8E79CF49AE24F9D2F5' THEN 'pipeHeater'
END
WHERE p.name = 'Countryside House' AND d.retired_at_utc IS NULL AND d.icon IS NULL
  AND d.inventory_key IN (
    'ewelink:72BD6F11611F81297E7CA3F5E507DCC4B4D0259F09BE2E332F19C1A879BD4048',
    'ewelink:9A50B6D1CAB9BB60B660157C4AC746665D68A4F27B2C4E1784018DC302926F5F',
    'ewelink:90F0AD47A72CD97011719462C3EF1438B9560B94611BCBDB4222F6876F622941',
    'ewelink:5C42A7E2E514C5BCAE96D7E07E797A639249976849498AECD62292E9672A08A1',
    'ewelink:04D2999A54D12F5DCC076496FFC70458B0B1B3AC64C4ED3F951C1DF1277D8291',
    'ewelink:32A2D9E645DC577C2B319EDD335363644F04BAAD59BFFB8E79CF49AE24F9D2F5');
