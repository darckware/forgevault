import { useEffect, useState, type ReactNode } from "react";
import { cn } from "@/lib/cn";
import { Pagination } from "@/components/ui/Pagination";

export interface TableColumn<T> {
  key: string;
  header: string;
  render?: (row: T) => ReactNode;
  className?: string;
}

export interface TableProps<T> {
  columns: TableColumn<T>[];
  rows: T[];
  keyField: keyof T;
  onRowClick?: (row: T) => void;
  emptyLabel?: string;
  paginate?: boolean;
  defaultPageSize?: number;
  pageSizeOptions?: number[];
}

export function Table<T extends object>({
  columns,
  rows,
  keyField,
  onRowClick,
  emptyLabel = "Nothing here yet.",
  paginate = true,
  defaultPageSize = 10,
  pageSizeOptions = [10, 25, 50],
}: TableProps<T>) {
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(defaultPageSize);

  const totalPages = Math.max(1, Math.ceil(rows.length / pageSize));
  const safePage = Math.min(page, totalPages);

  useEffect(() => {
    if (page > totalPages) {
      setPage(totalPages);
    }
  }, [page, totalPages]);

  if (rows.length === 0) {
    return <p className="py-6 text-center text-sm text-slate-500">{emptyLabel}</p>;
  }

  const visibleRows = paginate ? rows.slice((safePage - 1) * pageSize, safePage * pageSize) : rows;

  return (
    <div>
      <div className="overflow-x-auto">
        <table className="w-full text-left text-sm">
          <thead>
            <tr className="border-b border-vault-surface-border text-xs uppercase tracking-wide text-slate-500">
              {columns.map((col) => (
                <th key={col.key} className="whitespace-nowrap px-3 py-2 font-medium">
                  {col.header}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {visibleRows.map((row) => {
              const record = row as Record<string, unknown>;
              return (
                <tr
                  key={String(record[keyField as string])}
                  onClick={onRowClick ? () => onRowClick(row) : undefined}
                  className={cn(
                    "border-b border-vault-surface-border/50 last:border-0",
                    onRowClick && "cursor-pointer hover:bg-vault-surface-dim/60",
                  )}
                >
                  {columns.map((col) => (
                    <td key={col.key} className={cn("px-3 py-2.5 text-slate-200", col.className)}>
                      {col.render ? col.render(row) : String(record[col.key] ?? "—")}
                    </td>
                  ))}
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
      {paginate && (
        <Pagination
          page={safePage}
          pageSize={pageSize}
          total={rows.length}
          onPageChange={setPage}
          onPageSizeChange={(nextSize) => {
            setPageSize(nextSize);
            setPage(1);
          }}
          pageSizeOptions={pageSizeOptions}
        />
      )}
    </div>
  );
}
