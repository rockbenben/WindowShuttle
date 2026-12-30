# Design notes — why WindowShuttle decided what it decided

The README states conclusions; this file keeps the measurements and reasoning behind them.
Nothing here is required to use the app — it's for the reader who asks "why that shape?".

## CLI startup and query lifetime

`Program.Main` handles help, argument errors and desktop queries before creating a WPF application.
Nonvisual actions share the tray's mutex and relay rules. The first instance runs the action locally.
A timeout never retries the action. Screen identification and the UI self-checks still need WPF.

The planner resolves an explicit `--to` against the monitors available when it plans the move.
If that position disappeared during startup or relay, the command fails before writing undo data.
Only commands without a target can use the primary or next screen as a default.

A closed output pipe cannot change a completed move or undo's exit code. A script that retries a
reported failure could otherwise reverse a successful swap. Queries require a response, so output
failures there return 3. The CLI logs unexpected errors even when stderr is unavailable.

Repeated process startup costs more than enumerating the desktop. A script can keep one
`serve --stdio` child open, write `list` followed by a newline and read one JSON line before
sending the next request. The child loads settings once. Each request probes monitors and windows
again, preserving Z order, the fullscreen filter and the same schema as one-shot `list`.
The session accepts no actions and opens no listening endpoint. EOF exits successfully.

Run `./tools/measure-list.ps1 -Baseline <old.exe> -Candidate <new.exe>` on equivalent Release builds.
The script excludes initial bundle extraction, times the first response and total session separately,
and checks each result against two surrounding baseline queries. Use `-FullBatch` to launch the
baseline once per request as well. Investigate unmatched results on a stable desktop before
attributing a difference to window activity.

## Extraction completeness and archive verification

A shutdown or disk error can leave an executable present but truncated. Extraction invalidates
the old marker first and writes .complete-sha256 only after the root executable is complete; the
extraction check (`CachedExecutable`) uses that marker to detect interruption or local damage.
The app's update path does not trust it — RunAsync downloads the archive and verifies it against
the release checksum on every check, so local state cannot establish package origin.

## Verify the package users receive

`tools/package-release.ps1` is shared by local packaging and CI. It checks the PE architecture
and single-file layout of each ZIP, rejects executables whose product version does not match
the release tag, compares unpacked bytes, and runs `--smoke` with isolated
application-data and temporary directories on the current architecture. The ARM64 job runs
the transferred ARM64 release ZIPs on native Windows before publication. The checksum manifest
covers all four ZIPs and the Inno Setup installer. The tagged workflow compares draft
asset names and digests with that same inventory before making the release public. It then
downloads the public assets and checks their bytes and the `releases/latest` pointer.
CI renders the download instructions using the build tag and appends GitHub's generated
changelog. The release-notes skill uses the actual changes to draft user-facing notes.

The installer packages the x64 self-contained executable under the current user's Programs
directory. The per-user uninstaller calls the installed executable only after confirmation,
under the installing user's ordinary token. The cleanup entry point checks which copy owns
the startup registration and uses the existing same-account UAC flow when needed. A failed
cleanup keeps the installation available for retry. A missing executable allows removal of
the remaining managed files. The shared settings directory survives uninstall.

## Why only two hotkeys ship bound

A global hotkey takes that combination away from *every* application on the desktop, not just
WindowShuttle. `Ctrl+Alt+<letter>` in particular collides with things like Word's insert-©
and IntelliJ's Extract Constant. So WindowShuttle claims as little as it can get away with —
`Swap` and `Undo`, because being unable to undo a bad move is the worst first impression a
window-moving tool can make — and leaves the rest for you to bind yourself.

## The bare right button: verified working, still not the default

That is the usual shape for gesture software, and it does work here — measured, not assumed:
a purpose-built Win32 window logging the messages it actually receives (Win11's menus are
XAML, so counting popup windows proves nothing) produced the full
`WM_RBUTTONDOWN -> WM_RBUTTONUP -> WM_CONTEXTMENU` both with and without WindowShuttle
running, landing pixel-for-pixel on the press point.

It isn't the default because the stakes are lopsided: what you save is one modifier key,
what you bet is the system-wide context menu. If the replay fails on some machine — another
low-level hook eats it, some program only honours real input — the user loses right-click
menus everywhere and will not think to blame a window-moving utility. The capability is
still there for anyone who wants it: record *Send by direction*'s slot as a bare right
button (it is allowed for this action only — the six click-type actions may not take one).

## The Windows key can't be recorded

