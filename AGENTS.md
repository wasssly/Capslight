# AGENTS.md

## Project Guidelines

These instructions apply to the entire repository.

Capslight is a Windows desktop app: a Dynamic Island-style "island" at the top of the screen (music, notifications, timers, clipboard, shelf). Keep the existing architecture, behavior, UI style, and project conventions unless the user explicitly asks to change them.

## Project Stack

- Target framework: .NET 8 for Windows (`net8.0-windows10.0.19041.0`).
- UI: WPF, no UI framework. Motion is built on the project's own springs (`Core/Spring`).
- Audio: NAudio (Core Audio, WASAPI loopback for the spectrum).
- Icons: Phosphor, drawn by `IconView`; the Inter font is embedded.
- Settings: `AppSettings`, stored as `%APPDATA%\Capslight\settings.json`.
- Logging: `Log` writes one file per launch to `%LOCALAPPDATA%\Capslight\Logs`.
- Releases: GitHub Actions on a `v*` tag; the notification access package (`packaging/`, `scripts/`) is part of the release.

Do not change the target framework, the audio library, or add a NuGet package unless the task explicitly requires it.

## Project Conventions

- **Activities.** A module derives from `IslandActivity`, is registered in `App.OnStartup`, and switched on and off by `ModuleController`. Priorities and the rest of the layout are described in `docs/ARCHITECTURE.md`.
- **Localization.** Every user-visible string goes through `Loc.T` and has both an English and a Russian entry in `Core/Loc.cs`. Do not hard-code UI text.
- **Settings.** A new option gets a default that keeps the old behavior, and a row on the matching page of `Menu/IslandSettingsView`. Settings apply instantly, without a restart.
- **Logging.** Use `Log.Write` for anything that helps diagnose a problem on another machine. The log is how users report problems, so never write personal content to it (message texts, clipboard, file names); log sizes and identifiers instead.
- **Language.** Code comments and documentation in `docs/` and the READMEs are written in Russian, like the existing code. Commit messages are English (see Git).

---

# 1. General Development Rules

- Understand the existing code before modifying it.
- Make the smallest reasonable change that solves the requested problem.
- Do not refactor unrelated code.
- Do not redesign existing architecture unless explicitly requested or clearly required.
- Do not rename classes, methods, properties, fields, files, or namespaces without a reason.
- Do not introduce unnecessary abstractions, wrappers, helpers, or dependencies.
- Preserve existing behavior unless the requested change requires otherwise.
- Do not remove existing functionality just because it appears unused without confirming that it is safe to remove.
- Avoid speculative improvements that were not requested.
- Prefer simple, readable solutions over clever solutions.
- Follow the existing coding style of the project.
- Keep changes focused on the requested task.

If a task can be solved without changing unrelated code, do not change unrelated code.

---

# 2. Comments

Comments must be concise, meaningful, and useful.

## Main Rule

Comments should explain **WHY**, not **WHAT**.

Do not write a comment when the code, method name, variable name, or surrounding context already makes the behavior obvious.

### Good

```csharp
// Keep the previous value when loading a configuration created by an older version.
```

### Bad

```csharp
// Check if the setting exists.
if (settings.ContainsKey(key))
{
    // Get the setting.
    var value = settings[key];
}
```

The second example simply describes what the code already says.

---

## 2.1 When Comments Are Appropriate

Add a comment when it explains something that would otherwise be difficult to understand, such as:

- why a workaround is required;
- a Windows, WPF, .NET, or third-party library limitation;
- unusual API behavior;
- threading requirements;
- Dispatcher usage;
- race conditions;
- backwards compatibility;
- an important ordering requirement;
- a non-obvious architectural decision;
- a known platform-specific issue;
- a known limitation;
- a subtle side effect;
- why apparently unnecessary code must remain.

Example:

```csharp
// Dispatcher is required here because the callback may arrive on a background thread.
```

---

## 2.2 When Comments Are NOT Appropriate

Do not add comments for:

- simple assignments;
- simple `if`/`else` statements;
- null checks;
- simple loops;
- obvious method calls;
- property declarations;
- getters/setters;
- standard event handlers;
- simple validation;
- obvious UI operations;
- straightforward file operations;
- obvious conversions;
- code that is already self-explanatory.

Do not comment every step of a method.

---

