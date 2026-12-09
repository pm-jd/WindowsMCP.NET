# Control status and overlay — design

Date: 2026-12-08 · Status: implemented (branch claude/control-status)

## Why

WindowsMCP.NET acts on a real desktop. When a person sits at that machine (or watches over RDP) while an agent
drives it, both fight over one mouse and one keyboard: the person moves the mouse and the next `Click` lands
elsewhere; the agent types into the window the person is working in. Nothing on screen says that the machine is
being driven. The project's rule *input never reaches anything but the resolved target* holds against the
application, but not against a person interfering.

## Goals

- Tell the person's input apart from the server's own input — exactly, not by timing guesses.
- Refuse an AI action, before anything is sent, while the person is using the desktop or has used it within the
  last `idle_timeout_seconds`; say why and how long to wait.
- Show on screen, while the AI controls the desktop, that it does and how to take over.
- Let an agent query and release control (`ControlStatus`).

## Non-goals

- The AI never takes control back actively and never blocks the person's input (`BlockInput` is not used).
- No change for read-only tools: `Screenshot`, `Snapshot`, `Observe`, `WaitFor`, `Context`, `DisplayInventory`,
  `FileSystem`, `PowerShell`, `Process`, `Registry`, `Clipboard`, `Scrape`, `Notification`, `App(status)` always run.

## Anti-goals (failure even if it "works")

- The overlay appears in a screenshot, in an observation or in the UI tree.
- The overlay changes what the click-point check (`ActionGuards.ClickPoint` / `Native/WindowHit`) decides — a click
  refused or landing elsewhere because of it.
- A disconnected RDP session or an unattended test machine behaves differently from today.
- A half-executed action: the refusal must come before the first event, pattern call or cursor move.

## Approaches considered

| | Detecting the person | Overlay | Verdict |
|---|---|---|---|
| A: `GetLastInputInfo` minus the server's own send times | timing heuristic; own and foreign input at the same moment cannot be told apart | no | rejected: unreliable exactly when it matters |
| **B: low-level hooks + tag in `dwExtraInfo`, plus overlay** | `WH_MOUSE_LL`/`WH_KEYBOARD_LL` see every event with its injected flag and `dwExtraInfo`; `InputFactory.Send` sets a fixed tag | yes | **chosen** |
| C: overlay only | none | yes | rejected: shows, but protects nothing |

## Decisions (Jan, 2026-12-08)

- **On by default**, switchable off in the configuration.
- **AI control ends by itself after 60 s without an AI action** (and the overlay disappears), besides
  `ControlStatus(release=true)` and the person taking over. Deliberately unlike the reference tool, where control
  lasts until released: agents forget to release.
- **What counts as taking over:** a mouse button, a key, the wheel, or moving the mouse more than 10 px from where
  the movement started. A nudge of a few pixels does not stop the AI.

## Design

### Input tagging

`InputFactory.Send` writes a fixed constant into `dwExtraInfo` of every `MOUSEINPUT`/`KEYBDINPUT` it sends. All
`SendInput` calls already go through it. `SetCursorPos` (six direct call sites) produces no hook event and needs no
tag, but those call sites are gated like any other action (below).

### Hook thread

One dedicated STA thread with a message loop, started in both transports (the stdio host has no WinForms loop
today; HTTP has the tray thread, which stays separate). It installs both low-level hooks. The callbacks only
classify and store a timestamp — Windows silently removes a low-level hook that exceeds `LowLevelHooksTimeout`:

- event with the server's tag → ignored (own input);
- any other event (physical, RDP client, another injecting program) → "person" if it qualifies as taking over
  (button, key, wheel, or cumulative movement > 10 px since the last qualifying event).

If a hook cannot be installed (no interactive desktop, session 0), the guard is off; `ControlStatus` says so and
actions run as today.

### Control state (`ControlState`, pure and unit-tested)

States `free`, `ai`, `user`, driven by a clock passed in (testable like `WaitRules`):

- `TryAcquire(now)` before an AI action: allowed when no takeover happened within `idle_timeout_seconds`
  (default 10); sets `ai` and the last AI action time. Otherwise refused with the time since the takeover and
  `wait_seconds`.
- `UserInput(now)` from the hook: sets `user`.
- `Release()`: back to `free`.
- AI control without an action for 60 s → `free`.

### Gate

`ControlGuard.Enter()` at the start of every acting tool and every acting `Perform` step: `Click`, `Type`,
`Shortcut`, `Scroll`, `Move`, `MultiSelect`, `MultiEdit`, `Perform` (checked before each step, so a takeover
mid-chain stops at the next step and reports the steps done), element actions through `ActionExecutor` (UIA pattern
calls act too), and `App` modes that move or focus windows (`launch`, `ensure`, `switch`, `resize`). A refusal is
`[ERROR] ControlException: the user took over the desktop 3 s ago — AI may act again after 10 s without user input
(see ControlStatus)` with nothing done.

### Tool `ControlStatus`

`ControlStatus(release = false, format = markdown|json)`: owner (`free`/`ai`/`user`), since when, the person's idle
time, `wait_seconds`, `idle_timeout_seconds`, auto-release seconds, whether the guard is active (hooks installed)
and why not. `release=true` hands control back and hides the overlay.

### Overlay

One window per monitor (`DisplayInfo` from `Native/Monitors`), on the hook thread: borderless, topmost,
`WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`, a coloured frame of about 4 px and a
small bar at the top: "AI is controlling this PC — use the mouse or keyboard to take over". Shown while the state is
`ai`, hidden otherwise.

Keeping it out of the AI's own view:

- `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` keeps it out of the GDI screen copy (Windows 10 2004+);
- `WindowCompositor`, `ObservationService` and `UiTreeService` skip windows of the server's own process;
- `WindowHit`: a layered, click-through window is skipped by hit-testing — **to be verified with a live test**.
  If it is not, the overlay is a frame at the screen edges only, without the bar over content.

**Spike result (2026-12-09, Windows 10 22H2, one 1920×1080 display): the bar is allowed.** With the overlay shown
(visible, ex-style `0x080900A8`, affinity `0x11`): `GetAncestor(WindowFromPoint(bar centre), GA_ROOT)` is the window
below; a `Screenshot` contains no frame or bar pixel; `Observe(scope=desktop)` and `ListWindows` do not list it
(untitled); an element-id `Click` on a button lying under the bar was executed via the mouse and the button received
the click. The overlay also answers `WM_NCHITTEST` with `HTTRANSPARENT`. `WindowCompositor` already skips
click-through layered windows.

### Configuration

Section `control` in the existing config file: `enabled` (true), `idle_timeout_seconds` (10),
`auto_release_seconds` (60), `overlay` (true); matching CLI switches. Read at start.

## Left to the builder

- Colour, font and exact wording of the bar (keep it short; English like the rest of the server's text).
- Where exactly the hook thread lives (a hosted service started by both hosts is the obvious place).
- Whether a refused `Perform` step counts as a step result or ends the call with `[ERROR]` — follow how `Perform`
  reports other stops today.

## Testing

- Unit: `ControlState` transitions and timings, takeover qualification (10 px threshold, buttons/keys/wheel),
  tag check, refusal text, gate coverage (every acting tool calls the guard — a test enumerating the tools like the
  enum-attribute test), tool count 24, schema.
- Live: physical/`SendInput`-without-tag input → refusal; own input → no takeover; overlay absent from
  `Screenshot` and `Observe`; `Click` by element id next to the bar still passes the click-point check; disconnected
  RDP session → guard off, actions unchanged.
