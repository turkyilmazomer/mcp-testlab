import { act, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { describe, expect, it } from "vitest";
import { useReturnFocus } from "./ui";

/** A page with one item, a dialog that is mounted only while open (as the dashboard's are), and somewhere else to go. */
function Page({ confirming = "removes" }: { confirming?: "removes" | "disables at once" | "disables later" }) {
  const [open, setOpen] = useState(false);
  const [gone, setGone] = useState(false);
  const [disabled, setDisabled] = useState(false);
  useReturnFocus(open);
  return (
    <main id="content" tabIndex={-1}>
      <input aria-label="Elsewhere" />
      {!gone && (
        <button disabled={disabled} onClick={() => setOpen(true)}>
          Delete item
        </button>
      )}
      {open && (
        <div role="dialog" aria-label="Delete?">
          {/* eslint-disable-next-line jsx-a11y/no-autofocus -- the case under test: the dialog has the focus before any effect runs */}
          <button autoFocus onClick={() => setOpen(false)}>
            Keep
          </button>
          <button
            onClick={() => {
              setOpen(false);
              if (confirming === "disables at once") setDisabled(true);
              else if (confirming === "disables later") window.setTimeout(() => setDisabled(true), 60);
              else window.setTimeout(() => setGone(true), 60);   // the list refreshes a moment after the dialog closed
            }}
          >
            Delete
          </button>
        </div>
      )}
    </main>
  );
}

describe("focus after a dialog", () => {
  it("goes back to the control that opened the dialog", async () => {
    render(<Page />);
    await userEvent.click(screen.getByRole("button", { name: "Delete item" }));
    expect(screen.getByRole("button", { name: "Keep" })).toHaveFocus();
    await userEvent.click(screen.getByRole("button", { name: "Keep" }));
    expect(screen.getByRole("button", { name: "Delete item" })).toHaveFocus();
  });

  it("moves to the page's content when what was confirmed removes that control", async () => {
    render(<Page />);
    await userEvent.click(screen.getByRole("button", { name: "Delete item" }));
    await userEvent.click(screen.getByRole("button", { name: "Delete" }));
    expect(screen.getByRole("button", { name: "Delete item" })).toHaveFocus();
    await waitFor(() => expect(screen.queryByRole("button", { name: "Delete item" })).not.toBeInTheDocument());
    await waitFor(() => expect(screen.getByRole("main")).toHaveFocus());
  });

  it.each(["disables at once", "disables later"] as const)("moves to the page's content when what was confirmed %s that control", async (confirming) => {
    render(<Page confirming={confirming} />);
    await userEvent.click(screen.getByRole("button", { name: "Delete item" }));
    await userEvent.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(screen.getByRole("button", { name: "Delete item" })).toBeDisabled());
    await waitFor(() => expect(screen.getByRole("main")).toHaveFocus());
  });

  it("never takes the focus from where the person went in the meantime", async () => {
    render(<Page />);
    await userEvent.click(screen.getByRole("button", { name: "Delete item" }));
    await userEvent.click(screen.getByRole("button", { name: "Delete" }));
    act(() => screen.getByRole("textbox", { name: "Elsewhere" }).focus());   // on with the work, before the list refreshed
    await waitFor(() => expect(screen.queryByRole("button", { name: "Delete item" })).not.toBeInTheDocument());
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(screen.getByRole("textbox", { name: "Elsewhere" })).toHaveFocus();
  });
});
