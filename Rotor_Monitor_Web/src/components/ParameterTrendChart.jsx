import { useEffect, useRef, useState } from 'react'

const formatValue = value => Number(value || 0).toLocaleString(undefined, { maximumFractionDigits: 3 })

export default function ParameterTrendChart({ data, label, bucket, loading, error }) {
  const chartRef = useRef(null)
  const [width, setWidth] = useState(700)
  const [height, setHeight] = useState(360)
  useEffect(() => {
    const element = chartRef.current
    if (!element) return
    const observer = new ResizeObserver(([entry]) => {
      setWidth(Math.max(1, entry.contentRect.width))
      setHeight(Math.max(1, entry.contentRect.height))
    })
    observer.observe(element)
    return () => observer.disconnect()
  }, [])
  const left = Math.min(76, width * .25)
  const right = Math.max(left, width - 40)
  const top = 36
  const bottom = height - 40
  const items = data?.items || []
  const circular = data?.circular === true
  const display = value => formatValue(value) + (circular ? '\u00b0' : '')
  const values = items.flatMap(item => [Number(item.minimum), Number(item.maximum)]).filter(Number.isFinite)
  let minimum = values.length ? Math.min(...values) : 0
  let maximum = values.length ? Math.max(...values) : 1
  const padding = minimum === maximum ? Math.max(Math.abs(minimum) * .1, 1) : (maximum - minimum) * .12
  minimum = circular ? 0 : minimum - padding
  maximum = circular ? 360 : maximum + padding
  const range = maximum - minimum || 1
  const points = items.map((item, index) => ({
    ...item,
    x: items.length === 1 ? (left + right) / 2 : left + index * (right - left) / (items.length - 1),
    y: bottom - (Number(item.average) - minimum) / range * (bottom - top),
    label: bucket === 'day'
      ? `${String(item.day).padStart(2, '0')}/${String(item.month).padStart(2, '0')}`
      : `${String(item.hour).padStart(2, '0')}:00`,
  }))
  const line = points.map((point, index) => {
    if (point.average == null) return ''
    const previous = points[index - 1]?.average
    const gap = previous == null || (circular && Math.abs(point.average - previous) > 180)
    return (gap ? 'M' : 'L') + point.x + ',' + point.y
  }).join(' ')
  const valueLabelStep = Math.ceil(points.length / Math.max(2, Math.floor((right - left) / 90)))
  const ticks = [maximum, maximum - range * .25, maximum - range * .5, maximum - range * .75, minimum]

  return <article className="panel chart-panel parameter-trend">
    <div className="section-head"><div><h2>{label} Trend</h2><p>{bucket === 'day' ? 'Daily' : 'Hourly'} {circular ? 'circular mean (\u00b0)' : 'measurement average'}</p></div><span className="parameter-unit">AVG / MIN / MAX</span></div>
    {circular && points.some(point => point.average == null) &&
      <small>No mean direction for {points.filter(point => point.average == null).map(point => point.label).join(', ')}</small>}
    <div ref={chartRef} className="parameter-plot-container">
    {error ? <div className="api-inline-error">{error}</div> : loading ? <div className="api-loading">Loading parameter trend...</div> : points.length === 0 ? <div className="parameter-empty">No measurement values in this period</div> : <div className="parameter-chart responsive-parameter-chart">
      <svg viewBox={`0 0 ${width} ${height}`} width={width} height={height} role="img" aria-label={`${label} trend`}>
        {ticks.map((tick, index) => {
          const y = top + index * (bottom - top) / 4
          return <g key={index}><line x1={left} x2={right} y1={y} y2={y} stroke="#dfe8e3" strokeDasharray="4 5"/><text x={left - 10} y={y} dominantBaseline="middle" textAnchor="end" fontSize="12" fill="#60756a">{display(tick)}</text></g>
        })}
        <path d={line} fill="none" stroke="#16765a" strokeWidth="3" vectorEffect="non-scaling-stroke"/>
        {points.map((point, index) => point.average != null && <g key={`${point.x}-${point.label}`}>
          <circle cx={point.x} cy={point.y} r="5" fill="#fff" stroke="#16765a" strokeWidth="3" vectorEffect="non-scaling-stroke"/>
          <circle className="parameter-hit" cx={point.x} cy={point.y} r="14" fill="transparent"><title>{`${point.label} · Average ${display(point.average)} · Min ${display(point.minimum)} · Max ${display(point.maximum)} · ${point.samples} samples`}</title></circle>
          {index % valueLabelStep === 0 && <text x={point.x} y={point.y - 14} textAnchor="middle" fill="#174f3d" fontSize="12" fontWeight="700">{display(point.average)}</text>}
        </g>)}
        {points.map((point, index) => (index % Math.ceil(points.length / Math.max(2, Math.floor((right - left) / 70))) === 0) && <text key={`${point.label}-${index}`} x={point.x} y={height - 12} textAnchor="middle" fontSize="12" fill="#60756a">{point.label}</text>)}
      </svg>
    </div>}
    </div>
  </article>
}
