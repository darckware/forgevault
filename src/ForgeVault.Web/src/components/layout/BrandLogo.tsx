import { cn } from "@/lib/cn";

export interface BrandLogoProps {
  size?: "sm" | "md" | "lg";
  className?: string;
}

// Mirrors CoreTI's sidebar/header brand lockup: hexagonal symbol on the left,
// crisp two-tone wordmark + tracked uppercase subtitle stacked on the right.
export function BrandLogo({ size = "md", className }: BrandLogoProps) {
  const iconClass = size === "lg" ? "h-14 w-auto" : size === "sm" ? "h-7 w-auto" : "h-8 w-auto";
  const wordmarkClass =
    size === "lg"
      ? "text-[34px]"
      : size === "sm"
        ? "text-[17px]"
        : "text-[19px]";
  const taglineClass =
    size === "lg"
      ? "mt-1.5 text-[11px] tracking-[0.16em]"
      : "mt-1 text-[7.5px] tracking-[0.12em]";

  return (
    <div className={cn("flex min-w-0 items-center", size === "lg" ? "gap-3.5" : "gap-2.5", className)}>
      <img
        src="/forgevault-icon.svg?v=1.1"
        alt=""
        className={cn("shrink-0 object-contain", iconClass)}
      />
      <div className="flex min-w-0 flex-col items-start justify-center text-left leading-none">
        <span className={cn("font-heading font-bold leading-none tracking-tight text-slate-100", wordmarkClass)}>
          Forge<span className="text-forge-purple dark:text-vault-accent-bright">Vault</span>
        </span>
        <span
          className={cn(
            "whitespace-nowrap font-semibold uppercase text-slate-400",
            taglineClass,
          )}
        >
          SECURE CREDENTIALS &amp; SECRETS
        </span>
      </div>
    </div>
  );
}
