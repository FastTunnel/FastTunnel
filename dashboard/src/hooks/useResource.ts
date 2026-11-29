import { useCallback, useEffect, useRef, useState } from 'react'

export interface Resource<T> {
  data: T | null
  error: string
  loading: boolean
  refreshedAt: number
  refresh: () => void
}

/**
 * 拉一次，之后每 intervalMs 静默刷新。轮询失败时保留上一次数据，
 * 只把错误提示出来：管理台不该因为一次超时就变成白屏。
 *
 * deps 是给不轮询的页面用的：查询条件变了要靠它触发重取，否则按钮只改状态、永远拿不到新数据。
 */
export function useResource<T>(load: () => Promise<T>, intervalMs = 0, deps: unknown[] = []): Resource<T> {
  const [state, setState] = useState<{ data: T | null; error: string; loading: boolean; refreshedAt: number }>({
    data: null,
    error: '',
    loading: true,
    refreshedAt: 0,
  })
  const loader = useRef(load)
  loader.current = load
  const alive = useRef(true)

  const run = useCallback(async (silent: boolean) => {
    if (!silent) setState((prev) => ({ ...prev, loading: true }))
    try {
      const data = await loader.current()
      if (alive.current) setState({ data, error: '', loading: false, refreshedAt: Date.now() })
    } catch (error) {
      if (alive.current) {
        setState((prev) => ({ ...prev, error: (error as Error).message, loading: false }))
      }
    }
  }, [])

  // 拼成标量键：依赖数组本身会让每次渲染的新数组都触发重取，不轮询的页面会打成死循环
  const queryKey = deps.join('\u0000')

  useEffect(() => {
    alive.current = true
    void run(false)
    const timer = intervalMs > 0 ? setInterval(() => void run(true), intervalMs) : undefined
    return () => {
      alive.current = false
      if (timer) clearInterval(timer)
    }
  }, [run, intervalMs, queryKey])

  return { ...state, refresh: () => void run(false) }
}
