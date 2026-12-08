# Control Status and Overlay Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Refuse AI desktop actions while the person at the machine is using it, tell their input apart from the server's own exactly, and show an overlay while the AI controls the desktop.

**Architecture:** `InputFactory.Send` tags every event in `dwExtraInfo`; a hosted service runs one STA thread with low-level mouse/keyboard hooks and the overlay windows; hook callbacks feed a thread-safe `ControlGuard` (around the pure `ControlState` and `TakeoverDetector`), which every acting tool calls before it does anything. A `ControlStatus` tool reads and releases control.

**Tech Stack:** net10.0-windows, ModelContextProtocol SDK 2.2.0, Win32 via `LibraryImport` (`SetWindowsHookExW`, `SetWindowDisplayAffinity`, `UpdateLayeredWindow` or GDI on a layered window), xunit v3 on Microsoft.Testing.Platform.

**Spec:** `docs/superpowers/specs/2026-12-08-control-status-design.md`

## Global Constraints

- On by default: `control.enabled = true`, `control.idle_timeout_seconds = 10`, `control.auto_release_seconds = 60`, `control.overlay = true`.
- Takeover = a mouse button, a key, the wheel, or the mouse more than 10 px from its anchor. A nudge of ≤ 10 px is not a takeover.
- Refusal text, exactly: `[ERROR] ControlException: the user took over the desktop {n} s ago — AI may act again after {m} s without user input (see ControlStatus)` — produced as `ControlException` with message `the user took over the desktop {n} s ago — AI may act again after {m} s without user input (see ControlStatus)`; `{n}` = whole seconds since the last takeover, `{m}` = `wait_seconds` rounded up.
- A refusal happens before the first event, pattern call, cursor move or window change. Nothing half-done.
- The AI never takes control back actively; `BlockInput` is never used.
- Read-only tools are never gated: Screenshot, Snapshot, Observe, WaitFor, Context, DisplayInventory, Wait, Scrape, FileSystem, PowerShell, Process, Registry, Clipboard, Notification, ControlStatus, App(status).
- No interactive desktop or a hook that cannot be installed → guard off, everything as today, `ControlStatus` says why.
- Overlay text (English like the rest of the server): `AI is controlling this PC — use the mouse or keyboard to take over`. Overlay windows have no title.
- Tool count after this plan: 24.

## Review Focus

1. The server's own input must never count as a takeover — including the cursor jump of `SetCursorPos` followed by a 1 px physical nudge (the anchor must reset when the AI acts), Enter/Tab from `Type`, and a `Move` drag. Pinned in Task 2 (`AiActionResetsTheAnchor`) and Task 4 live check.
2. Concurrent HTTP calls (stateless transport, parallel requests) hit `ControlGuard` from several threads while the hook thread writes to it. Pinned in Task 3 (`ConcurrentEnterAndUserInput_NeverThrowsAndEndsConsistent`).
3. The idle boundary: input exactly `idle_timeout_seconds` ago is allowed, one tick less is refused; the clock is monotonic (`Environment.TickCount64` / `Stopwatch`), never wall time. Pinned in Task 2 (`Acquire_AtExactlyTheIdleTimeout_IsAllowed`).
4. A takeover in the middle of a `Perform` chain stops it at the next step even with `stop_on_error=false`, reports the steps done, and runs no later step. Pinned in Task 3 (`Perform_RefusedStep_StopsTheChainRegardlessOfStopOnError`).
5. A display change (monitor plugged in, resolution changed) while the overlay is shown re-creates the overlay windows for the new layout instead of leaving a frame in the wrong place. Pinned in Task 6 live check and `OverlayLayout_FollowsTheDisplays` unit test.

---

### Task 1: Overlay spike — capture exclusion and hit-testing (risk first)

The spec's anti-goal: the overlay must not appear in captures and must not change `WindowHit`. Decide now whether the top bar is allowed.

**Files:**
- Create: `src/WindowsMCP.NET/Native/OverlayWindow.cs`
- Test (live, scratch script): stdio session against the Release exe

**Interfaces:**
- Produces: `internal sealed class OverlayWindow : IDisposable` with `OverlayWindow(Rectangle bounds, bool withBar)`, `void Show()`, `void Hide()`, `nint Handle`. Must be created and used on one STA thread with a message loop. Styles `WS_POPUP`, ex-styles `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST`; empty title; `SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE = 0x11)` right after creation. Painting: 4 px frame in a strong colour (choose one, e.g. `#E8590C`), transparent inside (colour key or per-pixel alpha); with `withBar` a bar centred at the top with the overlay text.

