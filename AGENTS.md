# DeskBox development workflow

## What this repo is

DeskBox is a free, open-source Windows desktop organizer with native-feeling WinUI 3 widgets (file organizer, todos, quick capture, search, weather, music). Stack: C# / WinUI 3, .NET 10 Native AOT, Windows App SDK 2.7, and a Rust native Shell layer; targets Windows 10 21H2+ on x64 and ARM64. Solo-maintained; external PRs are not accepted (see CONTRIBUTING.md).

- `src/DeskBox` — the WinUI 3 application: `Views/`, `ViewModels/`, `Controls/` (incl. `WidgetContents/`), `Services/`, `Models/`, `Contracts/`, `Helpers/`, `Strings/`, `Assets/`.
- `src/DeskBox.Abstractions` — shared widget contracts and wire models; the app references this assembly without duplicate app-side declarations.
- `src/DeskBox.Updater` — direct-release updater helper.
- `native/` — Rust workspace: `deskbox-native` (production `deskbox_native.dll`), `deskbox-thumbnail-proxy`, a test-only audio fixture, and the separate sandboxed QuickJS-NG C module.
- `tests/DeskBox.Tests` — service, policy, and AOT contract tests.
- `scripts/` — build, publish, audit, and memory-measurement PowerShell scripts; `installer/` — x64/ARM64 Inno Setup scripts.
- `docs/architecture/current_architecture.md` — the current-state architecture handoff; read before touching widget architecture.

## Build, test, and run

- After changing application code, first stop any running `DeskBox.exe` whose executable path is under this repository or its configured Debug output directory, then build the affected project, and start a fresh instance from the current Debug build unless the user explicitly asks not to restart it. Stopping before the build avoids locking the output executable. A running instance can also make the build silently skip writing its output while still reporting zero errors, so a successful build is only proven by the canonical `DeskBox.dll` write time being newer than the build start (the exe host is a fixed stub). Use `scripts/start-debug.ps1 -Build` for the stop/build/freshness-check/restart gate; it defaults to an isolated development data root. An installed copy under `C:\Program Files\DeskBox` can hold the production single-instance lock when using `-UseProductionData` — stop it by executable path, possibly twice.
- The canonical local development executable is `E:\DeskBox-debug\DeskBox.exe`. `Directory.Build.props` puts the runnable Debug payload in the sibling `DeskBox-debug` directory, without platform/TFM/RID suffixes; `DeskBoxDebugOutputDirectory` can override that location. Project-reference and test build outputs stay separate, and explicit output/artifacts overrides are honored.
- Debug restore/build: `dotnet restore .\DeskBox.sln -p:Platform=x64` then `dotnet build .\src\DeskBox\DeskBox.csproj --configuration Debug --no-restore -p:Platform=x64`.
- After starting DeskBox, verify that exactly the intended Debug build is running and report the executable path.
- Do not launch DeskBox from `Output`, `artifacts`, `.artifacts`, or `src/DeskBox/AppPackages` unless the user explicitly requests testing a packaged or published build.
- Preserve unrelated user changes and release artifacts. Ask before deleting material output directories or installer packages unless the user explicitly authorizes their removal.
- DeskBox is a packaged Windows application. Do not first run its tests with the default `AnyCPU` platform: MSIX packaging rejects a processor-neutral app-host executable. Run the test suite directly with `dotnet test .\tests\DeskBox.Tests\DeskBox.Tests.csproj --no-restore --verbosity:minimal -p:Platform=x64` (add `-p:RuntimeIdentifier=win-x64` when using architecture-specific restored assets). A test run only counts as green when the passed count equals the total count — an aborted run also prints `失败: 0`.
- For Release publishing, always specify a matching platform and runtime identifier from the start: `-p:Platform=x64 -p:RuntimeIdentifier=win-x64` for x64, or `-p:Platform=ARM64 -p:RuntimeIdentifier=win-arm64` for ARM64. The shipped direct installers must be fully offline-capable: the retail AOT publish (`scripts/publish-aot-retail.ps1`) sets `SelfContained=true` and `WindowsAppSDKSelfContained=true`, and ISCC is always invoked with `/DDeskBoxNativeAot=1 /DDeskBoxBundledRuntime=1`, so the package carries its private runtime and never downloads anything at install time. Never switch the direct channel to a download-based dependency flow; the download page in `installer/DeskBox.Dependencies.iss` is only compiled in when `DeskBoxBundledRuntime=0` and is not a shipped configuration.
- The explicit architecture rules above apply to tests and Release publishing. Continue using `E:\DeskBox-debug` for the normal local Debug restart workflow; building a different architecture replaces that directory's current runnable payload.
- Retail packages must be produced by `scripts\publish-aot-retail.ps1 -Platform x64|ARM64`; never replace it with a bare `dotnet publish` — the installer requires the generated `DeskBox.InstallManifest.txt` to safely remove files from older payloads.

