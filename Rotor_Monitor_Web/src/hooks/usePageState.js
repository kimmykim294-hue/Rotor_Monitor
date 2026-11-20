import { useState } from 'react'

// State belongs to a browser history entry, so Back/Forward restores the page
// the user actually left rather than the last values from another visit.
export function usePageState(name, initial, queryKey, validate = () => true) {
  const path = window.location.pathname
  const read = () => {
    const saved = window.history?.state?.rotorPage?.[path]?.[name]
    if (saved !== undefined && validate(saved)) return saved
    if (queryKey) {
      const raw = new URLSearchParams(window.location.search).get(queryKey)
      const value = typeof initial === 'number' ? Number(raw) : raw
      if (raw !== null && validate(value)) return value
    }
    return typeof initial === 'function' ? initial() : initial
  }
  const [value, setValue] = useState(read)
  const set = update => {
    // Read the saved value synchronously: multiple setters in one event must
    // compose without dropping earlier state or query updates.
    const current = read()
    const next = typeof update === 'function' ? update(current) : update
    const state = window.history.state || {}
    const rotorPage = { ...state.rotorPage, [path]: { ...state.rotorPage?.[path], [name]: next } }
    const params = new URLSearchParams(window.location.search)
    if (queryKey) {
      if (next === initial || next === '') params.delete(queryKey)
      else params.set(queryKey, String(next))
    }
    const search = params.toString()
    window.history.replaceState({ ...state, rotorPage }, '', `${path}${search ? `?${search}` : ''}`)
    setValue(next)
  }
  return [value, set]
}
