export function severity(snapshot, now) {
  if (!snapshot.ids.length) return 0
  const minutes = (now - Date.parse(snapshot.oldest)) / 60000
  return minutes >= 60 ? 3 : minutes >= 15 ? 2 : 1
}

export function failureChange(previous, snapshot, now) {
  const level = severity(snapshot, now)
  const known = new Set(previous?.ids)
  const added = snapshot.ids.filter(id => !known.has(id)).length
  const count = snapshot.ids.length
  const notify = added > 0 || level > previous?.level || (!count && previous?.level > 0)
  return { level, count, added, notify }
}