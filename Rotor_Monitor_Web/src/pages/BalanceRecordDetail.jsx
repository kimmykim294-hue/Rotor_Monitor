import { Icon, PageTitle } from '../components/Dashboard.jsx'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'

const Metric = ({ label, value, unit }) => <article className="balance-metric">
  <span>{label}</span>
  <strong>{value ?? '—'} <small>{unit || ''}</small></strong>
  <p>{value == null ? 'No value supplied' : 'Machine result value'}</p>
</article>

const measurementGroups = [
  ['Balance Planes', [
    ['P1 Mass', 'P1_mass', ''], ['P1 Phase', 'P1_Phase', 'deg'],
    ['P2 Mass', 'P2_mass', ''], ['P2 Phase', 'P2_Phase', 'deg'],
    ['ST Mass', 'ST_mass', ''], ['ST Phase', 'ST_Phase', 'deg'],
  ]],
  ['Vibration', [
    ['Vibration 1', 'Vib1', ''], ['Vibration P1', 'Vib_p1', ''],
    ['Vibration 2', 'Vib2', ''], ['Vibration P2', 'Vib_p2', ''],
  ]],
  ['Speed Range', [
    ['RPM Reference', 'RPM_Ref', 'RPM'], ['RPM Maximum', 'RPM_Max', 'RPM'],
    ['RPM Minimum', 'RPM_Min', 'RPM'],
  ]],
]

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
  return <>
    <PageTitle system={system} title={title} sub="Machine measurement data for one production serial" back={goBack}/>
    {record.disposition !== 'PRODUCTION' && <div className="record-rejection-note" role="status"><Icon name="bell" size={17}/><span>{record.disposition === 'ARCHIVED_LATE' ? 'Late result for an archived WO' : 'Operational rejection'}: this event is retained as evidence and excluded from production totals and latest-serial output.</span></div>}
    <section className="record-identity"><div><span className={'output ' + resultClass}><Icon name={record.balanceResult.result === 'PASS' ? 'check' : 'clock'} size={14}/>{resultLabel}</span><h2>{record.production.serialNumber}</h2><p>Serial Number · Attempt {record.production.attemptNo}</p></div>{[['M/C ID', record.machine.machineId], ['Operator ID', record.machine.operatorId || '—'], ['Work Order', record.production.workOrder], ['Program', record.program.subProgram || '—'], ['Shift', record.production.shift], ['Production Date', formatDateTime(record.resultAt)], ['Part No.', record.production.partNo?.trim() || '—'], ['Part Name', record.production.partName?.trim() || '—'], ['GROUP / STATION / LINE', [record.machine.groupName, record.machine.stationName, record.machine.lineName].map(value => value || '—').join(' · ')]].map(([label, value]) => <dl className={label==='GROUP / STATION / LINE'?'record-location':label==='Part Name'?'record-part-name':undefined} key={label}><dt>{label}</dt><dd>{value}</dd></dl>)}</section>

    {isBalance&&<><div className="balance-section-title"><div><span>01</span><h2>Balance Measurement</h2></div><p>Values received directly from the balancing machine</p></div>
    <section className="measurement-groups">{measurementGroups.map(([group, fields]) => <div className="measurement-group" key={group}><h3>{group}</h3><div className="balance-metrics">{fields.map(([label, key, unit]) => <Metric key={key} label={label} value={measurement[key]} unit={unit}/>)}</div></div>)}</section></>}

    <div className="balance-section-title"><div><span>02</span><h2>Cycle & Machine Parameters</h2></div><p>Operating values captured during this production cycle</p></div>
    <section className="balance-parameters"><Metric label="Cycle Time" value={record.balanceResult.cycleTimeSeconds} unit="sec"/><Metric label="Program Version" value={record.program.subProgramVersion}/></section>
    {isNonPass && <section className="failure-details" aria-label="Non-pass details">
      <article><span>Failure Code</span><strong>{failure.code || 'No code supplied'}</strong></article>
      <article><span>Failed Step</span><strong>{failure.failedStep || 'No failed step supplied'}</strong></article>
      <article className="failure-message"><span>Failure Message</span><strong>{failure.message || 'No failure message supplied'}</strong></article>
    </section>}

  </>
}

export default BalanceRecordDetail
