import { useRef } from 'react'

export function useCommand() {
  const pending = useRef<{ action: string; input: string; id: string } | undefined>(undefined)
  return {
    id(action: string, body: unknown) {
      const input = JSON.stringify(body)
      if (!pending.current || pending.current.action !== action || pending.current.input !== input) {
        pending.current = { action, input, id: crypto.randomUUID() }
      }
      return pending.current.id
    },
    reset() { pending.current = undefined },
  }
}
