/** @type {import('tailwindcss').Config} */
export default {
  content: ["./index.html", "./src/**/*.{ts,tsx}"],
  darkMode: "class",
  theme: {
    extend: {
      colors: {
        // ForgeVault v1.1 official brand tokens (ForgeVault_Kit_Marketing_v1.1)
        forge: {
          cyan: "#06B6D4",
          blue: "#2563EB",
          purple: "#7C3AED",
          gold: "#FBBF24",
          dark: "#0B1020",
          surface: "#111827",
          light: "#F8FAFC",
          accent: "#EDE9FE",
        },
        // Semantic vault-* tokens and the built-in `slate` scale resolve through CSS
        // custom properties (index.css: :root = light, .dark = dark) so light/dark theme
        // switching works uniformly across all call sites.
        "vault-bg": {
          DEFAULT: "rgb(var(--vault-bg) / <alpha-value>)",
          deep: "rgb(var(--vault-bg-deep) / <alpha-value>)",
        },
        "vault-surface": {
          DEFAULT: "rgb(var(--vault-surface) / <alpha-value>)",
          dim: "rgb(var(--vault-surface-dim) / <alpha-value>)",
          border: "rgb(var(--vault-surface-border) / <alpha-value>)",
        },
        "vault-accent": {
          DEFAULT: "rgb(var(--vault-accent) / <alpha-value>)",
          bright: "rgb(var(--vault-accent-bright) / <alpha-value>)",
          dark: "rgb(var(--vault-accent-dark) / <alpha-value>)",
        },
        "vault-danger": "rgb(var(--vault-danger) / <alpha-value>)",
        "vault-warning": "rgb(var(--vault-warning) / <alpha-value>)",
        "vault-ink": "rgb(var(--vault-ink) / <alpha-value>)",
        slate: {
          100: "rgb(var(--tw-slate-100) / <alpha-value>)",
          200: "rgb(var(--tw-slate-200) / <alpha-value>)",
          300: "rgb(var(--tw-slate-300) / <alpha-value>)",
          400: "rgb(var(--tw-slate-400) / <alpha-value>)",
          500: "rgb(var(--tw-slate-500) / <alpha-value>)",
          600: "rgb(var(--tw-slate-600) / <alpha-value>)",
          700: "rgb(var(--tw-slate-700) / <alpha-value>)",
        },
      },
      fontFamily: {
        sans: ['"Inter"', "system-ui", "-apple-system", "sans-serif"],
        heading: ['"Space Grotesk"', '"Inter"', "system-ui", "sans-serif"],
        mono: ['"JetBrains Mono"', "ui-monospace", "SFMono-Regular", "monospace"],
      },
      boxShadow: {
        "vault-glow": "0 0 0 1px rgba(124,58,237,0.35), 0 0 24px rgba(6,182,212,0.18)",
      },
    },
  },
  plugins: [],
};
