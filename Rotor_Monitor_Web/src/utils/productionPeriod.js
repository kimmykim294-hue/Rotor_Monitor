// Production days start at midnight in Thailand (UTC+7).
export function utcPeriod(days = 1, to = new Date()) {
  const plantNow = new Date(to.getTime() + 7 * 60 * 60 * 1000)
  const from = new Date(Date.UTC(plantNow.getUTCFullYear(), plantNow.getUTCMonth(), plantNow.getUTCDate() - (days - 1)) - 7 * 60 * 60 * 1000)
  return { from: from.toISOString(), to: to.toISOString() }
}
