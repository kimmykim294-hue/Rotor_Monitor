import WorkOrderLink from './WorkOrderLink.jsx'
import { useState } from 'react'
import './MachineOperatorPerformanceMock.css'
import './OperatorDetailMock.css'

const hours = [
  { hour: '08:00', pass: 43, material: 3, test: 2, operators: [{ id: '86651356', output: 27, tested: 29 }, { id: '77420114', output: 16, tested: 19 }] },
  { hour: '09:00', pass: 52, material: 2, test: 1, operators: [{ id: '86651356', output: 32, tested: 33 }, { id: '88210455', output: 20, tested: 22 }] },
  { hour: '10:00', pass: 48, material: 1, test: 2, operators: [{ id: '86651356', output: 48, tested: 51 }] },
  { hour: '11:00', pass: 37, material: 4, test: 1, operators: [{ id: '77420114', output: 21, tested: 24 }, { id: '65130228', output: 16, tested: 18 }] },
  { hour: '12:00', pass: 51, material: 2, test: 0, operators: [{ id: '77420114', output: 51, tested: 53 }] },
  { hour: '13:00', pass: 46, material: 3, test: 2, operators: [{ id: '88210455', output: 28, tested: 31 }, { id: '65130228', output: 18, tested: 20 }] },
  { hour: '14:00', pass: 39, material: 1, test: 1, operators: [{ id: '88210455', output: 39, tested: 41 }] },
]

const ranking = {
  day: [
    { id: '86651356', output: 742, tested: 758, machines: ['DS1', 'DS2'], cycle: 29.4 },
    { id: '77420114', output: 701, tested: 725, machines: ['DS3'], cycle: 30.1 },
    { id: '88210455', output: 654, tested: 670, machines: ['DS1', 'DS4'], cycle: 28.8 },
    { id: '65130228', output: 611, tested: 638, machines: ['DS2', 'DS3'], cycle: 31.2 },
  ],
  week: [
    { id: '77420114', output: 3842, tested: 3970, machines: ['DS1', 'DS3'], cycle: 29.8 },
    { id: '86651356', output: 3715, tested: 3841, machines: ['DS1', 'DS2'], cycle: 30.2 },
    { id: '65130228', output: 3490, tested: 3620, machines: ['DS2', 'DS3'], cycle: 30.7 },
    { id: '88210455', output: 3278, tested: 3415, machines: ['DS1', 'DS4'], cycle: 29.1 },
  ],
  month: [
    { id: '86651356', output: 14842, tested: 15322, machines: ['DS1', 'DS2', 'DS4'], cycle: 29.9 },
    { id: '77420114', output: 14101, tested: 14655, machines: ['DS1', 'DS3'], cycle: 30.4 },
    { id: '88210455', output: 13654, tested: 14190, machines: ['DS1', 'DS4'], cycle: 29.3 },
    { id: '65130228', output: 12911, tested: 13440, machines: ['DS2', 'DS3'], cycle: 31.0 },
  ],
}

const yieldOf = item => item.tested ? item.output * 100 / item.tested : 0

const workOrderMock = [
  { wo: '36226020303', model: '36204J9211', part: '3815890000', machine: 'DS1', output: 320, tested: 326, material: 4, testFail: 2, totalOutput: 1200, operators: 4 },
  { wo: '36226017896', model: 'AFB0512HHD-DE06', part: '3816968500M', machine: 'DS2', output: 242, tested: 250, material: 5, testFail: 3, totalOutput: 810, operators: 3 },
  { wo: '36226016420', model: 'AFB0612HHB', part: '3816912400', machine: 'DS4', output: 180, tested: 182, material: 1, testFail: 1, totalOutput: 520, operators: 2 },
]

