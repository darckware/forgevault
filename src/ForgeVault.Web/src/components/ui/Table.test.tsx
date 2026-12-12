import { describe, it, expect } from "vitest";
import { render, screen, fireEvent } from "@testing-library/react";
import { Table } from "./Table";

interface Item {
  id: string;
  name: string;
}

const makeRows = (count: number): Item[] =>
  Array.from({ length: count }, (_, i) => ({ id: `id-${i + 1}`, name: `Row ${i + 1}` }));

describe("Table pagination", () => {
  it("paginates rows by default (10 per page) and navigates between pages", () => {
    render(
      <Table<Item>
        keyField="id"
        rows={makeRows(23)}
        columns={[{ key: "name", header: "Name" }]}
      />,
    );

    expect(screen.getByText("Row 1")).toBeInTheDocument();
    expect(screen.getByText("Row 10")).toBeInTheDocument();
    expect(screen.queryByText("Row 11")).not.toBeInTheDocument();
    expect(screen.getByText("1–10 de 23")).toBeInTheDocument();
    expect(screen.getByText("Página 1 de 3")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Próxima página" }));
    expect(screen.queryByText("Row 10")).not.toBeInTheDocument();
    expect(screen.getByText("Row 11")).toBeInTheDocument();
    expect(screen.getByText("Row 20")).toBeInTheDocument();
    expect(screen.getByText("11–20 de 23")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Próxima página" }));
    expect(screen.getByText("Row 23")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Próxima página" })).toBeDisabled();

    fireEvent.click(screen.getByRole("button", { name: "Página anterior" }));
    expect(screen.getByText("Row 11")).toBeInTheDocument();
  });

  it("changes page size and resets to page 1", () => {
    render(
      <Table<Item>
        keyField="id"
        rows={makeRows(25)}
        columns={[{ key: "name", header: "Name" }]}
      />,
    );

    fireEvent.click(screen.getByRole("button", { name: "Próxima página" }));
    expect(screen.getByText("Página 2 de 3")).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("Itens por página"), { target: { value: "25" } });
    expect(screen.getByText("Página 1 de 1")).toBeInTheDocument();
    expect(screen.getByText("Row 1")).toBeInTheDocument();
    expect(screen.getByText("Row 25")).toBeInTheDocument();
  });

  it("renders all rows without pagination controls when paginate is false", () => {
    render(
      <Table<Item>
        keyField="id"
        rows={makeRows(12)}
        paginate={false}
        columns={[{ key: "name", header: "Name" }]}
      />,
    );

    expect(screen.getByText("Row 1")).toBeInTheDocument();
    expect(screen.getByText("Row 12")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Próxima página" })).not.toBeInTheDocument();
  });
});
