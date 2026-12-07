import {
  act,
  fireEvent,
  render,
  screen,
  waitFor,
} from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { MembersSection, SignedIn, SignInPage } from "../src/SignIn";
import {
  cleanSignIn,
  keepLogin,
  loginOf,
  readSignIn,
  signOut,
} from "../src/signInState";
import type { SignIn } from "../src/signInState";

// Signing in in the browser (docs/security.md, Signing in; docs/dev/family-accounts.md section 6, App pages and Caches):
// the sign-in page, the header's line, Settings > Members, and what one browser keeps when the login changes. Fictional
// people (alex, sam), screens and codes only.
const json = (value: unknown, status = 200) =>
  new Response(JSON.stringify(value), {
    status,
    headers: { "content-type": "application/json" },
  });
const nobody: SignIn = {
  available: true,
  required: false,
  person: null,
  screen: null,
  admin: false,
};
const alex: SignIn = {
  ...nobody,
  person: { id: "alex", name: "Alex" },
  admin: true,
};
const sam: SignIn = { ...nobody, person: { id: "sam", name: "Sam" } };
const kept = [
  "rhythm-of-life.home",
  "rhythm-of-life.layout",
  "rhythm-of-life.tiles",
  "rhythm-of-life.grid",
  "rhythm-share-notes-since",
  // What two dashboards' pages kept (src/kept.ts).
  "rhythm-of-life.kept.abcdabcd-0000-4000-8000-0000000000f1",
  "rhythm-of-life.kept.abcdabcd-0000-4000-8000-0000000000f2",
];
const keep = () =>
  kept.forEach((key) =>
    localStorage.setItem(key, key === "rhythm-of-life.layout" ? "hero" : "{}"),
  );
const held = () => kept.filter((key) => localStorage.getItem(key) !== null);

afterEach(() => localStorage.clear());

describe("one browser, one person at a time", () => {
  it("forgets what it kept for one login when another answers here, and keeps it for the same login", () => {
    // A browser from before sign-in keeps its household things.
    keep();
    keepLogin(nobody);
    expect(held()).toEqual(kept);
    keepLogin(alex);
    expect(held()).toEqual([]);
    keep();
    keepLogin(alex);
    expect(held()).toEqual(kept);
    keepLogin(sam);
    expect(held()).toEqual([]);
    keep();
    keepLogin({ ...nobody, screen: "kitchen" });
    expect(held()).toEqual([]);
    expect(localStorage.getItem("rhythm-of-life.login")).toBe("screen:kitchen");
    // Signing out to the household view forgets the person's things too.
    keepLogin(sam);
    keep();
    keepLogin(nobody);
    expect(held()).toEqual([]);
    // Signing in off: nothing is compared or forgotten.
    keep();
    keepLogin({ ...nobody, available: false });
    expect(held()).toEqual(kept);
  });

  it("reads the server's answer field by field: a person, a screen, or nobody", () => {
    expect(
      cleanSignIn({
        available: true,
        required: true,
        person: { id: "alex", name: "Alex" },
        screen: null,
        admin: true,
      }),
    ).toEqual({
      ...alex,
      required: true,
    });
    expect(
      loginOf(
        cleanSignIn({
          available: true,
          person: null,
          screen: "kitchen",
          admin: true,
        }),
      ),
    ).toBe("screen:kitchen");
    // A screen is never an admin, nor a malformed person anyone.
    expect(
      cleanSignIn({
        available: true,
        person: null,
        screen: "kitchen",
        admin: true,
      }).admin,
    ).toBe(false);
    expect(
      cleanSignIn({ available: true, person: { id: "Alex Example" } }).person,
    ).toBeNull();
    expect(
      cleanSignIn({ available: false, person: { id: "alex" } }).available,
    ).toBe(false);
    expect(cleanSignIn(null).available).toBe(false);
  });
});

describe("the sign-in page", () => {
  it("sends the code once and says plainly when it did not work", async () => {
    const done = vi.fn();
    vi.mocked(fetch).mockResolvedValueOnce(
      json({ error: "That code did not work. Ask for a new one." }, 400),
    );
    render(<SignInPage required onDone={done} />);
    expect(screen.queryByRole("button", { name: "Back" })).toBeNull();
    fireEvent.change(screen.getByLabelText("Code"), {
      target: { value: " abcd-efgh-jkmn " },
    });
    fireEvent.click(screen.getByRole("button", { name: /Sign in/ }));
    expect(await screen.findByRole("alert")).toHaveTextContent(
      "That code did not work. Ask for a new one.",
    );
    const [url, init] = vi.mocked(fetch).mock.calls[0];
    expect(url).toBe("/api/viewer");
    expect(JSON.parse(String(init?.body))).toEqual({
      op: "enrol",
      code: "abcd-efgh-jkmn",
    });
    expect(done).not.toHaveBeenCalled();
    // A code that works signs in and asks who it is now.
    vi.mocked(fetch)
      .mockResolvedValueOnce(
        json({ ...nobody, person: { id: "sam", name: "Sam" } }),
      )
      .mockResolvedValueOnce(json(sam));
    fireEvent.click(screen.getByRole("button", { name: /Sign in/ }));
    await waitFor(() => expect(done).toHaveBeenCalled());
    expect(localStorage.getItem("rhythm-of-life.login")).toBe("person:sam");
  });

  it("offers Back to the household view when sign-in is not required", () => {
    const done = vi.fn();
    render(<SignInPage required={false} onDone={done} />);
    fireEvent.click(screen.getByRole("button", { name: "Back" }));
    expect(done).toHaveBeenCalled();
  });
});

