import { useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import './RankingHistory.css'

const months = 'มกราคม กุมภาพันธ์ มีนาคม เมษายน พฤษภาคม มิถุนายน กรกฎาคม สิงหาคม กันยายน ตุลาคม พฤศจิกายน ธันวาคม'.split(' ')
const ranks = [1, 2, 3, 4]

function Places({ items }) {
  return ranks.map(rank => {
    const item = items.find(x => x.rank === rank)
    return <td key={rank}>{item ? <><strong>OP {item.operatorId}</strong>
      <small>{item.output.toLocaleString()} PASS</small></> : '—'}</td>
  })
}

function CurrentMonth({ data }) {
  const { processType, from, to } = data
  const live = useApiResource(options => rotorApi.operatorLeaderboard({ processType, from, to, limit: 4 }, options),
    [processType, from, to])
  if (!live.data) return <td colSpan={4}>{live.loading ? 'กำลังโหลด…' : 'โหลดข้อมูลไม่ได้'}</td>
  return <Places items={live.data.items.map(x => ({ ...x, output: x.totals.output }))}/>
}

function Annual({ entries }) {
  const totals = new Map()
  for (const { operatorId, rank } of entries) {
    if (!totals.has(operatorId)) totals.set(operatorId, { operatorId, counts: [0,0,0,0], months: 0 })
    const row = totals.get(operatorId)
    row.counts[rank-1]++
    row.months++
  }
  if (!totals.size) return <tr><td colSpan={6}>ยังไม่มีผลที่ยืนยันแล้วในปีนี้</td></tr>
  return [...totals.values()].sort((a,b) => b.months - a.months || a.operatorId.localeCompare(b.operatorId))
    .map(row => <tr key={row.operatorId}><th>OP {row.operatorId}</th>
      {row.counts.map((value,i) => <td key={i}>{value}</td>)}
      <td><meter max="12" value={row.months}/> <b>{row.months} เดือน</b></td></tr>)
}

export default function RankingHistory({ processType }) {
  const [today] = useState(() => Number(new Intl.DateTimeFormat('en-US', { year:'numeric', timeZone:'Asia/Bangkok' }).format(new Date())))
  const [year, setYear] = useState(today)
  const [annual, setAnnual] = useState(false)
  const { data, loading, reload } = useApiResource(options => rotorApi.rankingHistory({ processType, year }, options), [processType, year])
  const completed = new Set(data?.entries.map(x => x.month)).size
  const [showAll, setShowAll] = useState(false)
  const rows = months.map((label,i) => {
    const month = i + 1
    const date = year+'-'+String(month).padStart(2,'0')+'-01'
    const items = data?.entries.filter(x => x.month === month) ?? []
    const status = date === data?.current ? 'live' : items.length ? 'confirmed'
      : date > data?.current ? 'future' : data?.pending.includes(month) ? 'pending' : 'empty'
    return {label,items,status}
  }).reverse()
  const active = rows.filter(row => row.status !== 'future' && row.status !== 'empty')
  const visible = showAll ? rows : active
  const labels = {live:'กำลังแข่งขัน',confirmed:'ยืนยันแล้ว',pending:'รอตรวจสอบ',future:'ยังไม่ถึงเดือนนี้',empty:'ไม่มีผลย้อนหลัง'}
  return <div className="rank-history" lang="th">
    <div className="rh-banner">
      <svg width="42" height="42" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
        <path d="M6 3h12v5a6 6 0 0 1-12 0zM6 5H2q0 6 5 6m11-6h4q0 6-5 6M12 14v4m-4 3h8l-1-3H9z"/>
        <path d="m12 5 1 2 2 .3-1.5 1.4.4 2-1.9-1-1.9 1 .4-2L9 7.3l2-.3z" fill="currentColor" stroke="none"/>
      </svg>
      <div><small>{processType.replaceAll('_',' ')}</small><h2>Ranking History</h2></div>
      <select value={year} aria-label="เลือกปี" onChange={e => {setYear(Number(e.target.value)); setShowAll(false)}}>
        {Array.from({length: Math.max(1, today-2025)}, (_,i) => <option key={i}>{today-i}</option>)}
      </select>
    </div>
    <div className="rh-body">
      <div className="rh-tools">
        <div className="rh-tabs">{['อันดับรายเดือน','สรุปรายปี'].map((title,i) =>
          <button type="button" key={title} aria-pressed={annual === Boolean(i)} onClick={() => setAnnual(Boolean(i))}>{title}</button>)}</div>
        {data && <span>{annual ? 'นับเฉพาะเดือนที่ยืนยันแล้ว' : 'ยืนยันผลแล้ว'} <b>{completed} เดือน</b></span>}
      </div>
      {loading ? <p role="status">กำลังโหลด…</p> : !data ? <button type="button" onClick={reload}>โหลดข้อมูลอีกครั้ง</button> : <>
        <div className="rh-scroll" tabIndex={0} role="region" aria-label="ตารางอันดับ">
          <table><thead><tr><th>{annual ? 'พนักงาน' : 'เดือน'}</th>
            {ranks.map(n => <th key={n}><i aria-hidden="true">{n}</i> อันดับ {n}</th>)}{annual && <th>ติดอันดับรวม</th>}</tr></thead>
            <tbody>{annual ? <Annual entries={data.entries}/> : visible.length === 0 ?
              <tr><td colSpan={5}>ยังไม่มีผลจัดอันดับในปีนี้</td></tr> :
              visible.map(({label,items,status}) => <tr key={label} className={'rh-'+status}>
                <th scope="row">{label}{['live','confirmed'].includes(status) && <small>{labels[status]}</small>}</th>
                {status === 'live' ? <CurrentMonth data={data}/> : items.length ? <Places items={items}/> :
                  <td colSpan={4}>{labels[status]}</td>}
              </tr>)}</tbody>
          </table>
        </div>
        {!annual && active.length < 12 && <button type="button" className="rh-more" aria-expanded={showAll} onClick={() => setShowAll(!showAll)}>
          {showAll ? 'ซ่อนเดือนที่ไม่มีผล' : 'แสดงครบ 12 เดือน'} <span aria-hidden="true">{showAll ? '⌃' : '⌄'}</span>
        </button>}
      </>}
    </div>
  </div>
}
