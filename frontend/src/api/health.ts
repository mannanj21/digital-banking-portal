export type PortalHealth = 'healthy' | 'unavailable'

export async function getPortalHealth(signal: AbortSignal): Promise<PortalHealth> {
  try {
    const response = await fetch('/api/v1/health', {
      headers: { Accept: 'application/json' },
      cache: 'no-store',
      signal: AbortSignal.any([signal, AbortSignal.timeout(8_000)]),
    })

    if (!response.ok) return 'unavailable'

    const payload: unknown = await response.json()
    if (typeof payload === 'object' && payload !== null && 'status' in payload && payload.status === 'healthy') {
      return 'healthy'
    }
  } catch {
    if (signal.aborted) throw signal.reason
  }

  return 'unavailable'
}
