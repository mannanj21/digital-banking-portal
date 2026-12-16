import { useEffect, useState } from 'react'
import { getIdentity, getPublic } from './identity'

export function usePortalResource<T>(path: string, revision = 0, authenticated = true, pollMs?: number) {
  const [result, setResult] = useState<{ key: string; value?: T; error?: unknown }>()
  const key = `${path}:${revision}:${authenticated}`
  useEffect(() => {
    let current = true
    const load = authenticated ? getIdentity : getPublic
    let pending = false
    async function refresh() {
      if (pending) return
      pending = true
      try {
        const value = await load<T>(path)
        if (current) setResult({ key, value })
      } catch (error) {
        if (current) setResult({ key, error })
      } finally {
        pending = false
      }
    }
    void refresh()
    const timer = pollMs === undefined ? undefined : window.setInterval(() => { void refresh() }, pollMs)
    return () => {
      current = false
      if (timer !== undefined) window.clearInterval(timer)
    }
  }, [path, key, authenticated, pollMs])
  return result?.key === key ? result : undefined
}