- [ ] **Step 1: Implement `OverlayWindow`** as above (plain Win32 window class via `RegisterClassExW`/`CreateWindowExW`, or a WinForms `Form` with `CreateParams` overridden — either is fine, WinForms is already referenced).
- [ ] **Step 2: Live check** with a temporary debug path (e.g. env var `WMCP_OVERLAY_SPIKE=1` making the stdio host show the overlay on all displays for the session; remove after the spike):
  - `Screenshot` → the frame and bar are absent from the PNG.
  - `Observe(scope=desktop)` and `DesktopService.ListWindows()` → no overlay window listed.
  - Element-id `Click` on a button lying under the bar's area (move a test WinForms window there) → executed, not refused by `ActionGuards.ClickPoint`; `GetAncestor(WindowFromPoint(p), GA_ROOT)` at the bar is the window below.
  - Physical click on that button through the bar works (click-through).
- [ ] **Step 3: Record the result** in the spec under "Overlay": bar allowed (hit-test passes through) or frame only. If frame only, `withBar` stays false everywhere and Task 6 draws edges only.
- [ ] **Step 4: Commit** `feat: overlay window (spike: excluded from capture, click-through)` — spike env var removed.

### Task 2: Pure rules — `ControlState` and `TakeoverDetector`

**Files:**
- Create: `src/WindowsMCP.NET/Services/ControlState.cs`
- Test: `tests/WindowsMCP.NET.Tests/Services/ControlStateTests.cs`

**Interfaces:**
- Produces:
  - `public enum ControlOwner { Free, Ai, User }`
  - `public sealed record ControlDecision(bool Allowed, TimeSpan SinceTakeover, TimeSpan Wait)`
  - `public sealed class ControlState(TimeSpan idleTimeout, TimeSpan autoRelease)` with `ControlOwner Owner(TimeSpan now)` (applies auto-release: `Ai` with last AI action ≥ `autoRelease` ago → `Free`), `ControlDecision TryAcquire(TimeSpan now)` (allowed when no takeover or takeover ≥ `idleTimeout` ago; on allow sets `Ai` and the last AI action time), `void UserInput(TimeSpan now)`, `void Release()`, `TimeSpan? LastTakeover`, `TimeSpan? LastAiAction`.
  - `public sealed class TakeoverDetector` with `bool OnMouseMove(Point p, TimeSpan now)`, `bool OnButtonKeyOrWheel()` (always true), `void ResetAnchor()`. Movement rule: the anchor is the position of the first move after `ResetAnchor()` or after ≥ 1 s without movement; a move farther than 10 px (Euclidean) from the anchor is a takeover and resets the anchor.
  - `public static class ControlText` with `string Refusal(ControlDecision d)` → the Global Constraints text without `[ERROR] ControlException: `.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void FirstAction_AcquiresControl()
{ var s = new ControlState(T(10), T(60)); Assert.True(s.TryAcquire(T(0)).Allowed); Assert.Equal(ControlOwner.Ai, s.Owner(T(0))); }

[Fact] public void UserInput_RefusesUntilIdleTimeout()
{ var s = new ControlState(T(10), T(60)); s.UserInput(T(5));
  var d = s.TryAcquire(T(8)); Assert.False(d.Allowed); Assert.Equal(T(3), d.SinceTakeover); Assert.Equal(T(7), d.Wait); }

[Fact] public void Acquire_AtExactlyTheIdleTimeout_IsAllowed()
{ var s = new ControlState(T(10), T(60)); s.UserInput(T(5));
  Assert.False(s.TryAcquire(T(15) - TimeSpan.FromTicks(1)).Allowed); Assert.True(s.TryAcquire(T(15)).Allowed); }

[Fact] public void AiControl_ReleasesItselfAfterAutoRelease()
{ var s = new ControlState(T(10), T(60)); s.TryAcquire(T(0));
  Assert.Equal(ControlOwner.Ai, s.Owner(T(59))); Assert.Equal(ControlOwner.Free, s.Owner(T(60))); }

[Fact] public void Release_FreesControl() { /* TryAcquire, Release → Free */ }