## 2.3 Comment Length

Prefer one short sentence.

A comment is normally 1-2 short lines. A third line is allowed only when the reason is not obvious from the code (a threading race, a rendering quirk, a constraint of an external service), never to describe what the code does.

A comment must never exceed 3 lines, and no line should be longer than about 120 characters. If it needs more than that to explain, the explanation belongs in a commit message or design note, not inline in the source file.

Avoid large explanatory paragraphs inside source files.

Do not write comments that explain an entire method line by line.

Bad:

```csharp
// First we check whether the player is currently playing.
// Then we get the current track.
// After that we check whether the track exists.
// If it exists, we update the UI.
// Finally, we refresh the controls.
```

If the code is understandable without these comments, remove them.

Prefer a single comment only when necessary:

```csharp
// Update the UI on the Dispatcher because watcher callbacks run off the UI thread.
```

---

## 2.4 Existing Comments

When modifying existing code:

- check whether nearby comments are still accurate;
- update outdated comments;
- remove comments that no longer provide useful information;
- do not preserve a comment merely because it already exists;
- do not add a new comment just because code was changed.

Never mechanically add comments to every modified block.

---

## 2.5 XML Documentation

Do not add `///` documentation to every class, method, or property.

Use XML documentation only when it provides meaningful value, primarily for:

- public APIs;
- reusable components;
- complex public methods;
- non-obvious contracts.

Avoid XML documentation that merely repeats the name of the member.

---

## 2.6 Comment Style

Keep comments:

- short;
- precise;
- technically accurate;
- neutral;
- consistent with the existing project.

Do not write comments as essays.

Do not use comments to compensate for unclear naming when better naming would solve the problem.

Prefer clear code over explanatory comments.

---

# 3. Code Quality

Prefer:

- clear naming;
- small focused methods;
- existing project patterns;
- minimal dependencies;
- straightforward control flow;
- predictable behavior.

Avoid:

- unnecessary abstractions;
- premature optimization;
- duplicated logic;
- dead code;
- unused variables;
- unnecessary comments;
- unnecessary logging;
- unnecessary exception handling;
- overly complex solutions.

Do not introduce a new library when the existing framework or project code can reasonably solve the problem.

---

# 4. WPF and UI

Capslight is a WPF desktop application.

When working with WPF:

- preserve the existing UI architecture;
- follow the existing XAML styling conventions;
- avoid introducing a different UI pattern without a reason;
- keep UI updates on the UI thread;
- use `Dispatcher` where required;
- do not block the UI thread with long-running operations;
- preserve existing animations and visual behavior unless explicitly asked to change them;
- avoid unnecessary changes to unrelated XAML.

When changing UI behavior, check both XAML and the corresponding code-behind or view-model logic where applicable.

When changing visible UI behavior, verify both the default state and the relevant interaction states, such as hover, press, drag, the collapsed and expanded island, the bubble, several monitors, and high-DPI scaling when applicable.

---

# 5. Async and Threading

Be careful with:

- `async`/`await`;
- background tasks;
- Dispatcher usage;
- cancellation;
- fire-and-forget operations;
- application shutdown;
- Win32, WinRT, and timer callbacks;
- concurrent state changes.

Do not introduce `.Result` or `.Wait()` on operations that may execute asynchronously on the UI thread unless there is a specific reason.

Do not silently convert asynchronous code into synchronous code.

If a threading decision is non-obvious, a short comment explaining WHY is appropriate.

---

# 6. Error Handling

Do not add broad exception handling without a reason.

Avoid:

```csharp
try
{
    ...
}
catch
{
}
```

Never silently swallow exceptions unless there is a documented and intentional reason.

When an exception is intentionally ignored, explain the reason briefly.

Prefer handling failures at the appropriate boundary rather than adding `try/catch` blocks everywhere.

Background watchers (notifications, players, devices) are best-effort: they may skip a failure so the island keeps working, but the failure goes to `Log.Write(ex, context)` instead of being swallowed silently.

---

# 7. Configuration and Compatibility

Be careful when modifying:

- application settings (`AppSettings`, `settings.json`);
- saved user data: the clipboard history and the shelf under `%LOCALAPPDATA%\Capslight`;
- the release workflow and the packaging files;
- data formats.

Preserve backwards compatibility when existing users may have data created by older versions.

