# AGENTS.md

This is the repository-level working agreement for AI coding agents. Read it before changing code. If your tool has its own instruction file, treat it as a pointer to this file, not as a second source of rules.

WindowShuttle is a **Windows-only WPF / .NET 10** tray application that moves windows between monitors. It ships as a single-file executable in x64 and ARM64 portable ZIPs and in a per-user x64 installer. The user-visible docs are `README.md` and `README.zh.md`; the developer docs are `docs/design-notes.md` (why it decided what it decided) and `docs/manual-checks.md` (the checks no machine can automate).

## 1. Read before changing

- **`docs/design-notes.md`** — the measurements and reasoning behind the current behaviour. A surprising constant in the code usually has its justification here; if the file does not mention it, that is a finding, not a licence to invent one.
- **`docs/manual-checks.md`** — what a human still has to do by hand, and **which parts of that file are already covered by an automated test**. Read the section that lists what automation already covers before adding a new manual item.
- **`.github/workflows/ci.yml`** — the real build, test and release gates. A green local build is not a release guarantee.
- **`git status` and `git log`** — the working tree may contain someone else's unfinished work. Never treat it as a clean release tree.
- **The WPF-specific skill**, if available (`wpf-desktop`) — especially its layout, DPI and activation references, before touching anything that renders.

## 2. Build and verify

```bash
dotnet build WindowShuttle.sln -c Debug
dotnet test  tests/WindowShuttle.Core.Tests
```

The application has two in-process self-checks, both wired into `OnStartup` **before** the single-instance mutex, so they never disturb a resident instance and never touch your `settings.json`:

```bash
WindowShuttle.exe --smoke              # construct and lay out every window, then exit
WindowShuttle.exe --shots <directory>  # render every window to PNG: 2 themes x 5 languages; main window at 7 real screen sizes, plus multi-monitor screens-*.png
```

- `--smoke` reports through a marker file at `%TEMP%\windowshuttle-smoke.txt` (`OK`, or the exception). **Judge it by the marker, not by the exit code** — a WPF app started through `Start-Process` can hand back a null `ExitCode`.
- `--shots` is a **local** tool. It is not in CI; the screenshot matrix is too slow for it. `docs/manual-checks.md` documents it as a local-only tool.
- `tools/UiaHarness` is a real UI Automation measurement tool, not a mock: it drives the actual windows and prints measured rects. Use it when a judgement has to be about a real screen.
- **Never run the real global mouse hook or the full-screen topmost overlay on a machine someone is using.** The hook chain is system-wide (a slow link stalls every click on the desktop), and a full-screen always-on-top window that hangs leaves a ghost window that eats clicks until `dwm.exe` is restarted. The two self-check switches never install the hook and never raise the overlay — they only construct and lay out windows — so they are safe to run anywhere.

## 3. Load-bearing invariants

These are the rules the product is built on. Changing one is a product decision, not a refactor — and every one of them is load-bearing in a way that is easy to break silently.

- **One screen numbering: position, left to right (then top to bottom within a column), 1-based.** It is what the map prints, what *Identify screens* flashes, what `--to <n>` takes and what `list` reports as `position`. It is **not** the Windows display-device number, which has no relation to where a screen sits and can be reshuffled by ports, docks and driver reinstalls. The Windows number survives as `index` / `device` and as the `system N` line on each map card.
- **Pointer for the mouse, focus for the keyboard — one rule with two anchors.** A mouse gesture acts on the window under the cursor *as of the press*; hotkeys, the tray menu and the CLI act on the focused window. Do not "unify" these.
- **Undo is exactly one step**, and the automatic off-screen rescue deliberately does **not** take that slot. The rescue is machine-initiated; letting it overwrite the snapshot would destroy the move the user was about to undo. Snapshots record process lifetime and an HWND instance token (`WindowShuttle.UndoIdentity.v1`); undo verifies identity before moving the target to prevent moving recycled window handles.
- **Atomic undo snapshot storage.** Snapshots are staged through `.pending` files to prevent truncation on disk full or crashes, allowing safe recovery on subsequent runs.
- **Portable single-file builds support elevated autostart.** Use the actual executable path (`Environment.ProcessPath`) and an interactive highest-privilege task for the requesting user. Normalize outer quotes when reading legacy task paths. Recommend protected deployment without requiring a particular directory or rejecting user-writable portable locations. Preserve UAC consent, Run/task mutual exclusion, verified task registration/removal and honest failure reporting; never change directory ACLs automatically.
- **A side failure never changes the move.** Notifications and the map redraw are downstream of the result. A throwing subscriber is caught and logged to `crash.log`; it must never turn a completed move into exit code 3, nor take the resident process down. Saving window bounds when the main window closes is best-effort for the same reason: a failed write goes to `crash.log` and must never stop the close.
- **The app is offline unless the user asks otherwise.** The opt-in update check is the only network path. Do not add telemetry, cloud calls or silent background traffic.
- **RTL is set per window, never through `FlowDirectionProperty.OverrideMetadata(typeof(Window), …)`.** That form collides with WPF's own `Window` static constructor and makes the process unable to create *any* window — the app then fails to start at all, including `list` and `--smoke`. See the comment in `App.OnStartup`.
- **The mouse hook runs on its own dedicated thread and has a 300 ms system budget.** Nothing blocking may ever be put on that thread. The move itself happens on the UI thread via `BeginInvoke`.
- **`RegisterHotKey` gives hotkeys a conflict signal; the mouse hook cannot.** That asymmetry is why the gesture slots have no conflict state, and why the app states the cost once in the settings strip instead of pretending the slots are safe.

