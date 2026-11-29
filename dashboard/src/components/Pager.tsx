import { ChevronLeft, ChevronRight } from 'lucide-react'
import { Button } from './ui/button'

/** 列表页脚的「N 项 + 上下页」：各页只在文案上不同，交互保持一致。 */
export function Pager({ page, pages, shown, total, onPage }: {
  page: number
  pages: number
  shown: number
  total: number
  onPage: (page: number) => void
}) {
  return <div className="flex items-center justify-between gap-2 text-sm text-muted-foreground">
    <span>{shown} 项{shown !== total ? `，共 ${total} 项` : ''}</span>
    <div className="flex items-center gap-2">
      <Button variant="outline" size="icon-sm" disabled={page === 1} aria-label="上一页" onClick={() => onPage(page - 1)}><ChevronLeft /></Button>
      <span>{page} / {pages}</span>
      <Button variant="outline" size="icon-sm" disabled={page >= pages} aria-label="下一页" onClick={() => onPage(page + 1)}><ChevronRight /></Button>
    </div>
  </div>
}
