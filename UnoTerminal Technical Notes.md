# Uno Terminal Technical Notes

Implementation detail for Uno Terminal. Product decisions live in
[UnoTerminal Product.md](./UnoTerminal%20Product.md); this file owns
everything below that line.

## Layer 1 <-> 2 contract

The FE does not expose loose events for hosts to wire by hand (a
forgotten subscription fails silently as a dead terminal, and every
host would re-implement the same ordering rules). Instead the boundary
is one interface, `ITerminalTransport`, attached to the control in a
single call. The host owns the pump loop behind it.

```csharp
public interface ITerminalTransport
{
    // Process -> FE, raised on the transport's read thread.
    event Action<ReadOnlyMemory<byte>>? OutputReceived;

    // FE -> process: user input and terminal-generated replies
    // (cursor reports, device attributes, capability answers) travel
    // this same path. Implementations must be thread-safe (replies are
    // raised during parsing on the read thread, input on the UI
    // thread) and must not block: enqueue internally; the adapter
    // owns the write pump.
    void Write(ReadOnlySpan<byte> data);

    // FE -> transport, on every grid resize, including on attach.
    void Resize(TerminalSize size);

    event Action? Closed;
}
```

- XTerm.NET decodes UTF-8 statefully across `Write` calls, so a
  multi-byte character split between reads is safe; prefer the
  `ReadOnlySpan<byte>` overload when feeding it from `OutputReceived`.
- **Attach sequence:** `AttachTransport(transport)` throws if a
  transport is already attached, subscribes, and pushes the current
  size synchronously. The host therefore attaches first, then spawns
  using the size the transport just recorded — the process never draws
  at a default 80x24 and reflows. `DetachTransport()` unsubscribes and
  does not dispose the transport (the host owns it).
- **Lifecycle is host-side:** spawn parameters, cwd, environment, and
  process exit (exit code, kill) never enter the FE or the interface.
  `Closed` is informational for the FE; the host decides what exit
  means in the UI. The Avalonia sibling's
  `AttachConnection(IPtyConnection)` is the shape precedent.
- The host pump (reader loop -> `OutputReceived`, queued writer for
  `Write`) provides backpressure and cancellation; the FE itself
  starts no read threads. A stream-pair API was rejected because it
  would make the FE own that pump.

### UnoTerminal.Contracts

The interface lives in its own project, `UnoTerminal.Contracts`,
referenced by both the FE and every transport implementer. It holds
only types that cross the boundary and are needed by both sides, with
zero Uno, XTerm.NET, or Porta references, targeting net10.0:

- `ITerminalTransport` (above)
- `TerminalSize` — a small readonly struct `(Cols, Rows)`, so resize
  plumbing carries no loose int pairs

Deliberately excluded, because they belong elsewhere:

- The control, fonts, colors, and brushes — Uno types in
  `UnoTerminal.FE`.
- XTerm.NET types (`Terminal`, `TerminalOptions`) — referencing them
  here would force every transport implementer to pull in XTerm.NET.
- Process lifecycle members — host-side, above.
- Event-args types — plain `Action<...>` delegates need none.

This placement is what keeps a backend adapter (e.g. CodeKitchen's
Platform layer, a future SSH adapter) able to implement the transport
without referencing the Uno UI library. The Porta.Pty adapter is a
small translation between `IPtyConnection`'s two streams and the
interface, living in the Demo/CodeKitchen. A fake in-memory transport
for tests/demo use belongs in the test project or Demo, not shipped
in Contracts.

## Libraries (current state)

- **XTerm.NET** (tomlm/XTerm.NET): headless parser + buffer, targets
  net10.0. Current API: `Terminal.Write(ReadOnlySpan<byte>)`,
  `GenerateKeyInput`, `GenerateCharInput`, `GenerateMouseEvent`,
  `GenerateFocusEvent`, `DataReceived` event, `Terminal` is
  `IDisposable`, `TerminalOptions` is snapshotted at construction.
  Subscribe to `TitleChanged`, `BellRang`, `Resized`, `BufferChanged`
  as needed; answer `WindowInfoRequested` and handle `ClipboardReadRequested`
  (OSC 52).
- **Porta.Pty** (tomlm/Porta.Pty): targets net10.0, `IPtyConnection`
  exposes `ReaderStream`/`WriterStream`/`Resize`/`ProcessExited`;
  interop is source-generated and it ships a NativeAOT smoke test.
