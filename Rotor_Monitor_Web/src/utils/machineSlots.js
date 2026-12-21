// Keep the server's page membership, but don't shuffle surviving cards on each status change.
export function keepMachineSlots(previous, next) {
  if (!previous?.items?.length || !next.items?.length) return next
  const remaining = new Map(next.items.map(item => [item.machineId, item]))
  const slots = previous.items.slice(0, next.items.length).map(({ machineId }) => {
    const updated = remaining.get(machineId)
    remaining.delete(machineId)
    return updated
  })
  const additions = remaining.values()
  return { ...next, items: next.items.map((_, index) => slots[index] ?? additions.next().value) }
}
