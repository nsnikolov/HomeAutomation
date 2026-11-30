-- Per-device control settings, provider-neutral, on the device row that already holds the display name.
-- require_confirmation: a manual ON/OFF must carry an explicit confirmation. Every existing device starts at TRUE.
--   It replaces the eWeLink-only, name-based "protected relay" rule and is separate from relay write enablement.
-- icon: a presentation kind chosen by the operator (for example boiler or inverterIn); NULL means "derive from the model".
ALTER TABLE devices
    ADD COLUMN require_confirmation BOOLEAN NOT NULL DEFAULT TRUE,
    ADD COLUMN icon VARCHAR(32) CHARACTER SET ascii COLLATE ascii_bin NULL;

-- The relay command audit records whether the device required confirmation and whether the request carried it.
ALTER TABLE ewelink_relay_commands
    ADD COLUMN confirmation_required BOOLEAN NULL,
    ADD COLUMN confirmed BOOLEAN NULL;

ALTER TABLE management_audit DROP CHECK ck_management_audit_action;
ALTER TABLE management_audit ADD CONSTRAINT ck_management_audit_action CHECK (action IN (
    'propertyCreated', 'propertyUpdated', 'propertyDeleted', 'roomCreated', 'roomUpdated', 'roomDeleted',
    'deviceAssigned', 'deviceRoomChanged', 'deviceRenamed', 'deviceTransferredOut', 'deviceTransferredIn',
    'roomAssignmentsCleared', 'deviceConfirmationChanged'));
