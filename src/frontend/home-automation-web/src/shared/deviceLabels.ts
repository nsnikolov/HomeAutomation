/**
 * One way to name a device in a list that mixes providers, so equal names stay apart: “Heatpump · Daikin термопомпа”,
 * “Heatpump · eWeLink реле”, “Sturgel kitchen · Tuya сензор”. Names in the database are never changed; this is presentation only.
 */
export const providerLabels: Record<string, string> = {
  daikin: 'Daikin', 'daikin-local': 'Daikin', ewelink: 'eWeLink', tuya: 'Tuya', 'tuya-sensor-report': 'Tuya', growatt: 'Growatt',
  simulator: 'Симулатор', logical: 'Логическо',
}

const kindLabels: Record<string, string> = {
  inverter: 'инвертор', battery: 'батерия', airconditioner: 'климатик', smartswitch: 'реле', sensor: 'сензор', heatpump: 'термопомпа',
  relay: 'реле', boiler: 'реле',
}

export const providerLabel = (provider: string | null | undefined) =>
  provider ? providerLabels[provider] ?? provider : ''

export const kindLabel = (kind: string | null | undefined) =>
  kind ? kindLabels[kind.toLowerCase()] ?? '' : ''

/** The provider and, when known, the device type: “Daikin термопомпа”, “eWeLink реле”. Empty when neither is known. */
export function deviceKindText(provider: string | null | undefined, kind?: string | null) {
  return [providerLabel(provider), kindLabel(kind)].filter(Boolean).join(' ')
}

/** “Heatpump · eWeLink реле”; the bare name when neither provider nor type is known. */
export function deviceLabel(device: { name: string; provider?: string | null; kind?: string | null }) {
  const suffix = deviceKindText(device.provider, device.kind)
  return suffix ? `${device.name} · ${suffix}` : device.name
}
