import { useEffect, useId, useRef, useState } from 'react'
import { Icon } from '../components/Dashboard.jsx'

const monthName = new Intl.DateTimeFormat('th-TH-u-ca-gregory', {
  month: 'long', year: 'numeric', timeZone: 'UTC',
})
const dateName = new Intl.DateTimeFormat('th-TH-u-ca-gregory', {
  dateStyle: 'medium', timeZone: 'UTC',
})
const days = ['จ.', 'อ.', 'พ.', 'พฤ.', 'ศ.', 'ส.', 'อา.']
const isoDate = date => date.toISOString().slice(0, 10)

export default function OverviewDatePicker({ value, today, onChange }) {
  const [open, setOpen] = useState(false)
  const [month, setMonth] = useState('')
  const wrapper = useRef(null)
  const trigger = useRef(null)
  const calendarId = useId()
  const first = new Date((month || today.slice(0, 7)) + '-01T00:00:00Z')
  const year = first.getUTCFullYear()
  const monthIndex = first.getUTCMonth()
  const offset = (first.getUTCDay() + 6) % 7
  const monthLength = new Date(Date.UTC(year, monthIndex + 1, 0)).getUTCDate()
  const earliest = (Number(today.slice(0, 4)) - 1) + today.slice(4)

  useEffect(() => {
    if (!open) return
    function dismiss(event) {
      if (!wrapper.current?.contains(event.target)) setOpen(false)
    }
    document.addEventListener('pointerdown', dismiss)
    document.addEventListener('focusin', dismiss)
    return () => {
      document.removeEventListener('pointerdown', dismiss)
      document.removeEventListener('focusin', dismiss)
    }
  }, [open])

  function choose(date) {
    setOpen(false)
    trigger.current?.focus()
    onChange(date)
  }

  function moveMonth(amount) {
    setMonth(isoDate(new Date(Date.UTC(year, monthIndex + amount, 1))).slice(0, 7))
  }

  return <div className="overview-calendar" ref={wrapper} onKeyDown={event => {
    if (event.key === 'Escape' && open) {
      setOpen(false)
      trigger.current?.focus()
    }
  }}>
    <button ref={trigger} type="button" className="overview-calendar-trigger" aria-expanded={open}
      aria-controls={open ? calendarId : undefined} onClick={() => {
        if (!open) setMonth((value || today).slice(0, 7))
        setOpen(!open)
      }}>
      <Icon name="calendar" size={17}/>
      {value ? dateName.format(new Date(value)) : 'เลือกวันที่'}
      <Icon name="down" size={14}/>
    </button>
    {open && <div className="overview-calendar-panel" id={calendarId} aria-label="เลือกวันที่ผลิต">
      <div className="overview-calendar-month">
        <button type="button" aria-label="เดือนก่อนหน้า" disabled={month <= earliest.slice(0, 7)} onClick={() => moveMonth(-1)}>‹</button>
        <strong aria-live="polite">{monthName.format(first)}</strong>
        <button type="button" aria-label="เดือนถัดไป" disabled={month >= today.slice(0, 7)} onClick={() => moveMonth(1)}>›</button>
      </div>
      <div className="overview-calendar-grid">
        {days.map(day => <span key={day}>{day}</span>)}
        {Array.from({ length: offset }, (_, index) => <span key={'blank' + index} aria-hidden="true"/>)}
        {Array.from({ length: monthLength }, (_, index) => {
          const date = new Date(Date.UTC(year, monthIndex, index + 1))
          const iso = isoDate(date)
          return <button key={iso} type="button" aria-label={dateName.format(date)}
            aria-pressed={iso === value} aria-current={iso === today ? 'date' : undefined}
            disabled={iso > today || iso < earliest} onClick={() => choose(iso)}>{index + 1}</button>
        })}
      </div>
      <div className="overview-calendar-footer">
        <button type="button" onClick={() => choose('')}>กลับไปดูวันนี้</button>
      </div>
    </div>}
  </div>
}
