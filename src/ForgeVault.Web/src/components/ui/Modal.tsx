import type { ReactNode } from "react";
import { X } from "lucide-react";

export interface ModalProps {
  open: boolean;
  onClose: () => void;
  title: string;
  children: ReactNode;
  footer?: ReactNode;
}

export function Modal({ open, onClose, title, children, footer }: ModalProps) {
  if (!open) {
    return null;
  }

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-vault-bg-deep/70 p-4">
      <div className="flex max-h-[calc(100dvh-2rem)] w-full max-w-md flex-col rounded-xl border border-vault-surface-border bg-vault-surface-dim shadow-xl">
        <div className="flex shrink-0 items-center justify-between border-b border-vault-surface-border px-5 py-4">
          <h3 className="font-heading text-sm font-semibold text-slate-100">{title}</h3>
          <button onClick={onClose} className="text-slate-500 hover:text-slate-200" aria-label="Close">
            <X className="h-4 w-4" />
          </button>
        </div>
        <div className="overflow-y-auto px-5 py-4">{children}</div>
        {footer && (
          <div className="flex shrink-0 flex-wrap justify-end gap-2 border-t border-vault-surface-border px-5 py-3">
            {footer}
          </div>
        )}
      </div>
    </div>
  );
}
