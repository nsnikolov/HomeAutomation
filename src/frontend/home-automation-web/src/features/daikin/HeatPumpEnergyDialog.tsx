import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Bar, CartesianGrid, Cell, ComposedChart, Line, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { api } from '../../shared/api'
import type { HeatPumpEnergyPoint, HeatPumpEnergyResolution, Property } from '../../shared/types'
import { bucketLabel, cop, intervalLabel, kwh, missingHeatNote, SHOW_ENERGY_DIAGNOSTICS } from './energy'

const resolutions: [HeatPumpEnergyResolution, string][] = [['2h', '2 часа'], ['day', 'Ден'], ['week', 'Седмица']]
// SVG presentation attributes cannot read CSS variables; these are the --tone-power/heating/target-fg token values.
const colors = { electrical: '#6e4b99', heat: '#b23a0c', cop: '#126c55' }
const kindLabels: Record<string, string> = { electricalHeating: 'ток · отопление', heatProduced: 'топлина · отопление' }

/** Read-only heating energy of one heat pump: 2-hour, daily or weekly bars from the stored ONECTA buckets. */
export default function HeatPumpEnergyDialog({ property, device }: { property: Property; device: string }) {
  const [resolution, setResolution] = useState<HeatPumpEnergyResolution>('day')
  const query = useQuery({
    queryKey: ['property', property.id, 'heatpump-energy', device, resolution, SHOW_ENERGY_DIAGNOSTICS],
    queryFn: ({ signal }) => api.daikinHeatPumpEnergy(property.id, device, resolution, { raw: SHOW_ENERGY_DIAGNOSTICS }, signal),
  })
  const view = query.data
  const data = (view?.points ?? []).map(point => ({ ...point, label: intervalLabel(point, resolution) }))
  return <div className="energy-dialog">
    <div className="monitor-view-toggle" role="group" aria-label="Разделителна способност">
      {resolutions.map(([value, label]) => <button key={value} type="button" aria-pressed={resolution === value}
        onClick={() => setResolution(value)}>{label}</button>)}
    </div>
    {query.isPending && <p role="status">Зареждане…</p>}
    {query.isError && <p role="alert">Данните за консумацията не са налични.</p>}
    {view && <>
      <p className="energy-totals" role="status">
        <strong>Ток {kwh(view.totals.electricalKwh)}</strong>
        {view.heatAvailable && <> · Топлина {kwh(view.totals.heatKwh)} · Среден COP {cop(view.totals.cop)}</>}
        {view.totals.preliminary && <span className="muted"> · включва предварителни стойности</span>}
      </p>
      {!view.heatAvailable && <p className="muted energy-note">{missingHeatNote}</p>}
      {data.length === 0 ? <p className="muted">Няма записани стойности за този период.</p> : <>
        <div className="energy-chart" aria-hidden="true">
          <ResponsiveContainer width="100%" height={260}>
            <ComposedChart data={data} margin={{ top: 8, right: view.heatAvailable ? 8 : 16, bottom: 0, left: 0 }}>
              <CartesianGrid stroke="#e3eaf0" vertical={false} />
              <XAxis dataKey="label" tick={{ fontSize: 11 }} interval="preserveStartEnd" minTickGap={12} />
              <YAxis yAxisId="kwh" tick={{ fontSize: 11 }} width={40}
                label={{ value: 'kWh', angle: -90, position: 'insideLeft', fontSize: 11, fill: '#59677a' }} />
              {view.heatAvailable && <YAxis yAxisId="cop" orientation="right" tick={{ fontSize: 11 }} width={34} />}
              <Tooltip content={({ active, payload }) => active && payload?.length
                ? <EnergyTip point={payload[0].payload as HeatPumpEnergyPoint & { label: string }} resolution={resolution} heat={view.heatAvailable} />
                : null} />
              <Bar yAxisId="kwh" dataKey="electricalKwh" name="Ток" fill={colors.electrical} radius={[3, 3, 0, 0]} isAnimationActive={false}>
                {data.map(point => <Cell key={point.startUtc} fillOpacity={point.preliminary ? 0.35 : 1}
                  stroke={point.preliminary ? colors.electrical : undefined} strokeDasharray={point.preliminary ? '3 2' : undefined} />)}
              </Bar>
              {view.heatAvailable && <Bar yAxisId="kwh" dataKey="heatKwh" name="Топлина" fill={colors.heat} radius={[3, 3, 0, 0]} isAnimationActive={false} />}
              {view.heatAvailable && <Line yAxisId="cop" dataKey="cop" name="COP" stroke={colors.cop} dot={false} isAnimationActive={false} />}
            </ComposedChart>
          </ResponsiveContainer>
        </div>
        <table className="sr-only" aria-label="Консумация по интервали">
          <thead><tr><th>Интервал</th><th>Ток</th>{view.heatAvailable && <><th>Топлина</th><th>COP</th></>}<th>Статус</th></tr></thead>
          <tbody>{data.map(point => <tr key={point.startUtc}>
            <td>{point.label}</td><td>{kwh(point.electricalKwh)}</td>
            {view.heatAvailable && <><td>{kwh(point.heatKwh)}</td><td>{cop(point.cop)}</td></>}
            <td>{point.preliminary ? 'Предварителна стойност' : 'Окончателна'}</td>
          </tr>)}</tbody>
        </table>
      </>}
      {SHOW_ENERGY_DIAGNOSTICS && view.raw && <details className="energy-raw">
        <summary>Проверка на данните</summary>
        <p className="muted">Сурови масиви от последния обичаен poll ({view.consumptionKeys?.join(', ') || '—'}), с предполагаемите етикети:
          d = вчера и днес по 2 часа, w = миналата и тази седмица (пон.–нед.), m = миналата и тази година по месеци.</p>
        {view.raw.map(series => <div key={`${series.kind}-${series.array}`}>
          <h4>{series.array} · {kindLabels[series.kind] ?? series.kind}</h4>
          <ol className="energy-raw-list">{series.buckets.map(bucket => <li key={bucket.index}>
            <span>[{bucket.index}] {bucketLabel(series.array, bucket.localStart, bucket.localEnd)}</span>
            <strong>{bucket.value == null ? 'null' : bucket.value}</strong></li>)}</ol>
        </div>)}
      </details>}
    </>}
  </div>
}

function EnergyTip({ point, resolution, heat }: { point: HeatPumpEnergyPoint & { label: string }; resolution: HeatPumpEnergyResolution; heat: boolean }) {
  return <div className="energy-tip">
    <strong>{intervalLabel(point, resolution)}</strong>
    <span>Ток {kwh(point.electricalKwh)}</span>
    {heat && <><span>Топлина {kwh(point.heatKwh)}</span><span>COP {cop(point.cop)}</span></>}
    {point.preliminary && <em>Предварителна стойност</em>}
  </div>
}
