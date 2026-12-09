import { toUiStatus } from '../api/rotorApi.js'

const HEARTBEAT_TIMEOUT_MS = 15 * 60 * 1000

export function effectiveMachineStatus(status, lastHeartbeatAt, now = Date.now()) {
  const heartbeatTime = Date.parse(lastHeartbeatAt || '')
  if (!lastHeartbeatAt || !Number.isFinite(heartbeatTime) || heartbeatTime < now - HEARTBEAT_TIMEOUT_MS) return 'Offline'
  return toUiStatus(status)
}

export function summarizeAlarmReason(raw) {
  const message = String(raw || '').trim()
  if (!message) return ''
  const match = /"description"\s*:\s*"((?:\\.|[^"\\])*)"/.exec(message)
  if (!match) return message
  let description
  try { description = JSON.parse(`"${match[1]}"`) } catch { return message }
  const issue = description.split(/[},]/, 1)[0].trim()
  const rule = /Rule of [^"}]+/i.exec(description)?.[0]?.trim()
  return [issue, rule].filter(Boolean).join(' — ') || description
}