- Both are consumable from net11.0 apps (CodeKitchen, UnoVibe).
  Porta.Pty's AOT support is documented.

## Rendering hosts (conditional per target)

One shared `Draw(SKCanvas)` implementation; the host differs:

- **Skia desktop targets:** `SKCanvasElement`
  (`Uno.WinUI.Graphics2DSK`) — draws into the window surface,
  hardware-accelerated, `RenderOverride` + `Invalidate`.
- **WASDK target:** `SKXamlCanvas` from `SkiaSharp.Views.WinUI` — the
  control hosts its own Skia surface inside the native WinUI tree.
  Requirements: the consuming app sets
  `<UnoEnableSkiaOnWinAppSdk>true</UnoEnableSkiaOnWinAppSdk>` (the
  `Skia` feature is off on `windows10.0` targets by default; this adds
  the SkiaSharp references without switching the app's renderer) and
  lists `Skia` in `UnoFeatures`.
- `SkiaSharp.Views.Uno.WinUI` is incompatible with Uno 7 (renamed
  assemblies) and must not be used; both consumers here are on Uno 7.
- Host lifecycle differs per target (override vs. event, invalidation
  API, size reporting) and the library is multi-targeted
  (`net*-desktop`, `net*-windows10.0*`); keep the per-target surface
  as thin as possible around the shared draw routine.

Font/cell metrics are part of rendering correctness:

- Measure cell width/height from the actual monospace font; never
  assume them. A proportional UI font must not be inherited.
- Publish device-pixel cell size to the emulator
  (`CellWidthPixels`/`CellHeightPixels`) and answer `CSI 14t/16t`
  window-info queries from the **grid** (cols/rows x cell pixels),
  never from the control bounds (scrollbar/chrome excluded).
- On font, zoom, or DPI-monitor change, update the metrics and call
  `NotifyTextAreaPixelsChanged()` even when cols/rows are unchanged.

## Keyboard handling caveats (Uno)

Marking `KeyRoutedEventArgs.Handled` does not suppress every consumer
of a key. The cases, verified against the Uno source clone:

1. **TextBox-family processing ignores `Handled`.** `TextBox` and
   `RichEditBox` run their real key processing in `OnPostKeyDown`,
   invoked unconditionally at each element during `KeyDown` bubbling
   (`UIElement.RoutedEvents.cs`, `TextBox.cs`, `TextBoxCore.cs`).
   Handled arrows still move the caret and handled Enter still inserts
   a newline — this is what UnoVibe's `SuggestBox` works around with
   selection-change cancellation and text-change guards. A custom
   terminal control that does not override `OnPostKeyDown` does not
   have this problem; a hidden TextBox used as an IME host would
   re-import it.
2. **`CharacterReceived` is raised regardless of KeyDown `Handled`.**
   It fires after KeyDown whenever a `UnicodeKey` exists, targeted at
   whichever element is focused by then
   (`InputManager.Keyboard.cs`). Partition strictly: control/special/
   chord keys are owned by KeyDown, printable and IME-committed text
   by CharacterReceived to avoid double-sends.
3. **Focus navigation is suppressible from the target.** Tab and
   arrow-key focus movement run in a root-level KeyDown handler
   (`UnoFocusInputHandler`) that returns early when `Handled` is set,
   so marking keys handled at the terminal before bubbling reaches the
   root suppresses navigation. Ancestor `PreviewKeyDown` tunneling
   handlers run before the target and can still steal the key or move
   focus first — host apps must not intercept terminal keys this way.
4. **Keyboard accelerators run before `OnKeyDown`.** The control base
   processes live accelerators before invoking the `OnKeyDown` override
   (`Control.cs`); a matching host accelerator wins silently. Host
   shortcuts win by default. Terminal-priority handling is best-effort
   on Skia; WASDK hosts must disable conflicting accelerators while the
   terminal is focused. Do not promise a portable control-only override.
5. **Context-menu key triggers run after KeyDown** when unhandled
   (Shift+F10, Application key) — handled terminal keys are safe.
6. **Font-size zoom** handles Ctrl+Plus and Ctrl+Minus in `KeyDown` when
   `EnableFontZoom` is true. Host accelerators can still run first.

## Input encoding requirements

- **Legacy + Kitty keyboard:** apps such as OpenCode/OpenTUI request
  the Kitty keyboard protocol (`CSI > .. u`) and bind chords legacy
  encoding cannot distinguish (`ctrl+shift+tab`, `ctrl+shift+t` in
  `packages/tui/src/config/v1/keybind.ts`). Encode through
  XTerm.NET's `GenerateKeyInput` so the negotiated flag stack
  (disambiguate, event types, alternate keys) decides the sequence;
  send key-release events when the negotiated flags require them
  (Uno `KeyUp`).
- **Mouse:** forward pointer events to the app while it has mouse
  reporting on (SGR encoding via `GenerateMouseEvent`), including
  drags and wheel. Shift held forces local selection, rendered with a
  translucent cell-background overlay. Hosts can disable local selection
  with `IsSelectionEnabled`. With reporting off, pointer input drives local
  selection and scrollback. Right-click opens the control's default
  Copy/Paste `ContextFlyout`; hosts can replace or extend it and invoke
  `CopySelectionToClipboard` or `PasteFromClipboard`. Suppress the local
  flyout while forwarding mouse events to the app. In the alternate screen,
  wheel-to-arrow forwarding is configurable and off by default; when enabled
  with mouse reporting off, send Up/Down keys. Never replace the app
  mouse-reporting path with this setting.
- **Font zoom:** `EnableFontZoom` defaults to true. Ctrl+Plus, Ctrl+Minus,
  and Ctrl+mouse wheel adjust `FontSize`; disabling it leaves those inputs on
  their normal terminal input, mouse-reporting, and scrollback paths.
- **Paste:** wrap pasted text in bracketed-paste markers when the app
  enabled bracketed paste (`CSI 2004`); otherwise multi-line pastes
  execute line by line. When the clipboard has no text but an image and
  the host set `ImageFilePasteCallback`, user-initiated paste passes the
  image's PNG bytes to that callback and pastes the path it returns
  (matching other terminals, which paste a temporary file's path); the
  FE itself never writes files. A null callback, a null return, or a
  callback failure pastes nothing.
- **Focus:** emit focus in/out events (`GenerateFocusEvent`) on
  GotFocus/LostFocus when focus reporting (mode 1004) is on. Clicking
  the control focuses it. Release tracked keys before focus transitions;
  clear a released modifier before encoding its key-up event, and release
  non-modifiers before modifiers when focus is lost.
- **Clipboard:** plain Ctrl+C and plain Ctrl+V go to the app as `\x03`
  and `\x16`. Terminal paste uses Ctrl+Shift+V or Shift+Insert.
  Clipboard reads (OSC 52 and Kitty OSC 5522, which share one policy)
  use `Never` / `Callback` / `Always`, defaulting to `Callback`; a
  missing callback denies reads. OSC 52 writes are independently
  configurable and allowed by default. A read is answered with the
  bytes for its requested format (for example `image/png` from the
  clipboard's image data, transcoding the platform bitmap when its
  encoded format differs), not always with clipboard text.
  Ctrl+Shift+C and Ctrl+Insert copy the local selection by default;
  `EnableSelectionCopyShortcuts` disables these shortcuts and lets the
  running app receive them. User-initiated paste is independent of the
  OSC 52 read policy.
- **Context menu shortcut labels:** the default Copy/Paste items carry
  `Symbol.Copy` / `Symbol.Paste` icons and show the
  active shortcut (`Ctrl+Shift+C` / `Ctrl+Shift+V`, or `⌘C` / `⌘V` on
  macOS) via `KeyboardAcceleratorTextOverride`, refreshed on menu open;
  Copy's label is empty unless `EnableSelectionCopyShortcuts` and
  `IsSelectionEnabled` are on. This is display text only — no
  `KeyboardAccelerator` is registered, so shortcut handling and precedence
  stay entirely in `KeyDown`.
- **macOS Command clipboard keys:** when `OperatingSystem.IsMacOS()` and
  Command is held with no Ctrl/Alt/Shift, Command+V pastes (like
  Ctrl+Shift+V) and Command+C copies the selection when
  `EnableSelectionCopyShortcuts` and `IsSelectionEnabled` are on and a
  selection exists, otherwise it consumes the key as a no-op — it is never
  forwarded as `\x03`. Command state comes from the tracked `_windowsDown`
  (left Command); Uno's macOS key table does not map right Command, and
  `KeyRoutedEventArgs` exposes no public modifiers property in this Uno
  version, so right Command is undetected.

### OSC 52 asynchronous read path

Verified against the installed XTerm.NET 3.0.5 assembly, pinned in
`Directory.Packages.props`:

- `TerminalOptions.ClipboardReadEnabled` gates OSC 52 reads. Keep it
  disabled for `Never`; enable it for `Callback` and `Always`, and
  subscribe to `Terminal.ClipboardReadRequested`.
- XTerm.NET 3.0.5 also routes its Kitty clipboard reads through this
  setting and event. The event args do not identify the protocol, so
  apply the same read policy to both paths.
- XTerm.NET raises that event synchronously during `Terminal.Write`,
  on the thread that is parsing transport output. `ClipboardReadEventArgs`
  provides the requested `Target` and `MimeType`, plus `Defer()` and
  `Respond(byte[])` / `Respond(string)`.
- For an asynchronous permission decision or platform clipboard read,
  call `Defer()` before the event handler returns, then perform the work
  on the UI dispatcher as needed. Do not block the parser/read thread or
  use `async void`. A missing callback, denial, cancellation, or failure
  must not disclose clipboard data.
- Complete every deferred request with exactly one `Respond(...)`:
  the data for an accepted read, or `Respond((byte[])null)` to decline.
  Declining is silence for OSC 52, but a Kitty OSC 5522 read waits for
  every requested format to resolve — never responding hangs it until
  the app times out. The deferred response raises XTerm.NET's
  `DataReceived` event on the
  thread that calls `Respond`; it does not resume parsing. The FE then
  routes those bytes through `ITerminalTransport.Write`, which is
  required to be thread-safe and non-blocking.
- Own pending read work and cancel it on detach/dispose; ignore any
  result that completes after cancellation. Treat callback failures as
  denial. Keep the consent decision separate from user-initiated paste.

### Selection and concurrent terminal output

- Keep selection endpoints as cell coordinates and render the selected
  cells with a translucent background overlay.
- Parser writes run on the transport read thread while rendering and
  selection interaction run on the UI thread. Copy selected text from a
  stable screen-buffer snapshot protected from concurrent parser
  mutation; do not enumerate mutable buffer rows concurrently with
  `Terminal.Write`. Keep the snapshot short and release synchronization
  before dispatching clipboard UI work.
- If content changes while drawing, discard or redraw the stale frame;
  never retain a torn selection or copied-text snapshot.

## Threading and rendering performance

- The transport read loop writes into the parser off the UI thread
  while Skia reads buffer lines on the UI thread. XTerm.NET warns
  image strips can be painted by the writing thread while being read;
  treat a version change mid-copy as a stale frame, not an error.
- Coalesce invalidations (shared throttle, ~30-60 fps) and marshal
  `Invalidate` through the dispatcher; never redraw per output chunk.
  OpenTUI diff-renders at up to 60 fps — draw style runs, not
  individual cells, and cache `SKFont`/`SKPaint` per style.
- Wide characters and grapheme clusters: a `Width = 2` cell holds the
  whole cluster (ZWJ emoji, flags, combining marks); skip the
  `Width = 0` continuation but allocate both columns when drawing.
- Glyphs missing from the primary font are resolved per cluster through the
  system fallback (`SKFontManager.MatchCharacter`), cached per codepoint
  including misses, and scaled down to fit their allocated cells. The primary
  font alone determines cell metrics, so fallback never changes the grid.

## OpenCode TUI: what "comfortable" requires

OpenCode's TUI is OpenTUI (`@opentui/core`, `targetFps: 60`,
`useKittyKeyboard: {}`, mouse default true). OpenTUI sends startup
capability queries and ends its startup window on the DA1 reply (or
after 5 s). Stage 2 (input-complete) acceptance:

- Startup replies flow: DA1, XTVERSION, XTGETTCAP `RGB`, Kitty flags —
  all generated by XTerm.NET and delivered only if the transport
  forwards terminal `DataReceived` bytes to the input stream. Missing
  replies cost up to a 5 s dead startup.
- Window size in pixels answered from grid metrics (above), re-queried
  after resize; resize reaches the PTY (SIGWINCH) without a redraw storm.
- Kitty chords work (`ctrl+shift+tab`, `ctrl+shift+t`); leader keys
  (`ctrl+x` sequences), Ctrl+C/Ctrl+D exit paths reach the app.
- Mouse: click dialogs, drag pane-resize handles, wheel-scroll
  sessions, internal text selection — all forwarded while mouse
  reporting is on; Shift-drag still selects locally.
- Bracketed paste of multi-line prompts; focus events delivered.
- Host also sets `TERM=xterm-256color` and `COLORTERM=truecolor` in
  the spawned environment (Porta.Pty already sets `TERM`).

Known degrade-gracefully items (not stage-2 blockers): synchronized
output (mode 2026); OSC 11 background-color query (theme detection; unanswered defaults dark);
OSC 8 hyperlinks, notifications (OSC 9/99/777), and graphics
(Sixel/Kitty) — OpenTUI falls back to blocks/no-link behavior. Image
attachments are stage 3.

## Graphics protocols

XTerm.NET decodes Sixel and Kitty graphics whether or not the renderer
draws them (`line.Sixel`, `line.Placements`). A text-only renderer
silently degrades apps that paint images, so advertising for both
protocols is disabled (`SixelEnabled = false`,
`KittyGraphicsEnabled = false`) until stage 3 draws them, per
line: backgrounds, behind-text Kitty runs, text, Sixel strip, front
Kitty runs.

## Phase 1 build brief

Everything an implementing agent needs beyond the decisions above.
Phase 1 = Stage 1 (core) from the product plan.

### Solution layout

- `UnoTerminal.Contracts` — net10.0, boundary types only (above).
- `UnoTerminal.FE` — Uno library, `net10.0-desktop` +
  `net10.0-windows10.0.26100.0`, `Skia` in `UnoFeatures`.
- `UnoTerminal.Demo` — UnoSingleProject app; the Porta.Pty transport
  adapter lives here. Skia desktop is the phase-1 acceptance head.
- `UnoTerminal.Tests` — unit tests (below).
- `global.json` pins Uno.Sdk 7.0.22.
- The `windows10.0` TFM cannot build on Linux: condition the FE (and
  Demo, if it gains a WASDK head) target frameworks on the host OS so
  Linux builds and tests cover the desktop TFM only. The WASDK target
  is Windows-only and is not a phase-1 gate on Linux.
- The implementing agent drafts `AGENTS.md` during phase 1 from the
  structure as built: project layout and dependency direction, build
  and test commands, layering rules from this file, and the markdown
  line-length convention (150 characters).

### Phase 1 scope

Included: PTY transport attach via the Demo adapter, text rendering
(truecolor, attributes, wide characters and grapheme clusters,
alternate screen), resize end-to-end, legacy keyboard encoding
(printable, control, navigation, function keys), click-to-focus,
wheel scrolling of scrollback, bracketed paste.

Deferred: scrollbar UI (later stage), local selection and copy
(stage 2), app mouse forwarding (stage 2), Kitty keyboard encoding
(stage 2), graphics (stage 3, disabled above), links/zoom/find
(stage 3), IME pre-edit display.

Clipboard reads for paste are async while key handlers are sync:
run them as owned background work with cancellation on detach; no
`async void`, no fire-and-forget discards.

### Defaults

- **Font:** OS-shipped monospace by compile-time OS constant
  (Consolas on Windows, DejaVu Sans Mono on Linux, Menlo on macOS —
  the UnoVibe `CodeFontsHelper` pattern), overridable by a host
  `FontFamily` property. Cell metrics are always measured from the
  resolved font. Codepoints the primary font lacks (Braille spinners,
  symbols, emoji) fall back per cluster to a system font covering them,
  scaled into the allocated cells; metrics stay with the primary font.
- **Theme:** opaque dark palette by default (`Foreground` white on
  `Background` black, matching the Avalonia sibling). Hosts opt in to
  a different theme via the `Foreground`/`Background` brush
  properties: a `null` background is transparent, a `null` foreground
  is the host theme's text color. The 256-color palette stays the
  fixed standard xterm palette. OSC 11 background queries and
  `COLORFGBG` are answered from the effective defaults so apps that
  query bg choose a matching theme instead of painting
  dark-assuming RGB onto a light host. Cursor color derives from the
  effective defaults (selection highlight arrives with stage 2).
- **Scrollback:** 1000 lines retained above the screen (0 disables).
- **Cursor:** block style, blinking on. Apps can still override
  cursor style and visibility through escape sequences at runtime.

### Phase 1 tests

- Key-encoding table, factored as a pure function over plain
  key/modifier/character data so it is unit-testable without Uno
  events.
- Resize math: pixel size + measured cell size -> cols/rows.
- Fake-transport integration: bytes in render, input bytes out,
  attach/detach and double-attach behavior.

### Handoff notes for the implementing agent

- Behavior questions about Uno, XTerm.NET, Porta.Pty, and OpenCode
  are answered from the local clones listed in the product plan, in
  that order, not from memory.
