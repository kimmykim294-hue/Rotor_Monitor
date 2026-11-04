/* eslint-disable react-hooks/exhaustive-deps, react-hooks/set-state-in-effect */
import { useEffect, useState } from 'react'

export function useApiResource(loader, dependencies = []) {
  const [data, setData] = useState(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState('')
  const dependencyKey = JSON.stringify(dependencies)

  async function load(active = () => true) {
    setLoading(true)
    try {
      const nextData = await loader()
      if (active()) {
        setData(nextData)
        setError('')
      }
    } catch (requestError) {
      if (active()) setError(requestError.message || 'Unable to load data')
    } finally {
      if (active()) setLoading(false)
    }
  }

  useEffect(() => {
    let active = true
    load(() => active)
    return () => { active = false }
  }, [dependencyKey])

  return { data, loading, error, reload: load, updateData: setData }
}