function OperatorDetailModal({ operator, onClose }) {
  const [expandedWo, setExpandedWo] = useState(workOrderMock[0].wo)
  const operatorIds = ['86651356', '77420114', '88210455', '65130228']
  const workOrders = workOrderMock.map((item, index) => ({ ...item, output: Math.max(24, item.output - index * 9), tested: Math.max(28, item.tested - index * 8) }))
  return <div className="op-detail-backdrop" role="presentation" onMouseDown={event => event.target === event.currentTarget && onClose()}><section className="op-detail-modal" role="dialog" aria-modal="true" aria-labelledby="op-detail-title">
    <header><div className="op-profile"><span className="op-profile-avatar">OP</span><div><small>OPERATOR PERFORMANCE</small><h2 id="op-detail-title">{operator.id}</h2><p>Combined production contribution across all machines</p></div></div><div className="op-modal-actions"><span>DAILY · UI MOCK</span><button type="button" onClick={onClose} aria-label="Close operator details">×</button></div></header>
    <div className="op-detail-summary"><div className="is-primary"><span>PASS Output</span><strong>{operator.output.toLocaleString()} <em>pcs</em></strong><small>Accepted production output</small></div><div><span>Total Test</span><strong>{operator.tested.toLocaleString()}</strong><small>All test attempts</small></div><div><span>Test Yield</span><strong>{yieldOf(operator).toFixed(1)}%</strong><small>PASS ÷ Total Test</small></div><div><span>Work Orders</span><strong>{workOrders.length}</strong><small>WO contributed to</small></div></div>
    <div className="op-detail-section-head"><div><small>WORK ORDER CONTRIBUTION</small><h3>Where this operator produced</h3></div><span><i/> Select a work order to see the production team</span></div>
    <div className="op-wo-list">{workOrders.map((item, index) => { const expanded = expandedWo === item.wo; const share = item.totalOutput ? item.output * 100 / item.totalOutput : 0; const peers = operatorIds.slice(0, item.operators).map((id, peerIndex) => ({ id: peerIndex === index % item.operators ? operator.id : id === operator.id ? '90542117' : id, output: peerIndex === index % item.operators ? item.output : Math.max(90, Math.round((item.totalOutput - item.output) / Math.max(1, item.operators - 1) + (peerIndex - 1) * 18)) })); return <article className={`op-wo-card ${expanded ? 'is-expanded' : ''}`} key={item.wo}>
      <button type="button" className="op-wo-toggle" aria-expanded={expanded} onClick={() => setExpandedWo(expanded ? '' : item.wo)}><span className="op-wo-main"><small>WORK ORDER</small><strong><WorkOrderLink value={item.wo}/></strong><em>{item.model} · Part {item.part}</em></span><span className="op-wo-machine"><small>MACHINE</small><strong>{item.machine}</strong></span><span className="op-wo-output"><small>MY PASS</small><strong>{item.output}</strong><em>{share.toFixed(1)}% contribution</em></span><span className="op-wo-yield"><small>YIELD</small><strong>{yieldOf(item).toFixed(1)}%</strong><em>{item.tested} tested</em></span><span className="op-wo-people"><small>TEAM</small><strong>{item.operators}</strong><em>operators</em></span><i aria-hidden="true"/></button>
      <div className="op-wo-progress"><span style={{ width: `${Math.min(100, share)}%` }}/></div>
      {expanded && <div className="op-wo-expanded"><div className="op-wo-result-cards"><div><span>PASS</span><strong>{item.output}</strong></div><div><span>Material Fail</span><strong>{item.material}</strong></div><div><span>TEST FAIL</span><strong>{item.testFail}</strong></div></div><div className="op-wo-team"><div className="op-wo-team-head"><strong>Operators in this WO</strong><span>{item.totalOutput.toLocaleString()} total PASS</span></div>{peers.map(peer => <div className={peer.id === operator.id ? 'is-current' : ''} key={peer.id}><span><i/>{peer.id === operator.id ? `OP ${peer.id} · Selected` : `OP ${peer.id}`}</span><strong>{peer.output.toLocaleString()} <small>PASS</small></strong><em>{(peer.output * 100 / item.totalOutput).toFixed(1)}%</em></div>)}</div></div>}
    </article> })}</div>
  </section></div>
}