## Native AOT and Rust constraints

- Retail Native AOT publishing sets `PublishAot=true` and requires `-p:DeskBoxRustNative=true` (the build fails otherwise), because `deskbox_native.dll` owns the shortcut, Explorer-shell launch, Quick Access, music-volume, and exact Recycle Bin recovery paths.
- Ordinary JIT (non-AOT) Debug runs keep the established C# implementations as the default oracle; the Rust layer is exercised by AOT builds and the `scripts/run-aot-*.ps1` smoke scripts, with matching `App.Aot*.cs` smoke partials in the app project.
- The production Rust module is frozen at ABI 2, capability mask 511, ten exports; panic must never cross the C ABI. Contracts: `docs/architecture/*-native-abi-*.md` and `native/README.md`.

## Architecture boundaries

- New feature widgets must follow the shared content-window path: `WidgetKind -> WidgetRegistry -> WidgetContentDescriptor -> WidgetContentFactory / IWidgetContentProvider -> IWidgetContent -> ContentWidgetWindow -> WidgetManager`. QuickCapture also runs through this unified host; the legacy `WidgetWindow` and dedicated `QuickCaptureWidgetWindow` hosts are removed.
- Widget kinds are `File`, `QuickCapture`, `Weather`, `Todo`, `Music`, `Search`, `Glance`, `Pomodoro`, `Custom`, `Clipboard` (plus planned `Tags`/`SystemMonitor` placeholders). Do not reintroduce the legacy `Productivity` kind into active creation paths. Reuse `WidgetShell` / `WidgetShellContentHost` for shared shell, menu, and lifecycle behavior.
- `docs/architecture/[重要勿删]widget_zorder_lifecycle.md` is explicitly marked do-not-delete; consult it before changing widget z-order or desktop-layer window lifecycle code.

## Conventions

- Localization lives in thirteen JSON files under `src/DeskBox/Strings` (`en-US.json`, `zh-CN.json`, `zh-TW.json`, `ja-JP.json`, `de-DE.json`, `fr-FR.json`, `es-ES.json`, `pt-BR.json`, `ru-RU.json`, `ar-SA.json`, `hi-IN.json`, `bn-BD.json`, `ko-KR.json`). All thirteen must keep identical resource-key and formatting-placeholder coverage — add every new string to all of them.
- `Nullable` is enabled; TFM is `net10.0-windows10.0.22621.0`; only x64/ARM64 platforms exist. The .NET SDK is pinned by `global.json` and the Rust toolchain by `rust-toolchain.toml`.
- NuGet lock files are enabled via `Directory.Build.props`; AOT builds use a separate `packages.aot.lock.json`.
- Windows 10 is the validated compatibility floor: unsupported materials, rounded corners, and some animations fall back there, so keep behavior working against that floor.

- When adding a project under `src/`, always: add it to `DeskBox.sln` (CI restores the solution), commit BOTH `packages.lock.json` and `packages.aot.lock.json` (the AOT lock only regenerates under an AOT-profiled restore), and re-run `scripts/publish-aot-audit.ps1` after XAML or csproj changes — the retail pipeline has no WMC1510 count assertions, so audit drift accumulates silently otherwise (see docs/architecture/pluginization-roadmap.md §16.3).
- When the root cause you diagnosed calls for a deeper fix than the one you are about to implement (a bolt-on guard around a broken mechanism), stop and present the trade-off — root cause, shallow fix with its debt, root fix with its cost — and let the user decide. Never silently choose the shallow path to save time or tokens; an emergency hotfix is allowed only with an explicit debt record in the handoff.
- New commits and PRs in this fork use the maintainer's GitHub identity (`beici <28751237+beici@users.noreply.github.com>`). Preserve the original authors and commit identities of imported upstream history. Do not add `Co-Authored-By` trailers, `Generated with` lines, or any assistant/tool attribution to commit messages, PR bodies, or code comments. The tracked `.githooks/commit-msg` hook rejects attribution trailers locally, and the CI `Commit message attribution check` fails the PR. On a fresh clone, configure the identity with `git config user.name beici` and `git config user.email 28751237+beici@users.noreply.github.com`, then activate the hooks with `git config core.hooksPath .githooks`.
