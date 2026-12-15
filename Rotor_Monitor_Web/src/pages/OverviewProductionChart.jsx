import { useState } from 'react'
import './OverviewProductionChart.css'

const types = [['pass', 'PASS'], ['fail', 'Material Fail'], ['ng', 'TEST FAIL']]

export default function OverviewProductionChart({ data, bucket }) {
  const [mode, setMode] = useState('volume')
  const [choice, setChoice] = useState(null)
  const pad = value => String(value ?? 0).padStart(2, '0')
  const points = data.map(row => {
    const counts = types.map(([key]) => Number(row[key] ?? (key === 'ng' ? row.testFail : 0)) || 0)
    return { id: [row.year, row.month, row.day, row.hour].join('-'),
      label: bucket === 'day' ? pad(row.day) + '/' + pad(row.month) : pad(row.hour) + ':00',
      counts, total: counts.reduce((sum, count) => sum + count, 0) }
  })
  const peak = points.reduce((best, point) => !best || point.total > best.total ? point : best, null)
  const selected = points.find(point => point.id === choice?.id)
  const scale = mode === 'quality' ? 100 : peak?.total || 1
  const totals = mode === 'volume' ? points.map((point, index) => ({
    id: point.id,
    x: ((index + 0.5) / points.length * 100) + '%',
    y: (1 - point.total / scale) * 100 + '%',
    label: point.total.toLocaleString(),
  })) : []
  const yieldLabel = selected?.total ? (selected.counts[0] * 100 / selected.total).toFixed(1) + '%' : '—'

  function showDetails(event, id) {
    const button = event.currentTarget
    const bar = button.querySelector('.production-studio-column').getBoundingClientRect()
    const plot = button.closest('.production-studio-layout').getBoundingClientRect()
    const left = bar.left - plot.left
    const right = plot.right - bar.right
    const space = Math.max(left, right) - 16
    const style = space < 164
      ? { bottom: '100%', left: '50%', transform: 'translateX(-50%)' }
      : { top: 8, width: Math.min(208, space),
          ...(right >= left ? { left: bar.right - plot.left + 12 } : { right: plot.right - bar.left + 12 }) }
    setChoice({ id, style })
  }

  return <article className="production-studio">
    <div className="production-studio-heading">
      <div><span>{bucket === 'day' ? 'DAILY PRODUCTION' : 'HOURLY PRODUCTION'}</span><h2>Production Results</h2></div>
      <div className="production-studio-toggle" role="group" aria-label="มุมมองกราฟ">
        <button type="button" aria-pressed={mode === 'volume'} onClick={() => setMode('volume')}>จำนวน</button>
        <button type="button" aria-pressed={mode === 'quality'} onClick={() => setMode('quality')}>สัดส่วน %</button>
      </div>
    </div>
    {points.length > 0 ? <div className="production-studio-layout">
      <div className="production-studio-plot">
        <div className="production-studio-axis" aria-hidden="true">{[1,.75,.5,.25,0].map(factor => <span key={factor}>{Math.round(scale * factor).toLocaleString()}{mode === 'quality' ? '%' : ''}</span>)}</div>
        <div className="production-studio-scroll" onScroll={() => setChoice(null)}>
          <div className="production-studio-bars" style={{ '--slots': points.length, '--slot-width': mode === 'volume' ? Math.max(48, scale.toLocaleString().length * 9 + 12) + 'px' : '38px' }}>
            {points.map(point => <button key={point.id} type="button" aria-pressed={selected?.id === point.id}
              aria-label={point.label + ' · ' + point.total.toLocaleString() + ' attempts'} onPointerEnter={event => {
                if (event.pointerType === 'mouse') showDetails(event, point.id)
              }}
              onPointerLeave={event => {
                if (event.pointerType === 'mouse') setChoice(null)
              }}
              onFocus={event => {
                if (event.currentTarget.matches(':focus-visible')) showDetails(event, point.id)
              }}
              onBlur={() => setChoice(null)}
              onKeyDown={event => {
                if (event.key === 'Escape') setChoice(null)
              }}
              onClick={event => {
                if (event.pointerType === 'mouse' || event.detail === 0) return
                if (selected?.id === point.id) setChoice(null)
                else showDetails(event, point.id)
              }}>
              <span className="production-studio-column" style={{ height: (mode === 'quality' ? (point.total ? 100 : 0) : point.total / scale * 100) + '%' }}>
                {point.counts.map((count, index) => count > 0 && <i key={types[index][0]} className={types[index][0]} style={{ flexGrow: count }}/>)}
              </span><small>{point.label}</small>
            </button>)}
            {totals.length > 0 && <svg className="production-studio-totals" aria-hidden="true">
              {totals.slice(1).map((point, index) => <line key={point.id}
                x1={totals[index].x} y1={totals[index].y} x2={point.x} y2={point.y}/>)}
              {totals.map(point => <g key={point.id}>
                <circle cx={point.x} cy={point.y} r="5"/>
                <text x={point.x} y={point.y} dy="-12" textAnchor="middle">{point.label}</text>
              </g>)}
            </svg>}
          </div>
        </div>
      </div>
      {selected && <aside className="production-studio-detail" style={choice.style} aria-live="polite">
        <span>{bucket === 'day' ? 'วันที่' : 'ช่วงเวลา'} &middot; {selected.label}</span>
        <strong>{selected.total.toLocaleString()}</strong>
        <small>ผลทดสอบทั้งหมด</small>
        <dl>{types.map(([key, label], index) => <div key={key}><dt><i className={key}/>{label}</dt><dd>{selected.counts[index].toLocaleString()}</dd></div>)}</dl>
        <div className="production-studio-yield"><span>Test Yield</span><b>{yieldLabel}</b></div>
      </aside>}
    </div> : <p className="production-studio-empty">ไม่พบผลทดสอบในช่วงที่เลือก</p>}
  </article>
}