Windows reclaims that key before the click reaches any application; measured on the author's
machine, at the moment of the click it reads as not held. That is why the recording prompt
names only `Ctrl` / `Alt` / `Shift`: a press with no readable modifier is dropped and no
binding is stored. The one exception is *Send by direction*, whose slot takes a bare button by
design — so the rule is really "a modifier-free press is dropped on the six click-type slots."
The app does not pop a card explaining this — what needed saying is in the prompt, before you
act.

## Mouse gestures have no conflict signal (unlike hotkeys)

`RegisterHotKey` can't bind mouse buttons, so gestures run through a global low-level mouse
hook — a mechanically stricter case than a hotkey. A hotkey's registration succeeds or fails
on the spot, which is why a taken combination shows up red; a mouse hook has no such signal.
Windows never tells WindowShuttle "this gesture is already claimed," so a gesture can
silently collide with another program with neither side noticing. The reminder sits below the action list beside the mouse glyph used for
gesture slots. It stays visible when settings are hidden.
One confirmed collision: `Alt` + right-click is AltSnap's default window-resize gesture.

Within WindowShuttle a gesture belongs to one action. Loading settings gives saved slots
first choice, including slots explicitly cleared by the user. Legacy switches come next,
then factory defaults. Two saved actions claiming the same gesture are resolved in hook
registration order, independent of JSON property order. Only an installable binding can
claim a combination. Recording compares the parsed button and modifiers as well, so a
handwritten `right+control` can be reassigned by recording `Ctrl+Right` on another action.

## The hook thread and its 300 ms budget

The hook itself runs on its own dedicated thread and does one thing — decide whether it
recognises the combination — before returning; the actual window moving happens on another
thread. Windows gives each hook on that chain only 300 ms, and going over it stalls clicks
system-wide, so nothing blocking is ever put on that thread.

## When the "gestures are dead" card appears — and why not more often

The condition is "you are using gestures", not "the foreground changed". The version that
only watched the foreground tested badly: doing nothing but clicking into a password manager
produced an unsolicited offer to restart as administrator, for a window you never meant to
move. The information is useful at exactly one moment — you were just flicking windows and
have now walked into the dead zone. So someone who never uses gestures never sees the card,
and someone who used one in the morning is not reminded of it in the afternoon.

## Why the modifier race can't be widened

By the time the drag reveals what you meant, the button-down has already been delivered —
there is no tolerance to widen. And keyboards are inherently slower to report than mice:
matrix scan plus debounce, and a typical 125 Hz USB polling rate (one report per 8 ms)
against a mouse's 1000 Hz — so even a genuinely simultaneous press usually reaches the
system mouse-first. Confirmed in one real failure here: the button-down arrived with `Ctrl`
still not registered, and that press dragged 721 px, so it was unmistakably a gesture.

## Pointer for the mouse, focus for the keyboard — one rule, two anchors

These are not two rules but one: the referent should be whatever you are pointing at right
now. With your hand on the mouse the pointer *is* the pointing device, and using focus
instead would mean pointing at a browser and watching your editor fly away. With your hand
on the keyboard the pointer is parked wherever you last left it — possibly on another
screen, over another window — and reading it as intent reads an unrelated leftover.
Windows' own `Win+Shift+←/→` and PowerToys FancyZones both act on focus for the keyboard.

## The map follows every move, and a side failure never changes the move

Every window-moving action funnels through `CommandRouter.Executed`. (Identify screens is the
one exception: it moves nothing and calls the overlay directly, so it never reaches the
router.) The main window subscribes there and refreshes the map only when `Commit.Moved > 0`:
a no-op changed nothing, and a display change already refreshes the monitor list. The
subscription runs before the tray's notification subscriber and catches its own failures; the
router also catches a throwing subscriber. A failed notification or map redraw is logged to
`crash.log`, never turned into a failed move. The rescue timer no longer refreshes a second
time.

## Recording ends when the binding lands; the keyboard keeps its focus

The mouse chord recorder clears focus after a capture because the mouse is the input device
and the global hook must be disarmed. The keyboard recorder deliberately differs: clearing
focus would drop a keyboard user back to the top of the window. A successful capture (or a
Delete/Backspace clear) leaves focus on the slot but marks it as no longer listening; the next
key — except Delete/Backspace — goes to the global hotkey or the window, not a second capture.
Clicking the slot again re-arms it. The slot shows a quiet focus ring, not the live recording glow.

Delete and Backspace stay live in that no-longer-listening state. They cannot become a second
capture — the recorder only accepts F1–F24, A–Z and 0–9 as the main key — and the hint above the
action list promises them. Refusing them right after a capture left a binding the user had just
changed their mind about impossible to remove without first discovering a second click.

