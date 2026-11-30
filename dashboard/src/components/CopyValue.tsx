import { Copy } from 'lucide-react'
import { toast } from './ui'
import { Button } from './ui/button'

/**
 * 剪贴板写入在无痕窗口或未授权站点会被拒绝，私有化部署走明文 http 时
 * navigator.clipboard 干脆是 undefined（非安全上下文不暴露该接口）。
 * 所以异步接口失败后再退回「选中 + execCommand」这条老路，两条都不通才提示手动复制。
 */
export async function tryCopy(value: string): Promise<boolean> {
  try {
    await navigator.clipboard.writeText(value)
    return true
  } catch {
    return legacyCopy(value)
  }
}

export async function copyText(value: string) {
  if (await tryCopy(value)) toast('已复制')
  else toast('无法访问剪贴板，请手动复制', 'warn')
}

function legacyCopy(value: string): boolean {
  const area = document.createElement('textarea')
  area.value = value
  // display:none 的 textarea 选不中，所以挪到视口外并压住高度，避免页面被顶动。
  area.style.position = 'fixed'
  area.style.top = '0'
  area.style.left = '0'
  area.style.opacity = '0'
  area.style.height = '0'
  document.body.appendChild(area)
  area.select()
  try {
    return document.execCommand('copy')
  } catch {
    return false
  } finally {
    area.remove()
  }
}

export function CopyValue({ label, value, disabled = false, showLabel = false }: { label: string; value: string; disabled?: boolean; showLabel?: boolean }) {
  return <div className={`flex min-w-0 items-center justify-between gap-2 rounded-md border bg-muted/30 px-3 py-1 ${showLabel ? 'flex-wrap sm:flex-nowrap' : ''}`}>
    <code className="min-w-0 font-mono text-xs [overflow-wrap:anywhere]">{value}</code>
    <Button size={showLabel ? 'sm' : 'icon-sm'} variant="ghost" disabled={disabled} aria-label={label} onClick={() => void copyText(value)}><Copy />{showLabel && label}</Button>
  </div>
}

export function CopyButton({ label, value, disabled = false }: { label: string; value: string; disabled?: boolean }) {
  return <Button size="icon-sm" variant="ghost" disabled={disabled} aria-label={label} onClick={() => void copyText(value)}><Copy /></Button>
}