If compatibility logic is non-obvious, document the reason with a short comment.

When a change adds, removes, or alters a network request to an external host (new service, new domain, changed data sent), update the privacy notes in `README.md`, `README.en.md`, and the matching settings text in the same change.

---

# 8. Packaging and Releases

Capslight has a built-in updater and no installer. A release is a single `Capslight.exe` plus the notification access package, built by `.github/workflows/build.yml` on a `v*` tag.

When modifying packaging or release functionality:

- the name, publisher, and application id in `packaging/AppxManifest.xml` and `src/Capslight/app.manifest` must stay identical; CI checks this;
- keep `scripts/` and `packaging/` consistent with `docs/NOTIFICATIONS.md`;
- do not change the release workflow unless the task requires it.

## Versioning

Capslight uses `X.Y.Z` (SemVer). The Git tag determines the release version, including any beta suffix.

Do not change the version number (`<Version>` in `src/Capslight/Capslight.csproj`) unless the user asks for it.

## Changelog

`changelog.json` is the single source of the changelog; there is no `CHANGELOG.md`. It uses the same structure and version calculation as Lumisense: a list of entries `{ "changes": [ { "type", "text" } ] }` with an optional `date`; the version number is not stored in the file but calculated from the meaning of the change text (base `1.0.0` for the oldest entry), and the release notes come from the newest entry. `tools/Prepare-Changelog.ps1` validates the file. The changelog stays empty until the first release. Do not add entries unless the user asks for it.

## Design

The look follows the Dynamic Island on iPhone and is described in `docs/DESIGN.md`: pure black body without a border, continuous corners (`SmoothShape`), two soft shadows, spring motion with a slight jelly deformation and a metaball bridge to the bubble. Do not bring back a border or colored glow around the island, and do not use Apple fonts or symbols (Inter and Phosphor only). The shape math in `Core/ShapeMath.cs` has no WPF dependencies on purpose so it can be tested outside the app.

## Theme

