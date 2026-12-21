import WorkOrderLink from '../components/WorkOrderLink.jsx'
import { Icon, PageTitle } from '../components/Dashboard.jsx'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'

const Metric = ({ label, value, unit }) => <article className="balance-metric">
  <span>{label}</span>
  <strong>{value ?? '—'} <small>{unit || ''}</small></strong>
  <p>{value == null ? 'No value supplied' : 'Machine result value'}</p>
</article>

const measurementGroups = [
  ['Weight & Balancing Angle', [['Workpiece Weight (Cavity)', 'Gav', ''], ['Balancing Angle (Ang)', 'Ang', '\u00b0']]],
  ['Speed Range', [
    ['RPM Reference', 'RPM_Ref', 'RPM'], ['RPM Maximum', 'RPM_Max', 'RPM'],
    ['RPM Minimum', 'RPM_Min', 'RPM'],
  ]],
]

const planeDefinitions = [
  ['P1', 'Plane 1', 'P1_mass', 'P1_Phase'],
  ['P2', 'Plane 2', 'P2_mass', 'P2_Phase'],
  ['ST', 'Static', 'ST_mass', 'ST_Phase'],
]

const numberText = value => value == null || value === '' ? '—' : Number(value).toLocaleString(undefined, { maximumFractionDigits: 3 })

function BalancePlane({ code, label, mass, phase, maximum }) {
  const numericMass = Number(mass)
  const numericPhase = Number(phase)
  const valid = Number.isFinite(numericMass) && Number.isFinite(numericPhase)
  const normalizedPhase = valid ? ((numericPhase % 360) + 360) % 360 : 0
  const radius = valid && maximum > 0 ? 18 + (numericMass / maximum) * 48 : 0
  const radians = normalizedPhase * Math.PI / 180
  const x = 90 + radius * Math.cos(radians)
  const y = 90 - radius * Math.sin(radians)
  return <article className="balance-plane-card">
    <header><div><span>{code}</span><h3>{label}</h3></div><small>{valid ? `${numberText(numericMass)} @ ${numberText(normalizedPhase)}°` : 'No measurement'}</small></header>
    <div className="balance-plane-body">
      <svg className="balance-polar-chart" viewBox="0 0 180 180" role="img" aria-label={`${label}: mass ${numberText(mass)}, phase ${numberText(phase)} degrees`}>
        {[24, 48, 72].map(ring => <circle key={ring} cx="90" cy="90" r={ring} className="polar-ring"/>)}
        <line x1="18" y1="90" x2="162" y2="90" className="polar-axis"/><line x1="90" y1="18" x2="90" y2="162" className="polar-axis"/>
        <line x1="39" y1="39" x2="141" y2="141" className="polar-axis diagonal"/><line x1="141" y1="39" x2="39" y2="141" className="polar-axis diagonal"/>
        <text x="166" y="94">0°</text><text x="90" y="13" textAnchor="middle">90°</text><text x="14" y="94" textAnchor="end">180°</text><text x="90" y="176" textAnchor="middle">270°</text>
        {valid && <><line x1="90" y1="90" x2={x} y2={y} className="polar-vector"/><circle cx={x} cy={y} r="7" className="polar-point"/><circle cx={x} cy={y} r="11" className="polar-point-halo"/></>}
        <circle cx="90" cy="90" r="3" className="polar-origin"/>
      </svg>
      <dl className="balance-plane-values"><div><dt>Mass</dt><dd>{numberText(mass)}<small> mass</small></dd></div><div><dt>Phase</dt><dd>{numberText(phase)}<small> deg</small></dd></div></dl>
    </div>
  </article>
}