[Fact] public void Nudge_IsNotATakeover_RealMoveIs()
{ var d = new TakeoverDetector(); Assert.False(d.OnMouseMove(new(100,100), T(0)));
  Assert.False(d.OnMouseMove(new(107,107), T(0.1))); /* 9.9 px */ Assert.True(d.OnMouseMove(new(108,108), T(0.2))); /* 11.3 px */ }

[Fact] public void AnchorResets_AfterOneSecondOfRest()
{ var d = new TakeoverDetector(); d.OnMouseMove(new(100,100), T(0)); d.OnMouseMove(new(108,100), T(0.5));
  Assert.False(d.OnMouseMove(new(116,100), T(1.6))); /* new anchor at 116 after 1.1 s rest */ }

[Fact] public void AiActionResetsTheAnchor()
{ var d = new TakeoverDetector(); d.OnMouseMove(new(100,100), T(0));
  d.ResetAnchor(); /* AI moved the cursor to 500,500 */ Assert.False(d.OnMouseMove(new(501,500), T(0.1))); }

[Fact] public void RefusalText()
  => Assert.Equal("the user took over the desktop 3 s ago — AI may act again after 7 s without user input (see ControlStatus)",
       ControlText.Refusal(new ControlDecision(false, T(3.4), T(6.2))));
