import { describe, expect, it } from 'vitest'
import { deviceKindText, deviceLabel } from './deviceLabels'

describe('device labels in mixed-provider lists', () => {
  it('keeps equal names apart by provider and type without renaming', () => {
    expect(deviceLabel({ name: 'Heatpump', provider: 'daikin', kind: 'HeatPump' })).toBe('Heatpump · Daikin термопомпа')
    expect(deviceLabel({ name: 'Heatpump', provider: 'ewelink', kind: 'SmartSwitch' })).toBe('Heatpump · eWeLink реле')
    expect(deviceLabel({ name: 'Sturgel Kitchen', provider: 'daikin', kind: 'AirConditioner' })).toBe('Sturgel Kitchen · Daikin климатик')
    expect(deviceLabel({ name: 'Sturgel kitchen', provider: 'tuya', kind: 'Sensor' })).toBe('Sturgel kitchen · Tuya сензор')
  })

  it('falls back to the provider alone or the bare name', () => {
    expect(deviceLabel({ name: 'Meter', provider: 'growatt' })).toBe('Meter · Growatt')
    expect(deviceLabel({ name: 'Meter' })).toBe('Meter')
    expect(deviceKindText('daikin-local')).toBe('Daikin')
    expect(deviceKindText(null, 'Unknown')).toBe('')
  })
})