Recording a hotkey another action already holds moves it to the new action and clears the old slot —
the same rule gestures follow. Without it the config could hold one combination twice, and the action
that wins is the earlier one in registration order (not the slot the user just recorded), so the new
slot would show the "taken by another program" conflict while the key ran a different action.

## One card for every unmovable focused window

`FocusNotMovable` is not just "you have not selected a window": it also covers WindowShuttle's
own window, the desktop/shell, a skipped fullscreen app, and a hung app. The card therefore
says "Can't move that window — click another one" instead of "select a window first";
the latter is false for a fullscreen or hung window the user already selected. The same
neutral line works for every cause; a cause-specific message would require the plan to carry
which cause it hit.

## Full titles for truncated chips

A chip shows at most forty title characters, and several browser windows with the same prefix are
otherwise indistinguishable. Hovering shows the full title, available app and process names, and the Enter hint, wrapped to
420 DIP; the chip's automation name is also set to the full title (the tooltip is the
sighted path). The cap counts text elements rather than UTF-16 code units, so an emoji in a
title is never split in half. The title text is laid out in a Grid column, not a horizontal
StackPanel: a StackPanel measures its children with unlimited width, so TextTrimming never
fires and a long CJK title is cut mid-word by the card's clip instead of ending in an
ellipsis.


## Execution results and recovery

The committer records changed window handles separately from failure counts: a maximized
window can move in the first placement step and fail the second. The router stages pre-move
positions before touching windows, publishes only changed entries, and keeps failed undo
targets. Zero changed windows leave the previous snapshot intact. Atomic replacement avoids
truncating the active snapshot; a pending snapshot survives final-save failure for recovery.
Single-instance initialization waits for either a command sink or actual mutex ownership.
An IPC timeout reports uncertainty without replaying the operation.

## Portable elevated startup and isolated verification

Portable single-file builds can register elevated logon tasks from user-writable locations.
The application no longer enforces protected ownership and ACLs as a prerequisite. Protected
deployment remains recommended: replacing a writable executable also replaces the code the
task runs with elevation. The application does not change directory permissions automatically.
Registration uses Environment.ProcessPath, the requesting user's account and interactive highest
privileges. Readback verifies the requesting user, executable, --tray argument, enabled state and privilege mode
before removing the old Run value or Startup shortcut. Legacy task paths with surrounding quotes are normalized.
UAC refusal retains the old startup mode; registration, removal and readback failures report
their actual stage and details in the notification and crash.log rather than a path-policy error.
The task lookup treats file-not-found and path-not-found results from the task collection as absence. Service, folder and task-definition failures still
leave the startup state unknown.
Startup tests use substituted task operations and temporary directories; the UIA harness uses SettingsStore.HomeOverride.
Release tags enter scripts through environment variables. The shared release policy rejects
published tags and non-increasing versions before publishing; publication jobs are serialized.
The preflight reads every release page, so an older-created release with the highest version
cannot be hidden behind recent drafts or prereleases. An offline regression executes the
workflow's actual preflight against a simulated paginated response.
Startup transition tests drive the real window methods with a simulated startup result, and
acceptance, refusal, timeout and task-operation failure are covered. Registration/readback
regressions use substituted task operations and an in-memory store, plus temporary directories
for shortcut round-trips and retry tests. Actual Task Scheduler reads and writes, consent and a
real logon remain manual checks.

## A corrupt settings file is kept, not replaced

Loading falls back to defaults when settings.json cannot be read or parsed, but the original bytes
are copied to `settings.json.corrupt-<timestamp>` first. The fallback alone was not enough: the
next save (closing the window saves its bounds) would have overwritten the only copy with defaults,
so a hand-edited file with one wrong comma would be gone for good. The backup is best-effort; a
backup that fails must never stop the app from starting.

Saving the window bounds on close is best-effort for the same reason. A failed write (read-only
directory, full disk, a sync client holding the file) is logged to `crash.log` and never stops the
close: an exception escaping `OnClosing` leaves WPF's "is closing" flag set, and that window can no
longer be closed until the process restarts.

## Desktop topology and update checks

Desktop coordinates determine monitor order and numbering. The overview uses one scale for both axes so relative sizes and gaps stay recognizable. Each screen shows its movable window count and, as space allows, resolution, scale, and refresh rate in Hz. The tooltip keeps the Windows display number separate from the position used for moves.