export function OperatorRankingMock({ dashboard = false }) {
  const [period, setPeriod] = useState('day')
  const [selectedOperator, setSelectedOperator] = useState(null)
  const ranked = ranking[period]
  return <section className={`mop-card mop-ranking ${dashboard ? 'mop-ranking-dashboard' : ''}`}>
    <div className="mop-card-head"><div><small>OPERATOR LEADERBOARD</small><h3>Highest production output</h3><p>Ranking across all machines with machine contribution shown for traceability.</p></div><strong className="mop-sample-label">UI MOCK · SAMPLE DATA</strong></div>
    <div className="mop-ranking-controls"><div className="mop-period" role="group" aria-label="Ranking period">{[['day', 'Daily'], ['week', 'Weekly'], ['month', 'Monthly']].map(([value, label]) => <button key={value} aria-pressed={period === value} onClick={() => setPeriod(value)}>{label}</button>)}</div></div>
    <div className="mop-rank-list">{ranked.map((operator, index) => <article className={`mop-rank-row rank-${index + 1}`} key={operator.id}><button type="button" className="mop-rank-open" onClick={() => setSelectedOperator(operator)} aria-label={`View production details for operator ${operator.id}`}/><div className="mop-rank-identity"><span className="mop-place">{index + 1}</span><div className="mop-rank-person"><small>{index === 0 ? 'TOP OPERATOR' : `RANK ${index + 1}`}</small><strong>OP {operator.id}</strong></div></div><div className="mop-rank-numbers"><div className="mop-rank-output"><strong>{operator.output.toLocaleString()}</strong><small>PASS OUTPUT</small></div><div className="mop-rank-yield"><strong>{yieldOf(operator).toFixed(1)}%</strong><small>YIELD</small></div></div><div className="mop-machine-chips"><small>Machines</small>{operator.machines.map(machine => <span key={machine}>{machine}</span>)}</div></article>)}</div>
    <div className="mop-ranking-note"><i>i</i><p><strong>Ranked by accepted PASS output</strong><span>Combined across every machine in the selected period.</span></p></div>
    {selectedOperator && <OperatorDetailModal operator={selectedOperator} onClose={() => setSelectedOperator(null)}/>} 
  </section>
}

export default function MachineOperatorPerformanceMock({ machineId }) {
  const [selectedHour, setSelectedHour] = useState(hours[1])
  const max = Math.max(...hours.map(item => item.pass + item.material + item.test))

  return <section className="mop-mock" aria-label="Machine hourly yield and operator preview">
    <header className="mop-head"><div><span>PERFORMANCE PREVIEW</span><h2>Hourly yield &amp; operator contribution</h2><p>See who operated this machine and how each hour performed.</p></div><strong>UI MOCK · SAMPLE DATA</strong></header>
    <div className="mop-layout">
      <article className="mop-card mop-hourly">
        <div className="mop-card-head"><div><small>{machineId} · TODAY</small><h3>Hourly production yield</h3></div><div className="mop-legend"><span className="pass"><i/>PASS</span><span className="material"><i/>Material Fail</span><span className="test"><i/>Test Fail</span></div></div>
        <div className="mop-chart" style={{ '--columns': hours.length }}>{hours.map(item => {
          const total = item.pass + item.material + item.test
          const rate = total ? item.pass * 100 / total : 0
          return <button type="button" className={selectedHour.hour === item.hour ? 'selected' : ''} key={item.hour} onClick={() => setSelectedHour(item)} aria-label={`${item.hour}, ${rate.toFixed(1)} percent yield`}><span className="mop-rate">{rate.toFixed(1)}%</span><span className="mop-stack" style={{ height: `${Math.max(20, total / max * 150)}px` }}><i className="test" style={{ flex: item.test }}/><i className="material" style={{ flex: item.material }}/><i className="pass" style={{ flex: item.pass }}/></span><b>{total}</b><time>{item.hour}</time><em>{item.operators.length} OP{item.operators.length > 1 ? 's' : ''}</em></button>
        })}</div>
        <div className="mop-hour-detail"><div className="mop-hour-summary"><div><small>SELECTED HOUR</small><h4>{selectedHour.hour}–{String(Number(selectedHour.hour.slice(0, 2)) + 1).padStart(2, '0')}:00</h4><span>{machineId} · {selectedHour.operators.length} operators</span></div><strong>{yieldOf({ output: selectedHour.pass, tested: selectedHour.pass + selectedHour.material + selectedHour.test }).toFixed(1)}%<small>Test Yield</small></strong></div><div className="mop-operator-list"><div className="mop-list-head"><span>OP ID</span><span>OUTPUT</span><span>TESTED</span><span>YIELD</span></div>{selectedHour.operators.map(operator => <div className="mop-list-row" key={operator.id}><strong><i/>{operator.id}</strong><span>{operator.output}</span><span>{operator.tested}</span><b>{yieldOf(operator).toFixed(1)}%</b></div>)}</div></div>
      </article>
    </div>
  </section>
}
