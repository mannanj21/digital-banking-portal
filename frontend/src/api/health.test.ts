import { afterEach, describe, expect, it, vi } from 'vitest'
import { getPortalHealth } from './health'

afterEach(() => vi.unstubAllGlobals())

describe('portal readiness', () => {
  it('reads readiness from the same-origin endpoint', async () => {
    const fetchHealth = vi.fn().mockResolvedValue(Response.json({ status: 'healthy' }))
    vi.stubGlobal('fetch', fetchHealth)

    await expect(getPortalHealth(new AbortController().signal)).resolves.toBe('healthy')
    expect(fetchHealth).toHaveBeenCalledWith('/api/v1/health', expect.objectContaining({ cache: 'no-store' }))
  })

  it.each([
    Response.json({ status: 'unavailable' }, { status: 503 }),
    Response.json({ status: 'unknown' }),
    new Response('<html></html>'),
  ])('reports unavailable for an unsuccessful or unexpected response', async (response) => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response))
    await expect(getPortalHealth(new AbortController().signal)).resolves.toBe('unavailable')
  })

  it('reports unavailable when the service cannot be reached', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Network request failed')))
    await expect(getPortalHealth(new AbortController().signal)).resolves.toBe('unavailable')
  })
})
