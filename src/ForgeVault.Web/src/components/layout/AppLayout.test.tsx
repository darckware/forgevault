import { describe, it, expect, vi, beforeEach } from "vitest";
import { render, screen, fireEvent, within } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { ThemeProvider } from "@/lib/theme";
import { AppLayout } from "./AppLayout";

vi.mock("@/hooks/useAuth", () => ({
  useMe: () => ({
    data: {
      id: "user-1",
      email: "admin@example.com",
      firstName: "Marcelo",
      lastName: "Admin",
      isAdmin: true,
      mfaEnabled: false,
    },
  }),
  useLogout: () => vi.fn(),
  useChangeMyPassword: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useUpdateMe: () => ({ mutate: vi.fn(), mutateAsync: vi.fn(), isPending: false }),
  useMfaEnroll: () => ({ mutateAsync: vi.fn(), isPending: false, data: null }),
  useMfaVerify: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useMfaDisable: () => ({ mutateAsync: vi.fn(), isPending: false }),
}));

vi.mock("@/hooks/useSystem", () => ({
  useSystemVersion: () => ({ isPending: false, isError: false, data: null }),
}));

function renderLayout(initialPath = "/overview") {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <ThemeProvider>
        <MemoryRouter initialEntries={[initialPath]}>
          <Routes>
            <Route element={<AppLayout />}>
              <Route path="/overview" element={<div>Overview content</div>} />
              <Route path="/organizations" element={<div>Organizations content</div>} />
            </Route>
          </Routes>
        </MemoryRouter>
      </ThemeProvider>
    </QueryClientProvider>,
  );
}

describe("AppLayout responsive navigation", () => {
  beforeEach(() => {
    localStorage.clear();
  });

  it("opens the mobile drawer with full labels even when desktop sidebar is collapsed", () => {
    localStorage.setItem("forgevault-sidebar-collapsed", "1");
    renderLayout();

    expect(screen.queryByRole("dialog", { name: "Navigation menu" })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Open navigation menu" }));

    const dialog = screen.getByRole("dialog", { name: "Navigation menu" });
    expect(dialog).toBeInTheDocument();
    expect(within(dialog).getByText("Overview")).toBeInTheDocument();
    expect(within(dialog).getByText("Organizations")).toBeInTheDocument();
    expect(within(dialog).getByText("General")).toBeInTheDocument();
  });

  it("closes the mobile drawer on Escape and on route navigation", () => {
    renderLayout();

    fireEvent.click(screen.getByRole("button", { name: "Open navigation menu" }));
    expect(screen.getByRole("dialog", { name: "Navigation menu" })).toBeInTheDocument();

    fireEvent.keyDown(window, { key: "Escape" });
    expect(screen.queryByRole("dialog", { name: "Navigation menu" })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Open navigation menu" }));
    const dialog = screen.getByRole("dialog", { name: "Navigation menu" });
    fireEvent.click(within(dialog).getByRole("link", { name: "Organizations" }));

    expect(screen.queryByRole("dialog", { name: "Navigation menu" })).not.toBeInTheDocument();
    expect(screen.getByText("Organizations content")).toBeInTheDocument();
  });
});