## 4. Layout, DPI and geometry

- The process is **PerMonitorV2** aware (`app.manifest`). Never assume one DPI for the whole desktop.
- Geometry is **recomputed for the destination, never copied**: sizes are rescaled, maximised stays maximised, minimised restores on the new screen, and a snapped window keeps its half or its quarter. The snap slot is detected geometrically — Windows' own snap-group bookkeeping is out of reach for any third party.
- The action list has **responsive column breakpoints** (`MainWindow.TwoColumnMinWidth` / `ThreeColumnMinWidth`, measured on the action area's own width, not the window's). The thresholds are derived from the width at which the longest action name stops being trimmed into an ellipsis; changing them means re-measuring that boundary, not picking a rounder number.
- The map canvas is pinned `LeftToRight` in both the main window and the identify overlay: it draws where the screens physically are, and mirroring it would make the screen numbers disagree with the desk.
- When you measure anything on this machine, the measuring process must be **DPI-aware** (`SetThreadDpiAwarenessContext(-4)`), or the numbers come back silently divided by the system scale and you will "fix" code that was never broken. Prefer the app's own screenshots and the UIA harness.

## 5. Localization and documentation

- The neutral `Strings.resx` is the **Simplified Chinese** source. Every UI string also exists in the 17 satellite resx files. Add a new key to **all 18** files; never leave a raw key or an empty translation. `StringsCoverageTests` checks key-set completeness and unused keys.
- A user-visible change lands with its documentation **in the same change**. `README.md` / `README.zh.md` are the short version; `docs/design-notes.md` carries the reasoning; `docs/manual-checks.md` carries what still needs hands.
- **Comments explain why, not what.** Do not write drifting line numbers, test counts, release versions or "this round" notes into comments or docs. A comment that names a file, a constant, a threshold or a test must still be true — when the code moves, the comment moves with it or it gets deleted. Do not leave pointers to documents that are not in the repository.
- One XML `<summary>` per member. A second idea about the same member goes in `<remarks>`; a doc block that describes a *different* member belongs on that member.
- The two root READMEs (`README.md` and `README.zh.md`) are line-for-line mirrors. Change one, change the other in the same commit. All 18 supported languages have a README: English is the root `README.md`, Simplified Chinese is `README.zh.md`, and the other 16 live in `docs/i18n/README.<lang>.md` aligned with `repo-facade` standards.

## 6. User data and safety

- Configuration and state live under `%APPDATA%\WindowShuttle` (`settings.json` and its `settings.json.corrupt-<timestamp>` backups, `undo.json`, `undo.json.pending`, `crash.log`, and the `chord-debug.on` / `chord-debug.log` pair). Unpacked updates live under `%LOCALAPPDATA%\WindowShuttle\Updates\<arch>\<version>`, and elevated-startup helper diagnostics under `%LOCALAPPDATA%\WindowShuttle\Startup`. Tests must not edit the user's real settings, startup entries or running instance — `SettingsStore.HomeOverride`, the `IStartupStore` test double and temporary shortcut directories exist for exactly that.
- Repair ordinary startup with `Plain`. Installed copies use HKCU Run and ZIP copies use a current-user Startup shortcut. Repair administrator startup with `Repair` for the interactive `WindowShuttle.Startup.<SID>` task. `WindowShuttle` is the legacy task name. Turning off startup removes this user's entries owned by the app.
- Destructive actions keep their existing confirmation and honest failure reporting. Do not silently swallow an error in a user-triggered flow.
- Do not add a confirmation dialog, extra step or notification unless it removes a demonstrated confusion or risk.