The overview groups windows by executable path on each screen. A browser with many windows takes one entry on each screen where it appears. If Windows denies access to the path, the window still counts and remains available in the expanded list. The overview and expanded rows share local icons by executable path so identical titles from different apps remain distinguishable. Both views fall back to a generic icon when lookup fails. The row owns pointer input even over the icon so the full title and drag gesture work across the entire row.

Each screen fits up to six apps in the available space. A count of the remaining apps keeps the overview free of scrollbars. Selecting a screen opens the full map at that screen. Ctrl+F opens the same view with search focused. Esc clears a query first. With an empty query, Esc or the back button restores the overview.

The expanded map makes room for titles. Adjacent screens in one row with a common top or bottom edge share the available height. A smaller screen with many windows can use extra columns that a high-resolution primary screen would leave empty. For staggered screens, stacks, and grids, the map scales each axis independently to retain positions and gaps.

Each update check downloads a fresh archive for comparison with the release checksum.
The local completion marker only detects interrupted extraction. A single process serializes
checks, bounds the body transfer with cancellation, and performs hashing and extraction off
the UI thread.


## Undo identifies a window instance across tool restarts

An HWND alone can point at a different window later. PID and process creation FILETIME reject
a different process lifetime, but an application can recreate a window without restarting.
Before a user move, WindowIdentityProbe records those process fields and sets a random scalar
property named WindowShuttle.UndoIdentity.v1 on the window if it has none. Repeated moves reuse
the token. The property belongs to that native window and survives WindowShuttle exiting; a
destroyed window's replacement starts without it. The token is scalar data, so it owns no
allocated memory, kernel handle, startup registration, or file to clean up.

The optional Identity field keeps older JSON snapshots readable. Missing or incomplete
identity is never reconstructed from an HWND's current occupant. Those entries, including
pending recovery entries, are retained and skipped. A complete identity that cannot currently
be queried is also deferred. A confirmed replacement is excluded when a successful partial
undo publishes its next snapshot. If nothing can safely move, existing files stay untouched.

Every plan produced by UndoStore.ToPlan requires identity verification. Normal undo windows
use individual SetWindowPos calls instead of a deferred batch; placement checks run before
each step, and correction checks again before writing. The reverse snapshot carries the same
identity, preserving undo-of-undo. Capture failure does not turn a successful user move into
an error; its unverifiable entry cannot later authorize an undo.

Windows offers separate identity and positioning calls, so a target can still be destroyed
between the last check and the native write. These checks narrow that race; they do not make
the operation atomic. The marker is not authentication against a process deliberately
editing another window's properties or the snapshot. UIPI or process query restrictions can
make identity unavailable and therefore reduce undo availability. Downgrading to an older
binary also restores that binary's older HWND-only behavior.

## Dragging a window on the map

The map allocates space before filtering. Duplicate titles are detected across screens before filtering so their app labels stay visible as the query changes. The executable filename is available immediately. A matching app description that arrives later can reveal a row without resetting scroll position. Searching full titles, app names and executable filenames hides unmatched rows without moving the screen cards, so a screen with no matches remains a drop target. Pressing Enter in search focuses a match without taking the user away from the map. A second Enter activates that window.

Pressing anywhere on a row captures the window under the pointer. Crossing another title before reaching the Windows drag threshold cannot change which window moves. A valid destination highlights and shows **Drop here**.

The confirmation dialog reserves a row for its buttons. When the monitor height cap applies, the message scrolls independently so the last line and both choices remain reachable.

## Main window layout

Most moves happen directly in other applications. One map keeps the physical layout recognizable. A single hint below it reads the current **Send by direction** binding. Clearing that gesture replaces the instruction with a prompt to set one. Hover and keyboard focus can highlight relevant screens without changing the hint. Both binding columns use the same **+ Add** label for empty slots.

Fixed headers keep the shortcut and gesture columns identifiable when the list scrolls. One group keeps bindings aligned down the page. Below 760 DIP in height, the action area can fit two groups at 1040 DIP wide or three at 1560 DIP. Each group reserves 260 DIP for the longest measured Russian name, 24 DIP of padding and two 116 DIP binding slots, rounded up to 520 DIP. Below 590 DIP tall, descriptions move to tooltips. The thresholds apply to the action area because opening the settings sidebar reduces its width.

Settings start closed. The upper-right toggle opens a sidebar in wide windows. In narrow windows, settings replace the workspace so translated labels can wrap. Esc returns to the workspace.

The Updates menu in the title bar groups a one-time check with the persistent startup preference. Opening the menu works offline.
