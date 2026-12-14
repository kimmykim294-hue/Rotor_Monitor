import { useEffect, useRef, useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'
import './ProductionResultsChart.operator.css'

export default function ProductionResultsChart({ data, bucket = 'hour', operatorPreview = false, machineId = '', processType, periodFrom, periodTo, showHighlights = !operatorPreview }) {
  const container = useRef(null)
  const [size, setSize] = useState({ width: 700, height: 360 })
  const [chartMode, setChartMode] = useState('count')
  const composition = showHighlights && chartMode === 'share'
  const [selectedLabel, setSelectedLabel] = useState('')
  const [operatorState, setOperatorState] = useState({ label: '', data: null, loading: false, error: '' })
  const [hover, setHover] = useState(null)
  const showHover = (event, point) => setHover({
    label: point.label, x: event.clientX, y: event.clientY, count: point.operatorCount,
  })
  const hideHover = () => setHover(null)
  useEffect(() => {
    if (!selectedLabel || !operatorPreview || !periodFrom || !periodTo) return
    const controller = new AbortController()
    const start = new Date(periodFrom)
    const local = new Date(start.getTime() + 7 * 3600000)
    let from
    if (bucket === 'hour') {
      from = new Date(Date.UTC(local.getUTCFullYear(), local.getUTCMonth(), local.getUTCDate(), Number(selectedLabel.slice(0, 2))) - 7 * 3600000)
    } else {
      const [day, month] = selectedLabel.split('/').map(Number)
      let year = local.getUTCFullYear()
      if (month < local.getUTCMonth() + 1) year++
      from = new Date(Date.UTC(year, month - 1, day) - 7 * 3600000)
    }
    const end = new Date(Math.min(from.getTime() + (bucket === 'hour' ? 3600000 : 86400000), new Date(periodTo).getTime()))
    rotorApi.machineOperatorHourly(machineId, { from: from.toISOString(), to: end.toISOString(), processType }, { signal: controller.signal })
      .then(data => { if (!controller.signal.aborted) setOperatorState({ label: selectedLabel, data, loading: false, error: '' }) })
      .catch(() => { if (!controller.signal.aborted) setOperatorState({ label: selectedLabel, data: null, loading: false, error: 'Unable to load operator data.' }) })
    return () => controller.abort()
  }, [selectedLabel, operatorPreview, machineId, processType, bucket, periodFrom, periodTo])
  const operatorData = operatorState.label === selectedLabel ? operatorState.data : null
  const operatorLoading = !!selectedLabel && (operatorState.label !== selectedLabel || operatorState.loading)
  const operatorError = operatorState.label === selectedLabel ? operatorState.error : ''
  const selectPoint = label => {
    if (label === selectedLabel) return
    setOperatorState({ label, data: null, loading: true, error: '' })
    setSelectedLabel(label)
  }
  useEffect(() => {
    const observer = new ResizeObserver(([entry]) => setSize({ width: Math.max(1, entry.contentRect.width), height: Math.max(1, entry.contentRect.height) }))
    observer.observe(container.current)
    return () => observer.disconnect()
  }, [])
  const items = Array.isArray(data) ? data : []
  const actualSeries = items.map(item => ({ operatorCount: item.operatorCount, pass: Number(item.pass ?? item.output) || 0, fail: Number(item.fail) || 0, testFail: Number(item.testFail ?? item.ng) || 0, label: bucket === 'day' ? `${String(item.day).padStart(2, '0')}/${String(item.month).padStart(2, '0')}` : `${String(item.hour ?? 0).padStart(2, '0')}:00` }))
  const series = actualSeries
  const { width, height } = size
  const left = 52, right = Math.max(left + 1, width - 20), top = 32, bottom = height - 38
  const max = Math.max(4, ...series.map(item => item.pass + item.fail + item.testFail))
  const scale = composition ? 100 : max <= 4 ? 4 : Math.ceil(max / 10) * 10
  const step = (right - left) / Math.max(series.length, 1)
  const barWidth = Math.min(showHighlights ? 82 : 38, step * .58)
  const highlightWidth = Math.min(96, step * .84)
  const y = value => bottom - value / scale * (bottom - top)
  const points = series.map((item, index) => ({ ...item, x: left + (index + .5) * step, total: item.pass + item.fail + item.testFail }))
  const peak = showHighlights ? points.reduce((best, point) => !best || point.total > best.total ? point : best, null) : null
  const plotY = (point, count) => y(composition ? (point.total ? count * 100 / point.total : 0) : count)
  const labelStep = Math.max(1, Math.ceil(70 / step))
  const selectable = operatorPreview
  const operatorBuckets = new Map()
  for (const item of operatorData?.items ?? []) {
    const label = bucket === 'day'
      ? new Intl.DateTimeFormat('en-GB', { day: '2-digit', month: '2-digit', timeZone: 'Asia/Bangkok' }).format(new Date(item.bucketStart))
      : new Intl.DateTimeFormat('en-GB', { hour: '2-digit', minute: '2-digit', hour12: false, timeZone: 'Asia/Bangkok' }).format(new Date(item.bucketStart))
    if (!operatorBuckets.has(label)) operatorBuckets.set(label, { operators: new Map() })
    const target = operatorBuckets.get(label).operators
    for (const operator of item.operators ?? []) {
      const current = target.get(operator.operatorId) ?? { id: operator.operatorId, output: 0, tested: 0, pass: 0 }
      current.output += Number(operator.totals.output || 0)
      current.tested += Number(operator.totals.totalTest || 0)
      current.pass += Number(operator.totals.passAttempts || 0)
      target.set(operator.operatorId, current)
    }
  }
  for (const value of operatorBuckets.values()) value.operators = [...value.operators.values()].map(operator => ({ ...operator, yield: operator.tested ? operator.pass * 100 / operator.tested : 0 })).sort((a, b) => b.output - a.output)
  const selected = points.find(point => point.label === selectedLabel)
  const selectedBucket = selected ? operatorBuckets.get(selected.label) : null
  const selectedOperators = selectedBucket?.operators ?? []
  const yieldPercent = value => value.total > 0 ? value.pass * 100 / value.total : 0
  return <article className={`panel chart-panel responsive-production ${selectable ? 'production-with-operators' : ''}`}>
    <div className="section-head"><div><h2>Production Results</h2><p>{bucket === 'day' ? 'Daily' : 'Hourly'} PASS, Material Fail and TEST FAIL attempts{selectable ? ` · select ${bucket === 'day' ? 'a day' : 'an hour'} to see operators` : ''}</p></div>{selectable && <span className="operator-mock-badge">{operatorLoading ? 'Loading operators' : operatorError ? 'Operator data unavailable' : 'Select a bar to explore'}</span>}</div>
    {showHighlights && <div className="overview-chart-tools">
      {peak?.total > 0 && <div className="overview-chart-peak"><span>ช่วงที่ทดสอบมากที่สุด</span><strong>{peak.label}</strong><span>{peak.total.toLocaleString()} ครั้ง</span></div>}
      <div className="overview-chart-switch" role="group" aria-label="รูปแบบกราฟ">{[['count','จำนวน'],['share','สัดส่วน %']].map(([mode,label]) => <button type="button" key={mode} aria-pressed={chartMode === mode} onClick={() => setChartMode(mode)}>{label}</button>)}</div>
    </div>}
    <div className="combo-legend"><span className="pass"><i/>PASS</span><span className="fail"><i/>Material Fail</span><span className="test-fail"><i/>TEST FAIL</span>{!composition && <span className="total"><i/>TOTAL RESULTS</span>}</div>
    <div className="production-plot" ref={container}><svg width={width} height={height} viewBox={`0 0 ${width} ${height}`} role="img" aria-label="Production results: pass, fail and total attempts">
      {[0, 1, 2, 3, 4].map(index => { const value = scale * index / 4; return <g key={index}><line x1={left} x2={right} y1={y(value)} y2={y(value)} stroke="#dfe8e3" strokeDasharray="4 5"/><text x={left - 10} y={y(value)} dominantBaseline="middle" textAnchor="end" fill="#60756a" fontSize="12">{value.toLocaleString()}{composition ? "%" : ""}</text></g> })}
      {points.map((point, index) => <g key={index} className={selectable && selected?.label === point.label ? 'production-point-selected' : undefined} onMouseEnter={selectable ? event => showHover(event, point) : undefined} onMouseLeave={selectable ? hideHover : undefined} onClick={selectable ? () => selectPoint(point.label) : undefined}>
        {selectable && selected?.label === point.label && <rect x={point.x - highlightWidth / 2} y={top - 12} width={highlightWidth} height={bottom - top + 20} rx="11" fill="#eaf5f1" stroke="#abd1c3"/>}
        {point.pass > 0 && <rect x={point.x - barWidth / 2} y={plotY(point, point.pass)} width={barWidth} height={bottom - plotY(point, point.pass)} rx="3" fill="#24815f">{!selectable && <title>{`${point.label} · PASS ${point.pass}`}</title>}</rect>}
        {point.fail > 0 && <rect x={point.x - barWidth / 2} y={plotY(point, point.pass + point.fail)} width={barWidth} height={plotY(point, point.pass) - plotY(point, point.pass + point.fail)} rx="3" fill="#d85b4f">{!selectable && <title>{`${point.label} · Material Fail ${point.fail}`}</title>}</rect>}
        {point.testFail > 0 && <rect x={point.x - barWidth / 2} y={plotY(point, point.total)} width={barWidth} height={plotY(point, point.pass + point.fail) - plotY(point, point.total)} rx="3" fill="#d28b23">{!selectable && <title>{`${point.label} · TEST FAIL ${point.testFail}`}</title>}</rect>}
      </g>)}
      {!composition && <polyline points={points.map(point => `${point.x},${y(point.total)}`).join(' ')} fill="none" stroke="#ee8b2d" strokeWidth="3"/>}
      {points.map((point, index) => <g key={index} className={selectable ? 'production-point-label' : undefined} onClick={selectable ? () => selectPoint(point.label) : undefined}>{!composition && <circle cx={point.x} cy={plotY(point, point.total)} r="5" fill="white" stroke="#ee8b2d" strokeWidth="3"/>}<>{selectable && <text x={point.x} y={Math.max(top - 2, plotY(point, point.total) - 28)} textAnchor="middle" fontSize="11" fontWeight="800" fill="#08765a">{yieldPercent(point).toFixed(1)}%</text>}{index % labelStep === 0 && <><text x={point.x} y={plotY(point, point.total) - 14} textAnchor="middle" fontSize="13" fontWeight="700" fill="#9a5a1d">{composition && point.total ? `${yieldPercent(point).toFixed(1)}% PASS` : point.total.toLocaleString()}</text><text x={point.x} y={height - 10} textAnchor="middle" fontSize="12" fill="#60756a">{point.label}</text></>}</></g>)}
      {!points.length && <text x={(left + right) / 2} y={height / 2} textAnchor="middle" fill="#60756a" fontSize="14">No production results yet</text>}
    </svg></div>
    {hover && <div className="production-hover-tooltip" style={{ left: hover.x, top: hover.y }} role="status"><span>{bucket === 'day' ? 'DAY' : 'HOUR'} · {hover.label}</span>{points.filter(point => point.label === hover.label).map(point => <div className="production-hover-results" key={point.label}><span>PASS <b>{point.pass}</b></span><span>Material Fail <b>{point.fail}</b></span><span>TEST FAIL <b>{point.testFail}</b></span><span>Total Test <b>{point.total}</b></span></div>)}<strong>{hover.count == null ? 'Operator count unavailable' : `${hover.count} ${hover.count === 1 ? 'operator' : 'operators'}`}</strong><small>Click for details</small></div>}
    {selectable && selected && <div className="production-operator-detail">
      <div className="production-hour-heading"><div className="production-selected-hour"><span>SELECTED {bucket === 'day' ? 'DAY' : 'HOUR'}</span><strong>{bucket === 'day' ? selected.label : `${selected.label}–${String((Number(selected.label.slice(0, 2)) + 1) % 24).padStart(2, '0')}:00`}</strong><small>{machineId || 'This machine'} · {selectedOperators.length} operator{selectedOperators.length === 1 ? '' : 's'}</small></div><div className="production-selected-yield"><strong>{yieldPercent(selected).toFixed(1)}%</strong><span>Test Yield</span></div></div>
      <div className="production-hour-metrics"><div className="total"><span>Total Test</span><strong>{selected.total}</strong><small>attempts</small></div><div className="pass"><span><i/>PASS</span><strong>{selected.pass}</strong><small>attempts</small></div><div className="fail"><span><i/>Material Fail</span><strong>{selected.fail}</strong><small>attempts</small></div><div className="test-fail"><span><i/>TEST FAIL</span><strong>{selected.testFail}</strong><small>attempts</small></div></div>
      <div className="production-operator-section"><div className="production-operator-heading"><div><span>OPERATOR CONTRIBUTION</span><strong>Who operated this machine</strong></div>{!operatorLoading && !operatorError && <small>{selectedOperators.length} operator{selectedOperators.length === 1 ? '' : 's'} in this {bucket === 'day' ? 'day' : 'hour'}</small>}</div>{selectedOperators.length ? <div className="production-operator-table"><div><span>OP ID</span><span>OUTPUT</span><span>TESTED</span><span>TEST YIELD</span></div>{selectedOperators.map(operator => <div key={operator.id}><strong><i/>{operator.id}</strong><span>{operator.output}</span><span>{operator.tested}</span><b>{Number(operator.yield).toFixed(1)}%</b></div>)}</div> : <div className="production-operator-empty">{operatorLoading ? 'Loading operators…' : operatorError || `No identified operator data for this ${bucket === 'day' ? 'day' : 'hour'}.`}</div>}</div>
    </div>}
  </article>
}