// T(double s) => TimeSpan.FromSeconds(s)
```

- [ ] **Step 2: Run** `dotnet test tests/WindowsMCP.NET.Tests -c Release -v q -- --filter-class "*ControlStateTests"` → FAIL (types missing).
- [ ] **Step 3: Implement** the types in `ControlState.cs`. `SinceTakeover` floors to whole seconds in the text, `Wait` rounds up (`Math.Ceiling`).
- [ ] **Step 4: Run** the same command → PASS.
- [ ] **Step 5: Commit** `feat: control state and takeover rules (pure)`.

### Task 3: `ControlGuard`, input tag and the gate in every acting tool

**Files:**
- Create: `src/WindowsMCP.NET/Services/ControlGuard.cs` (guard + `ControlException`)
- Modify: `src/WindowsMCP.NET/Native/InputFactory.cs` (`Mouse`, `Key`, `UnicodeKey` set `dwExtraInfo = InputTag.Value`)
- Modify: `src/WindowsMCP.NET/Server/McpServerSetup.cs` (register `ControlGuard` singleton)
- Modify: `src/WindowsMCP.NET/Tools/InputTools.cs` (Click, Type, Scroll, Move, Shortcut), `MultiTools.cs`, `PerformTools.cs`, `AppTools.cs` (modes launch/ensure/switch/resize)
- Modify: tests calling those tools directly (3× Click, 2× Type, 4× MultiSelect, 4× MultiEdit, 4× Perform, 5× App) — pass `ControlGuard.Off`
- Test: `tests/WindowsMCP.NET.Tests/Services/ControlGuardTests.cs`, `tests/WindowsMCP.NET.Tests/Tools/ControlGateTests.cs`, `tests/WindowsMCP.NET.Tests/Native/InputTagTests.cs`

**Interfaces:**
- Consumes: `ControlState`, `TakeoverDetector`, `ControlText` (Task 2).
- Produces:
  - `internal static class InputTag { public const nuint Value = 0x574D4350; /* "WMCP" */ }`
  - `public sealed class ControlException(string message) : Exception(message)`
  - `public sealed class ControlGuard` — ctor `ControlGuard(ControlConfig config)` plus internal `ControlGuard(ControlConfig config, Func<TimeSpan> clock)`; `static ControlGuard Off { get; }` (enabled = false); `bool Enabled`; `bool Active` (enabled and hooks running — set by Task 4 via `internal void SetHooksRunning(bool running, string? reason)`); `string? InactiveReason`; `void Enter()` — no-op when not `Active`; else `TryAcquire`, on refusal throws `ControlException(ControlText.Refusal(d))`, on success `detector.ResetAnchor()` and raises `OwnerChanged` when the owner changed; `internal void OnUserMouseMove(Point p)`, `internal void OnUserButtonKeyOrWheel()` (hook entry points: detector → `state.UserInput(now)` → `OwnerChanged`); `void Release()`; `ControlSnapshot Snapshot()`; `event Action<ControlOwner>? OwnerChanged`. All state access under one `lock`. Auto-release is noticed by a timer in Task 4 calling `internal void Tick()`, which raises `OwnerChanged(Free)` when the state released itself.
  - `public sealed record ControlSnapshot(ControlOwner Owner, TimeSpan? SinceOwnerChange, TimeSpan? UserIdle, TimeSpan Wait, bool Enabled, bool Active, string? InactiveReason, int IdleTimeoutSeconds, int AutoReleaseSeconds)`
  - `ControlConfig` comes from Task 5; until then create it here with the four properties and defaults from Global Constraints (Task 5 wires it into `AppConfig`).

- [ ] **Step 1: Write the failing tests**
  - `InputTagTests.EveryBuilder_TagsItsEvents`: `InputFactory.Mouse(0).U.mi.dwExtraInfo`, `Key(0x41,false).U.ki.dwExtraInfo`, `UnicodeKey('a',false).U.ki.dwExtraInfo` all `== InputTag.Value`; also every element of `BuildTextInputs("a\n\t")` and `BuildShortcutInputs([0x11,0x43])`.
  - `ControlGuardTests` with a fake clock and `SetHooksRunning(true, null)`: `Enter_WhileUserActive_ThrowsWithTheRefusalText`; `Enter_WhenOff_NeverThrows`; `Enter_WhenHooksNotRunning_NeverThrows`; `OwnerChanged_FiresOnAcquireTakeoverAndRelease` (sequence `Ai, User, Free`); `ConcurrentEnterAndUserInput_NeverThrowsAndEndsConsistent` (8 tasks × 1000 `Enter` catching `ControlException` + 1 task × 1000 `OnUserButtonKeyOrWheel`; afterwards `Snapshot().Owner` is `Ai` or `User`, no other exception).
  - `ControlGateTests.EveryActingTool_TakesTheGuard`: reflect over `[McpServerTool]` methods; each tool in `{Click, Type, Scroll, Move, Shortcut, MultiSelect, MultiEdit, Perform, App}` has a `ControlGuard` parameter; no tool in the read-only list of Global Constraints has one (keeps the gate list honest when tools are added).
  - `ControlGateTests.Click_WhenRefused_DoesNothing`: a guard in state `User` (fake clock) → `InputTools.Click(..., loc:[1,1])` returns text starting `[ERROR] ControlException: the user took over`, and a fake `IInputDriver`/cursor shows no input (use the existing test seams of `InputTools`/`ActionExecutor`; for the coordinate path assert via the element path with a fake driver if the coordinate path has no seam).
  - `ControlGateTests.Perform_RefusedStep_StopsTheChainRegardlessOfStopOnError`: drive `PerformTools.RunChain` (the step-loop seam behind `Perform`) with a step runner that returns `new StepResult(2, false, "ControlException: …", Refused: true)` for step 2 of 3 and `stopOnError=false` → results for steps 1–2, step 3 never run.
- [ ] **Step 2: Run** the three test classes → FAIL.
- [ ] **Step 3: Implement** the tag, the guard, the registration (`services.AddSingleton(sp => sp.GetService<AppConfig>()?.Control ?? new ControlConfig()); services.AddSingleton<ControlGuard>();`) and the gate: `control.Enter()` as the first statement inside each tool's existing `try` (so the refusal becomes the usual `[ERROR]` text and `IsError` via `ErrorFlagFilter`); `App` only for the acting modes, before any window or process call; `Perform` calls `Enter()` at the start of each step inside the step's `try`, `RunStep` catches `ControlException` into `StepResult(n, false, "ControlException: <message>", Refused: true)` (new optional member `bool Refused = false` on `PerformTools.StepResult`), and `RunChain` stops after a refused step regardless of `stop_on_error`. `MultiSelect`/`MultiEdit` call `Enter()` once at the start.
- [ ] **Step 4: Run** all unit tests: `dotnet test tests/WindowsMCP.NET.Tests -c Release -v q` → PASS.
- [ ] **Step 5: Commit** `feat: control guard — acting tools refuse while the user has the desktop`.

### Task 4: Hook thread — feed the guard from real input

**Files:**
- Create: `src/WindowsMCP.NET/Services/ControlHost.cs` (`IHostedService`)
- Create: `src/WindowsMCP.NET/Native/InputHooks.cs` (P/Invoke: `SetWindowsHookExW`, `UnhookWindowsHookEx`, `CallNextHookEx`, `GetMessageW`, `PostThreadMessageW`, `MSLLHOOKSTRUCT`, `KBDLLHOOKSTRUCT`, `WH_MOUSE_LL = 14`, `WH_KEYBOARD_LL = 13`, `LLMHF_INJECTED = 1`, `LLKHF_INJECTED = 0x10`)
- Modify: `src/WindowsMCP.NET/Server/McpServerSetup.cs` (`services.AddHostedService<ControlHost>()`)
- Test: `tests/WindowsMCP.NET.Tests/Services/HookClassifierTests.cs`

**Interfaces:**
- Consumes: `ControlGuard.OnUserMouseMove/OnUserButtonKeyOrWheel/SetHooksRunning/Tick` (Task 3), `InputTag.Value`.
- Produces: `internal static class HookClassifier` with `static bool IsOwn(nuint extraInfo) => extraInfo == InputTag.Value` and `static HookEvent Classify(int wParamMessage)` → `Move | ButtonOrWheel | Ignore` for mouse messages (`WM_MOUSEMOVE` → Move; `WM_*BUTTONDOWN`, `WM_MOUSEWHEEL`, `WM_MOUSEHWHEEL` → ButtonOrWheel; button-up → Ignore); keyboard: key-down/sys-key-down → ButtonOrWheel, key-up → Ignore. `ControlHost.ThreadId` (for Task 6 to post work to the same thread) and `event Action? ThreadStarted`.

- [ ] **Step 1: Write the failing tests** — `HookClassifierTests`: own tag recognised, a foreign extra info (0, 1, other value) not; message classification table as above.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement.** `StartAsync`: if `!guard.Enabled` return; start an STA background thread that installs both hooks (`hMod = GetModuleHandleW(null)`), calls `guard.SetHooksRunning(true, null)` or `(false, "<Win32 error text>")` when either install fails or `User32.GetForegroundWindow() == 0` at start ("no interactive desktop"), starts a 1 s `SetTimer` calling `guard.Tick()`, then pumps `GetMessageW` until `WM_QUIT`. Callbacks: `if (nCode >= 0 && !HookClassifier.IsOwn(info.dwExtraInfo))` route to the guard (`Move` → `OnUserMouseMove(info.pt)`), then always `CallNextHookEx`. No allocation, logging or locking beyond the guard's short lock in the callback. `StopAsync`: `PostThreadMessageW(threadId, WM_QUIT)`, unhook, join with 2 s timeout.
- [ ] **Step 4: Run** unit tests → PASS. **Live check** (Release exe, stdio, scratch script): call `Click` on an empty desktop spot → allowed; then move the physical mouse > 10 px and call `Click` within 10 s → `[ERROR] ControlException …`; wait 10 s → allowed; a `Type` with `"a\nb"` and a `Shortcut` never cause a takeover (status stays `ai`).
- [ ] **Step 5: Commit** `feat: low-level hooks tell the user's input from the server's`.

### Task 5: Configuration and the `ControlStatus` tool

**Files:**
- Modify: `src/WindowsMCP.NET/Config/AppConfig.cs` (`public ControlConfig Control { get; set; } = new();` and `public sealed class ControlConfig { bool Enabled = true; int IdleTimeoutSeconds = 10; int AutoReleaseSeconds = 60; bool Overlay = true; }` — move from Task 3), `CliParser.cs` (`--no-control`, `--control-idle-timeout <s>`, `--no-overlay`; `ApplyTo` sets them; help text), JSON context if it needs the type listed
- Create: `src/WindowsMCP.NET/Tools/ControlTools.cs`
- Modify: `McpServerSetup.Instructions` (one line: refusals while the user has the desktop, `ControlStatus`, release when done or before waiting on the user)
- Test: `tests/WindowsMCP.NET.Tests/Config/CliParserTests.cs`, `AppConfigTests.cs`, `tests/WindowsMCP.NET.Tests/Tools/ControlToolsTests.cs`; `McpServerSetupTests` (count 24, contains `ControlStatus`), `ToolSchemaTests` (`ControlStatus` format markdown|json), parity `ToolExists("ControlStatus")`

**Interfaces:**
- Consumes: `ControlGuard.Snapshot()/Release()` (Task 3).
- Produces: tool `ControlStatus(ControlGuard control, bool release = false, OutputFormat format = Markdown)` → `[McpServerTool(Name = "ControlStatus", ReadOnly = false, Idempotent = true)]`. Markdown: `owner: ai (since 4 s) · user idle 37 s · wait 0 s · idle timeout 10 s · auto-release 60 s · guard active` (or `guard off: <reason>`); after `release=true` first line `Released.`. JSON: `{owner, since_seconds, user_idle_seconds, wait_seconds, idle_timeout_seconds, auto_release_seconds, enabled, active, inactive_reason, released}`.

- [ ] **Step 1: Write the failing tests** — CLI: `--no-control` → `Control.Enabled == false`; `--control-idle-timeout 5` → 5; `--no-overlay` → `Overlay == false`; config round-trip keeps the section and defaults. Tool: guard in state `ai` → markdown contains `owner: ai`; `release=true` → `Released.` and snapshot owner `Free`; json has the fields above; `ControlGuard.Off` → `guard off`.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement** config, CLI, tool, instructions line; `ControlGuard` ctor clamps `IdleTimeoutSeconds` to 0–600 and `AutoReleaseSeconds` to 5–3600.
- [ ] **Step 4: Run** all unit tests → PASS.
- [ ] **Step 5: Commit** `feat: ControlStatus tool and control configuration`.

### Task 6: Overlay follows the control state

**Files:**
- Create: `src/WindowsMCP.NET/Services/ControlOverlay.cs`
- Modify: `src/WindowsMCP.NET/Services/ControlHost.cs` (create `ControlOverlay` on the hook thread when `Control.Overlay`; handle `WM_DISPLAYCHANGE` via a hidden message window)
- Test: `tests/WindowsMCP.NET.Tests/Services/ControlOverlayTests.cs`

**Interfaces:**
- Consumes: `OverlayWindow` (Task 1), `ControlGuard.OwnerChanged` (Task 3), `Monitors.Enumerate()` (`DisplayInfo`), `ControlHost.ThreadId`.
- Produces: `internal static class OverlayLayout { static IReadOnlyList<Rectangle> For(IReadOnlyList<DisplayInfo> displays) }` (one rectangle per display = its `Bounds`); `ControlOverlay` that on `OwnerChanged(Ai)` shows one `OverlayWindow` per rectangle (bar only on the primary, and only if Task 1 allowed it) and hides them on any other owner. `OwnerChanged` arrives on caller threads — marshal to the hook thread with `PostThreadMessageW` (custom message) before touching windows. On `WM_DISPLAYCHANGE` dispose and re-create from `Monitors.Enumerate()`; show again if the owner is `Ai`.

- [ ] **Step 1: Write the failing test** `OverlayLayout_FollowsTheDisplays`: two `DisplayInfo` → two rectangles equal to their bounds, primary first is not required; zero displays → empty.
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4: Run** unit tests → PASS.
- [ ] **Step 5: Live check:** `Click` → overlay appears on every display; physical mouse move → overlay disappears (owner `user`); `ControlStatus(release=true)` after a click → overlay disappears; 60 s without AI action → disappears; `Screenshot` during overlay → overlay absent; change the resolution (or `DisplaySwitch`) while shown → frame matches the new bounds; `--no-overlay` → guard works, no overlay.
- [ ] **Step 6: Commit** `feat: overlay shows while the AI controls the desktop`.

### Task 7: Documentation, full verification, PR

**Files:**
- Modify: `CLAUDE.md` (tool count 24; unit/parity test counts; tools table rows for ControlStatus and a sentence in Click/Type/Perform about refusals; Architecture bullet "Control status" summarising tag + hooks + guard + overlay + what is not protected: input from another injecting program counts as the user's; a hook removed by Windows for exceeding `LowLevelHooksTimeout` leaves the guard permissive without notice)
- Modify: spec status → implemented

- [ ] **Step 1:** `dotnet build src/WindowsMCP.NET -c Release` → 0 warnings, 0 errors.
- [ ] **Step 2:** `dotnet test tests/WindowsMCP.NET.Tests -c Release -v q` → all pass; note the new count in CLAUDE.md.
- [ ] **Step 3:** `dotnet build src/WindowsMCP.NET -c Debug -r win-x64` then `dotnet test tests/WindowsMCP.NET.ParityTests -c Release -v q -- --filter-class "*ToolSchemaParityTests"` → all pass except `GenerateSchemaDiffReport` (known red against the Python baseline).
- [ ] **Step 4:** Repeat the live checks of Tasks 4 and 6 once on the final build, plus: disconnected RDP session (`tsdiscon` on a test machine, if available) → `ControlStatus` says guard off or stays `free`, actions unchanged.
- [ ] **Step 5:** Commit docs, push the branch, open the PR (no merge without Jan's okay — merging to master releases with auto-update).
