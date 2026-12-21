# UnoTerminal

A terminal library for Uno Platform: a FE control that renders a terminal and turns keyboard and mouse input into terminal input, without
owning how the terminal session is transported. Product decisions live in `UnoTerminal Product.md`; implementation detail lives in
`UnoTerminal Technical Notes.md`.

## Layout and dependency direction

- `src/UnoTerminal.Contracts` — `net10.0`, boundary types only (`ITerminalTransport`, `TerminalSize`). Zero Uno, XTerm.NET, or Porta
  references. Every transport implementer references only this project.
- `src/UnoTerminal.FE` — the Uno library (layers 2 and 3: parser/screen buffer via XTerm.NET, rendering, input translation). Multi-targets
  `net10.0-desktop` plus `net10.0-windows10.0.26100.0` with `Skia` in `UnoFeatures` on Windows hosts only (the `windows10.0` TFM is
  conditioned on the host OS so Linux builds cover the desktop TFM only).
- `src/UnoTerminal.Demo` — UnoSingleProject Skia desktop demo app. The Porta.Pty transport adapter (`Transport/PortaTerminalTransport.cs`)
  lives here, not in FE.
- `tests/UnoTerminal.Tests` — `net10.0` xUnit tests. The Uno-free FE engine sources (`Engine/`, `Input/`) are linked directly so tests run
  without an Uno runtime; the fake in-memory transport lives here.

## Build and test

- Build: `dotnet build UnoTerminal.slnx`
- Test: `dotnet test tests/UnoTerminal.Tests/UnoTerminal.Tests.csproj`
- Run demo: `dotnet run --project src/UnoTerminal.Demo/UnoTerminal.Demo.csproj`
- `global.json` pins Uno.Sdk 7.0.22. Package versions are centralized in `Directory.Packages.props`.

Do not do manual UI testing with XTest or App MCP unless user gives instruction to do so.

App MCP does not work with the terminal control.

## Layering rules

- FE has no OS integration and no PTY/SSH dependency. The host app owns spawn, lifecycle, and exit. The FE boundary is one interface,
  `ITerminalTransport`, attached with a single `AttachTransport` call.
- `AttachTransport` throws if a transport is already attached, subscribes, and pushes the current size synchronously. Hosts attach first,
  then spawn using the size the transport recorded. `DetachTransport` unsubscribes and never disposes the transport.
- Transport implementations must be thread-safe and non-blocking in `Write` (replies are raised during parsing on the read thread, input
  on the UI thread); enqueue internally and own a write pump.
- `Engine/TerminalEngine.cs` and `Input/` are the Uno-free core: XTerm.NET ownership, transport attach/detach, window-info replies,
  clipboard-write bridging, and the pure key-encoding table. Keep Uno types out of these files so the tests stay linked and runnable.
- `TerminalControl` is the thin Uno shell over the engine. One shared `TerminalRenderer.Draw(SKCanvas, ...)` serves both hosts:
  `SKCanvasElement.RenderOverride` on Skia desktop, `SKXamlCanvas.PaintSurface` on WASDK (`#if WASDK`). Keep the per-target surface minimal.
  WASDK consumers must set `<UnoEnableSkiaOnWinAppSdk>true</UnoEnableSkiaOnWinAppSdk>` and list `Skia` in `UnoFeatures`.
- Measure cell metrics from the actual monospace font (never assume them, never inherit a proportional UI font). Publish device-pixel cell
  size to the emulator and answer `CSI 14t/16t` from the grid (cols/rows x cell pixels), never from control bounds. On font/zoom/DPI change,
  update metrics and call `NotifyTextAreaPixelsChanged()` even when cols/rows are unchanged.
- Graphics stay disabled until stage 3 (`SixelEnabled = false`, `KittyGraphicsEnabled = false`): XTerm.NET decodes them whether or not the
  renderer draws them, so advertising without drawing silently degrades apps.

## Input rules (Uno keyboard traps)

- Partition strictly: control/special/chord keys are owned by `KeyDown`, printable and IME-committed text by `CharacterReceived`.
  `CharacterReceived` fires regardless of `KeyDown` `Handled`, so guard it against control characters and active Ctrl/Alt chords to avoid
  double-sends. IME is commit-only (no pre-edit display).
- Mark consumed keys handled at the terminal so root-level focus navigation (Tab/arrows) is suppressed; host apps must not intercept
  terminal keys in ancestor `PreviewKeyDown` tunnel handlers, which run first.
- Keyboard accelerators run before the target's `KeyDown` and win silently. Phase 1 intercepts only clipboard paste chords (Ctrl+Shift+V,
  Shift+Insert) while the terminal has focus; plain Ctrl+C and Ctrl+V always go to the app (`\x03` / `\x16`), so apps binding Ctrl+V to read
  the host clipboard themselves (text or image) receive it. App clipboard reads via OSC 52 / Kitty OSC 5522 are answered per requested
  MIME type, and every deferred read is completed exactly once (data, or a null decline). On macOS only, plain Command+V pastes and plain
  Command+C copies an active selection (no-op otherwise, never `\x03`); no other Command combinations are intercepted. Pasting an image-only
  clipboard as a temp-file path is opt-in via `EnableImageFilePaste` (default off) because it writes files; the FE otherwise makes no syscalls.
- Clipboard reads are async while key handlers are sync: run them as owned background work (`_pasteTask`) with cancellation on detach. No
  `async void` in the FE, no fire-and-forget discards.
- Mouse (phase 1): click focuses; wheel scrolls scrollback in the normal buffer and forwards arrow keys in the alternate buffer. App mouse
  reporting, local selection/copy, Kitty keyboard encoding, links, zoom, and find are stage 2/3 (see the technical notes).

## Rendering and threading

- The transport read loop writes into the parser off the UI thread while Skia reads buffer lines on the UI thread. Coalesce invalidations
  (~30 fps throttle in `TerminalControl`) and marshal to the dispatcher; never redraw per output chunk. Draw style runs, not individual
  cells, and cache `SKFont`/`SKPaint` per style in `TerminalRenderer`.
- Wide characters and grapheme clusters: a `Width = 2` cell holds the whole cluster; skip `Width = 0` continuations but allocate both
  columns when drawing.

## Conventions

- `README.md` is the public, user-facing GitHub landing page. Keep it focused
  on what the library offers, supported platforms, current user-visible
  capabilities and limitations, and a concise getting-started example.
  Treat it as an overview and introduction, not an implementation guide.
- Keep implementation details, internal architecture, exhaustive API
  documentation, and contributor instructions out of `README.md`. Put product
  decisions in `UnoTerminal Product.md` and implementation details in
  `UnoTerminal Technical Notes.md`; avoid duplicating those documents in the
  README.
- Keep markdown lines at or under 150 characters.
- No comments that restate code or leak revision history; deliver final state only.
- Do not stage/unstage git changes unless explicitly requested.

## Reference projects

You may read these for reference
- /mnt/Data/Codes/.GitHubClone/uno/ Uno Platform clone
- /mnt/Data/Codes/.GitHubClone/opencode/ OpenCode clone