## 7. CI and releases

- The version comes from the git tag. The release workflow injects it into the build; do not maintain a second version number.
- The **SDK** version has exactly one source: `global.json`. CI reads it through `setup-dotnet`'s `global-json-file` — never add a second `dotnet-version`, or local and CI drift apart. Because `global.json` carries a `rollForward`, its `version` must be a **full** version (`10.0.100`, not `10.0` / `10.0.0`): `setup-dotnet` validates it against `/^\d+\.\d+\.[1-9]\d{2,}$/` and fails the job otherwise.
- CI supplies download instructions and GitHub's generated changelog. Use the `release-notes` skill to draft or review version-specific notes using the previous public stable tag and the candidate commit. Deliver paste-ready Markdown. If the maintainer explicitly asks to update a GitHub Release, write the requested body there and read it back by tag.
- The tagged workflow validates all four publish profiles and builds the per-user x64 installer via `tools/build-installer.ps1`. Optional Azure Artifact Signing signs the executables before packaging and the installer before hashing. CI tests installing and uninstalling on x64 and runs the release ZIPs on their native architectures. `tools/package-release.ps1` checks PE architecture, ZIP contents and any required signatures, and produces LF-terminated checksums. CI attests all five payloads, verifies draft uploads, publishes with `make_latest`, and verifies the public downloads.
- `SHA256SUMS.txt` and the file it vouches for sitting on the same page is why the attestation exists — they are not alternatives.
- The publish job runs under the **`release` environment**, which GitHub creates on the first tagged run. Its protection rules live in the repository settings, not in this checkout: a pushed tag publishes immediately unless required reviewers are configured there. Configure that gate on GitHub when the maintainer wants one — the workflow does not need to change either way. Check the environment's actual settings before claiming the gate is active.
- Signing is optional. If the Azure signing variables are configured at repository level, provide `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `ARTIFACT_SIGNING_ENDPOINT`, `ARTIFACT_SIGNING_ACCOUNT`, and `ARTIFACT_SIGNING_PROFILE`, with Azure federation for tags. CI checks every signature before publication and includes the signing status in the release body. See `.desktop-policy.json` for the current unsigned release policy.
- Do not push, create a tag, publish a release or edit published assets without explicit maintainer approval. A local commit is not a release. For a bad published release, forward-fix with a new version; do not overwrite or delete published assets.
- For delivery verification, check the tagged workflow and read back the public release body and asset list. Download into a clean directory, verify `SHA256SUMS.txt` and the build attestations, and smoke the unpacked ZIPs on their native architectures with isolated TEMP/TMP and APPDATA/LOCALAPPDATA. Record which checks ran locally, in hosted CI, or on a separate device. Use the opt-in update entry from a prior version for a manual upgrade check on a dedicated desktop.

## 8. Working with the tree

- Keep the change minimal and match the surrounding style. The code carries a lot of "why" comments; add to that voice rather than replacing it with a summary.
- Separate commits by feature domain. Do not stage unrelated dirty files, generated screenshots, logs, local settings or the user's configuration.
- Do not commit build outputs, screenshots, temporary configs, or anything under `.qoder-credits/`.
- Both installed and ZIP copies store settings under `%APPDATA%\WindowShuttle`. The installer also registers the installed program and adds a Start menu shortcut. Uninstall removes files and registration owned by the installation and preserves application data.

## 9. Definition of done

Before reporting a change as complete:

1. Build and the relevant tests pass, with no new warnings.
2. `--smoke` passes.
3. New or changed strings exist in all 18 resx files, and `StringsCoverageTests` passes.
4. Every comment you touched still describes the code it sits in — including file names, constants and thresholds.
5. The docs that the change contradicts have been updated in the same commit, and the two READMEs still mirror each other.
6. `git diff --check` passes.
7. The report states what was verified, what was not, and whether anything was pushed or released. Never claim a visual, permission-related or release check that was not actually run.
