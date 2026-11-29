import { Copy } from 'lucide-react'
import { toast } from './ui'
import { Button } from './ui/button'

/**
 * 剪贴板写入在无痕窗口或未授权站点会被拒绝，所以失败只提示手动复制，
 * 不把复制当成可用性的前置条件。
 */
export async function copyText(value: string) {
  try {
    await navigator.clipboard.writeText(value)
    toast('已复制')
  } catch {
    toast('无法访问剪贴板，请手动复制', 'warn')
  }
}

export function CopyValue({ label, value, disabled = false, showLabel = false }: { label: string; value: string; disabled?: boolean; showLabel?: boolean }) {
  return <div className={`flex min-w-0 items-center justify-between gap-2 rounded-md border bg-muted/30 px-3 py-1 ${showLabel ? 'flex-wrap sm:flex-nowrap' : ''}`}>
    <code className="break-anywhere font-mono text-xs">{value}</code>
    <Button size={showLabel ? 'sm' : 'icon-sm'} variant="ghost" disabled={disabled} aria-label={label} onClick={() => void copyText(value)}><Copy />{showLabel && label}</Button>
  </div>
}

export function CopyButton({ label, value, disabled = false }: { label: string; value: string; disabled?: boolean }) {
  return <Button size="icon-sm" variant="ghost" disabled={disabled} aria-label={label} onClick={() => void copyText(value)}><Copy /></Button>
}
