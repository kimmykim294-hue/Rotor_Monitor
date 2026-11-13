// Prefer events only when at least as fresh as the authoritative HTTP snapshot.
export function latestMachineState(snapshot, event) {
 if (!event) return null
 const eventAt = Date.parse(event.lastHeartbeatAt || '')
 const snapshotAt = Date.parse(snapshot?.lastHeartbeatAt || '')
 return Number.isFinite(eventAt) && (!Number.isFinite(snapshotAt) || eventAt >= snapshotAt) ? event : null
}
