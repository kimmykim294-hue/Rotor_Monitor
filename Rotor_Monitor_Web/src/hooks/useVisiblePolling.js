import { useEffect } from 'react'

export function useVisiblePolling(setRefresh) {
  useEffect(() => {
    let timer
    const refreshVisible = () => {
      window.clearInterval(timer)
      if (document.visibilityState !== 'visible') return
      setRefresh(value => value + 1)
      timer = window.setInterval(() => setRefresh(value => value + 1), 30000)
    }
    if (document.visibilityState === 'visible')
      timer = window.setInterval(() => setRefresh(value => value + 1), 30000)
    document.addEventListener('visibilitychange', refreshVisible)
    return () => {
      window.clearInterval(timer)
      document.removeEventListener('visibilitychange', refreshVisible)
    }
  }, [setRefresh])
}