describe("the header's line", () => {
  it("names who is signed in, with Members for an admin alone, and nothing while signing in is off", async () => {
    vi.mocked(fetch).mockResolvedValueOnce(json({ available: false }));
    await readSignIn();
    const { container, rerender } = render(
      <SignedIn onSignIn={() => {}} onMembers={() => {}} />,
    );
    expect(container).toBeEmptyDOMElement();
    vi.mocked(fetch).mockResolvedValueOnce(json(alex));
    await act(() => readSignIn());
    const members = vi.fn();
    rerender(<SignedIn onSignIn={() => {}} onMembers={members} />);
    expect(screen.getByLabelText("Signed in as Alex")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Members" }));
    expect(members).toHaveBeenCalled();
    expect(
      screen.getByRole("button", { name: "Sign out" }),
    ).toBeInTheDocument();
    vi.mocked(fetch).mockResolvedValueOnce(json(sam));
    await act(() => readSignIn());
    expect(screen.getByLabelText("Signed in as Sam")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Members" })).toBeNull();
    vi.mocked(fetch).mockResolvedValueOnce(
      json({ ...nobody, screen: "kitchen" }),
    );
    await act(() => readSignIn());
    expect(
      screen.getByLabelText("Signed in as kitchen screen"),
    ).toBeInTheDocument();
    vi.mocked(fetch).mockResolvedValueOnce(json(nobody));
    await act(() => readSignIn());
    expect(screen.getByRole("button", { name: /Sign in/ })).toBeInTheDocument();
  });

  it("reads whether the household ended the session, and says so when it didn't", async () => {
    vi.mocked(fetch).mockResolvedValueOnce(json(sam));
    await readSignIn();
    vi.mocked(fetch).mockResolvedValueOnce(json({ ...nobody, ended: true }));
    expect(await signOut()).toEqual({ ended: true });
    vi.mocked(fetch).mockRejectedValueOnce(new TypeError("fetch failed"));
    expect(await signOut()).toEqual({ ended: false });
    // The header: signed out here all the same, with words for what is left open at the household.
    vi.mocked(fetch).mockResolvedValueOnce(json(sam));
    await readSignIn();
    render(<SignedIn onSignIn={() => {}} onMembers={() => {}} />);
    vi.mocked(fetch).mockResolvedValueOnce(json({ ...nobody, ended: false }));
    fireEvent.click(screen.getByRole("button", { name: "Sign out" }));
    expect(await screen.findByRole("alert")).toHaveTextContent(
      "Signed out on this browser, but the household couldn’t be reached to end the session there",
    );
  });
});

describe("Settings > Members", () => {
  it("lists people and screens with no record, and shows a code it makes once", async () => {
    vi.mocked(fetch).mockResolvedValueOnce(json(alex));
    await readSignIn();
    const page = {
      available: true,
      ok: true,
      people: [
        {
          id: "alex",
          status: "current",
          family: "admin",
          sessions: [
            {
              name: "viewer-alex-1",
              created: "2026-12-01T09:00:00Z",
              lastUsed: null,
            },
          ],
          codes: [],
        },
        {
          id: "sam",
          status: "current",
          family: "member",
          sessions: [],
          codes: ["2026-12-02T10:15:00Z"],
        },
      ],
      screens: [
        {
          name: "kitchen",
          sessions: [
            {
              name: "screen-kitchen-1",
              created: "2026-12-01T09:00:00Z",
              lastUsed: null,
            },
          ],
          codes: [],
        },
      ],
    };
    vi.mocked(fetch).mockResolvedValueOnce(json(page));
    render(<MembersSection />);
    expect(await screen.findByText("Family admin")).toBeInTheDocument();
    expect(screen.getByText(/1 code waiting/)).toBeInTheDocument();
    expect(screen.getByText("kitchen")).toBeInTheDocument();
    // An admin can't remove themselves from here.
    expect(
      screen.getAllByRole("button", { name: "Remove from Family" }),
    ).toHaveLength(1);
    vi.mocked(fetch)
      .mockResolvedValueOnce(
        json({
          available: true,
          ok: true,
          person: "sam",
          code: "ABCD-EFGH-JKMN",
          expires: "2026-12-02T10:15:00Z",
        }),
      )
      .mockResolvedValueOnce(json(page));
    fireEvent.click(
      screen.getAllByRole("button", { name: "Make a sign-in code" })[1],
    );
    expect(await screen.findByText("ABCD-EFGH-JKMN")).toBeInTheDocument();
    // A code made for someone else says plainly that whoever holds it signs in as that person.
    expect(
      screen.getByText(
        "Whoever holds it signs in as Sam, and reads what they keep private; give it to them alone.",
      ),
    ).toBeInTheDocument();
    const step = vi
      .mocked(fetch)
      .mock.calls.find(
        ([url, init]) => url === "/api/members" && init?.method === "POST",
      );
    expect(JSON.parse(String(step?.[1]?.body))).toEqual({
      op: "code",
      person: "sam",
    });
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    expect(screen.queryByText("ABCD-EFGH-JKMN")).toBeNull();
  });

  it("says it opens only for an admin's own session, and asks nothing then", async () => {
    vi.mocked(fetch).mockResolvedValueOnce(json(sam));
    await readSignIn();
    render(<MembersSection />);
    expect(
      screen.getByText(/opens only for a Family admin/),
    ).toBeInTheDocument();
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(
      vi.mocked(fetch).mock.calls.filter(([url]) => url === "/api/members"),
    ).toHaveLength(0);
  });
});
