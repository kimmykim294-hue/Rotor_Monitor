import { useEffect, useRef, useState } from 'react'

export default function ProductionResultsChart({ data, bucket = 'hour' }) {
  const container = useRef(null)
  const [size, setSize] = useState({ width: 700, height: 360 })
  useEffect(() => {
    const observer = new ResizeObserver(([entry]) => {
      setSize({ width: Math.max(1, entry.contentRect.width), height: Math.max(1, entry.contentRect.height) })
    })
    observer.observe(container.current)
    return () => observer.disconnect()
  }, [])
  const items = Array.isArray(data) ? data : []
  const series = items.map(item => ({
    pass: Number(item.pass ?? item.output) || 0,
    fail: Number(item.fail) || 0,
    testFail: Number(item.testFail ?? item.ng) || 0,
    label: bucket === 'day' ? `${String(item.day).padStart(2, '0')}/${String(item.month).padStart(2, '0')}` : `${String(item.hour ?? 0).padStart(2, '0')}:00`,
  }))
  const { width, height } = size
  const left = 52, right = Math.max(left + 1, width - 20), top = 32, bottom = height - 38
  const max = Math.max(4, ...series.map(item => item.pass + item.fail + item.testFail))
  const scale = max <= 4 ? 4 : Math.ceil(max / 10) * 10
  const step = (right - left) / Math.max(series.length, 1)
  const barWidth = Math.min(38, step * .46)
  const y = value => bottom - value / scale * (bottom - top)
  const points = series.map((item, index) => ({
    ...item, x: left + (index + .5) * step, total: item.pass + item.fail + item.testFail,
  }))
  const labelStep = Math.max(1, Math.ceil(70 / step))
  return <article className="panel chart-panel responsive-production">
    <div className="section-head"><div><h2>Production Results</h2><p>{bucket === 'day' ? 'Daily' : 'Hourly'} PASS, Material Fail and TEST FAIL attempts</p></div></div>
    <div className="combo-legend"><span className="pass"><i/>PASS</span><span className="fail"><i/>Material Fail</span><span className="test-fail"><i/>TEST FAIL</span><span className="total"><i/>TOTAL RESULTS</span></div>
    <div className="production-plot" ref={container}>
      <svg width={width} height={height} viewBox={`0 0 ${width} ${height}`} role="img" aria-label="Production results: pass, fail and total attempts">
        {[0, 1, 2, 3, 4].map(index => { const value = scale * index / 4; return <g key={index}><line x1={left} x2={right} y1={y(value)} y2={y(value)} stroke="#dfe8e3" strokeDasharray="4 5"/><text x={left - 10} y={y(value)} dominantBaseline="middle" textAnchor="end" fill="#60756a" fontSize="12">{value.toLocaleString()}</text></g> })}
        {points.map((point, index) => <g key={index}>
          {point.pass > 0 && <rect x={point.x - barWidth / 2} y={y(point.pass)} width={barWidth} height={bottom - y(point.pass)} rx="3" fill="#24815f"><title>{`${point.label} · PASS ${point.pass}`}</title></rect>}
          {point.fail > 0 && <rect x={point.x - barWidth / 2} y={y(point.pass + point.fail)} width={barWidth} height={y(point.pass) - y(point.pass + point.fail)} rx="3" fill="#d85b4f"><title>{`${point.label} · Material Fail ${point.fail}`}</title></rect>}
          {point.testFail > 0 && <rect x={point.x - barWidth / 2} y={y(point.total)} width={barWidth} height={y(point.pass + point.fail) - y(point.total)} rx="3" fill="#d28b23"><title>{`${point.label} · TEST FAIL ${point.testFail}`}</title></rect>}
        </g>)}
        <polyline points={points.map(point => `${point.x},${y(point.total)}`).join(' ')} fill="none" stroke="#ee8b2d" strokeWidth="3"/>
        {points.map((point, index) => <g key={index}><circle cx={point.x} cy={y(point.total)} r="5" fill="white" stroke="#ee8b2d" strokeWidth="3"><title>{`${point.label} · TOTAL ${point.total}`}</title></circle>{index % labelStep === 0 && <><text x={point.x} y={y(point.total) - 14} textAnchor="middle" fontSize="13" fontWeight="700" fill="#9a5a1d">{point.total}</text><text x={point.x} y={height - 10} textAnchor="middle" fontSize="12" fill="#60756a">{point.label}</text></>}</g>)}
        {!points.length && <text x={(left + right) / 2} y={height / 2} textAnchor="middle" fill="#60756a" fontSize="14">No production results yet</text>}
      </svg>
    </div>
  </article>
}