The island has four looks (`IslandLook`: black, white, wallpaper colour, album art colour). In code every text, icon and translucent-fill colour comes from `Theme.Ink(alpha)`, text on a filled Ink shape uses `Theme.InkInverse`, and the island body is `Theme.Body` (assigned in `MainWindow`'s constructor). These are shared mutable brushes: the theme changes their colour in place, so never freeze them, never copy them into a `Frozen(...)` brush, never put them in a dependency property default (WPF freezes defaults; resolve `Fill ?? Theme.Ink()` at draw time) and never put them into a `ResourceDictionary` (WPF freezes brushes stored there, which once crashed startup with "Cannot animate the Color property ... frozen"). In XAML use `{DynamicResource Ink}` / `{DynamicResource Ink1F}` (Ink plus the two hex digits of the alpha, only the alphas listed in `Theme.XamlAlphas`); `Theme.Publish` stores frozen copies under those keys and replaces them on every theme change. Do not hard-code white or black for ink, do not use `StaticResource` for these keys, and do not put a `DynamicResource` inside an inline brush or gradient in a style (WPF cannot freeze it).

## Settings

The settings screen (`src/Capslight/Menu/IslandSettingsView*.cs`) is split into partial files: the shell and navigation, `.Pages.cs` (one `Build…` method per page), `.Rows.cs` (row builders such as `ToggleRow`) and `.Search.cs` (the search box). Every setting also gets a line in `Menu/SettingsIndex.cs` (title key, page, synonyms), otherwise search will not find it. Keep each setting in exactly one place: a module's enable switch is the first row of its own page, and its other options are hidden while it is off. New strings go to `Core/Loc.cs` in both languages.

## Updates

Capslight updates itself from the single `Capslight.exe` of a GitHub release (`src/Capslight/Services/Updates/`, described in `docs/UPDATES.md`). Do not add Velopack, MSI or an installer. `UpdateCore` has no UI or logging dependencies on purpose; keep it that way. A downloaded file must never be installed without a matching SHA-256 from the release, and downloads are accepted only from this repository's release URLs on github.com.

---

# 9. Git

## Commit Language

All commit messages must be written in **English**.

Do not mix Russian and English in commit messages.

---

## Commit Format

Use:

```text
type: short description
```

Allowed types:

- `feat` — new functionality
- `fix` — bug fix
- `refactor` — code restructuring without behavior change
- `perf` — performance improvement
- `ui` — UI or visual changes
- `docs` — documentation changes
- `build` — build, packaging, or release changes
- `test` — tests
- `chore` — maintenance

Examples:

```text
feat: add alarms tab to the home panel
fix: keep the title centered when the island resizes
ui: improve notification card layout
refactor: simplify toast routing
perf: reduce startup time
build: update release workflow
docs: update README
```

---

## Commit Message Style

Commit messages must be short and specific.

Describe the actual change, not the entire implementation process.

Good:

```text
feat: add a window list to the home panel
```

Bad:

```text
feat: implement a comprehensive window management system with switching, closing, icons, and improved state handling
```

Good:

```text
fix: ignore stale position after a seek
```

Bad:

```text
fix: fixed the issue where sometimes the progress bar could jump back to the previous position after the user seeked a track in a local player
```

Do not use vague messages such as:

```text
update
changes
fixes
work
stuff
minor changes
```

---

## Commit Body

The subject line is enough for most commits. Add a body only when the reason for the change is not obvious from the subject.

The body is one or two short sentences (about 25 words at most) after a blank line. It says why the change was made, not how.

Do not list changed files, repeat the subject, or retell the implementation.

Good:

```text
fix: ignore stale position after a seek

Lumisense applies a seek after its slider already reported the old value, so the progress bar jumped back.
```

Bad:

```text
fix: ignore stale position after a seek

Added a seek hold to MusicService, wrapped both position readers in AcceptAfterSeek, and changed the Lumisense remote to click the bar through SendInput.
```

---

## Commit Scope

Prefer one logical change per commit.

Do not combine unrelated changes into one commit.

Several modified files may belong to the same commit if they are part of the same logical change.

Do not create a commit automatically unless the user explicitly asks for a commit.

Before creating a commit, inspect the actual diff and write the commit message based on what was changed.

---

## Commit Signatures and Trailers

Do not sign commits: no GPG or SSH signature, no `-S`, no `commit.gpgsign`. If the environment signs by default, create commits with `--no-gpg-sign`. A signature made with a tool's own key shows as "Unverified" on GitHub.

Do not add `Signed-off-by`, `Co-Authored-By`, `Claude-Session`, "Generated with ..." or any other attribution or trailer lines to commit messages or pull request descriptions.

Commits are authored and committed as the repository owner.

---

# 10. Git Changes

Do not modify files unrelated to the requested task.

Do not automatically reformat the entire project.

Do not automatically reorder unrelated code.

Do not change line endings or formatting across unrelated files.

Avoid generating large diffs for small changes.

A small task should normally produce a small, focused diff.

---

For Windows-specific changes, verify the project on Windows when possible. Run restore and build (`dotnet build Capslight.sln -c Release`), run `dotnet run --project tests/Capslight.Tests -c Release --no-build` and manually check the affected UI behavior.

The pre-commit hook in `.githooks` builds the solution before every commit. Enable it once with `git config core.hooksPath .githooks`.

---

# 11. Before Finishing a Task

Before considering a task complete:

1. Review the changes.
2. Check for unintended modifications.
3. Remove unnecessary comments.
4. Check that existing comments still match the code.
5. Check for obvious code duplication introduced by the change.
6. Build the project when practical.
7. Fix compilation errors caused by the change.
8. Do not make unrelated improvements merely because they were noticed.

---

# 12. Final Response

When reporting completed work:

- be concise;
- summarize what changed;
- mention important files when useful;
- mention build/test status;
- mention any remaining issue that could not be verified.

Do not provide a long essay about simple changes.

For a straightforward task, a short summary is preferred.

If you notice issues or opportunities while working, end the reply with a list of all incidental findings.
Use one line per item, pairing the observation with a concrete suggestion. Include bugs, waste, unclear wording,
and ideas for improvements or additions. Report unrelated findings without implementing them unless asked.

---

# 13. Priority

When instructions conflict, follow this priority:

1. Explicit user request.
2. Safety and platform requirements.
3. Existing project behavior and architecture.
4. This `AGENTS.md`.
5. General coding conventions.

Do not interpret these guidelines as a reason to avoid making requested changes.

The goal is simple, maintainable, production-quality code with focused changes, useful comments, and concise Git history.