function BalanceRecordDetail({ eventId, system, goBack }) {
  const resource = useApiResource(options => rotorApi.result(eventId, options), [eventId])
  const isBalance=(resource.data?.processType||system.processType)==='ACTIVE_BALANCE'
  const title=isBalance?'Balance Result Detail':'Insert Result Detail'
  if (resource.loading) return <><PageTitle system={system} title={title} sub="Loading machine measurement" back={goBack}/><div className="api-loading">Loading production result...</div></>
  if (resource.error || !resource.data) return <><PageTitle system={system} title={title} sub="Machine measurement data" back={goBack}/><div className="wo-empty"><h2>Result not found</h2><p>{resource.error || eventId}</p></div></>

  const record = resource.data
  const measurement = record.balanceResult.measurements || {}
  const failure = record.balanceResult.failure || {}
  const isNonPass = record.balanceResult.result !== 'PASS'
  const resultLabel = record.balanceResult.result === 'NG' ? 'TEST FAIL' : record.balanceResult.result
  const resultClass = record.balanceResult.result === 'NG' ? 'test-fail' : record.balanceResult.result.toLowerCase()
  const planes = planeDefinitions.map(([code, label, massKey, phaseKey]) => ({ code, label, mass: measurement[massKey], phase: measurement[phaseKey] }))
  const maximumMass = Math.max(1, ...planes.map(plane => Number(plane.mass)).filter(Number.isFinite))
  return <>
    <PageTitle system={system} title={title} sub="Machine measurement data for one production serial" back={goBack}/>
    {record.disposition !== 'PRODUCTION' && <div className="record-rejection-note" role="status"><Icon name="bell" size={17}/><span>{record.disposition === 'ARCHIVED_LATE' ? 'Late result for an archived WO' : 'Operational rejection'}: this event is retained as evidence and excluded from production totals and latest-serial output.</span></div>}
    <section className="record-summary-strip">{[
      ['SN', record.production.serialNumber, <span className={'output ' + resultClass}><Icon name={record.balanceResult.result === 'PASS' ? 'check' : 'clock'} size={12}/>{resultLabel}</span>],
      ['WO', <WorkOrderLink value={record.production.workOrder}/>], ['Model', record.production.model || '—'],
      ['Group / Station / Line', [record.machine.groupName, record.machine.stationName, record.machine.lineName].filter(value => value?.trim()).join(' · ') || '—'],
      ['Part No.', record.production.partNo?.trim() || '—'], ['Part Name', record.production.partName?.trim() || '—'],
      ['Production Date', formatDateTime(record.resultAt)], ['Operator ID', record.machine.operatorId || '—'],
      ['Shift', record.production.shift], ['MAC Address', record.machine.macAddress ?? record.machine.machineId],
    ].map(([label, value, badge]) => <dl key={label} className={label === 'Part Name' ? 'summary-part-name' : label === 'Group / Station / Line' ? 'summary-location' : undefined}><dt>{label}{badge}</dt><dd>{value}</dd>{label === 'SN' && <small>Attempt {record.production.attemptNo}</small>}</dl>)}</section>

    <div className="balance-section-title balance-section-featured"><div><span>01</span><h2>Balance Planes</h2></div><p>Mass and phase plotted by angular position · shared mass scale {numberText(maximumMass)}</p></div>
    <section className="balance-plane-grid">{planes.map(plane => <BalancePlane key={plane.code} {...plane} maximum={maximumMass}/>)}</section>
    <div className="balance-section-title balance-secondary-title"><div><span>02</span><h2>Measurements</h2></div></div>
    <section className="measurement-groups" aria-label="Measurements">
      {measurementGroups.map(([group, fields]) => (
        <div className="measurement-group" key={group}>
          <h3>{group}</h3>
          <dl>
            {fields.map(([label, key, unit]) => (
              <div key={key}>
                <dt>{label}</dt>
                <dd>{measurement[key] == null
                  ? <span className="measurement-missing">No data</span>
                  : <>{measurement[key]}{unit && <small>{unit}</small>}</>}
                </dd>
              </div>
            ))}
          </dl>
        </div>
      ))}
    </section>

    <div className="balance-section-title"><div><span>03</span><h2>Cycle & Machine Parameters</h2></div><p>Operating values captured during this production cycle</p></div>
    <section className="balance-parameters"><Metric label="Cycle Time" value={record.balanceResult.cycleTimeSeconds} unit="sec"/></section>
    {isNonPass && <section className="failure-details" aria-label="Non-pass details">
      <article><span>Failure Code</span><strong>{failure.code || 'No code supplied'}</strong></article>
      <article><span>Failed Step</span><strong>{failure.failedStep || 'No failed step supplied'}</strong></article>
      <article className="failure-message"><span>Failure Message</span><strong>{failure.message || 'No failure message supplied'}</strong></article>
    </section>}

  </>
}

export default BalanceRecordDetail
