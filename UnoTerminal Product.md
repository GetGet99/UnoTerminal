# Uno Terminal

A terminal library for Uno Platform: a FE control that renders a terminal
and turns keyboard and mouse input into terminal input, without owning
how the terminal session is transported.

```
[ Shell or TUI app (bash / pwsh / zsh / opencode) ]
       │  ▲
       │  │  terminal input bytes (keys, mouse, paste)
       ▼  │
┌──────────────────────────────────────────┐
│ 1. Transport (PTY locally, maybe SSH     │
│    remotely) — owned by the host app     │
└──────┬───────────────────────────▲───────┘
       │ output bytes              │ input bytes + resize
       ▼                           │
┌──────────────────────────────────┴───────┐
│ 2. Parser & Screen Buffer (State Engine) │
│ 3. Display & Input (Uno Platform FE)     │
│    — UnoTerminal.FE lives here           │
└──────────────────────────────────────────┘
```

Implementation detail lives in
[UnoTerminal Technical Notes.md](./UnoTerminal%20Technical%20Notes.md).
This document records product decisions only.

## Background

The first consumer is CodeKitchen, defined in
[../CodeKitchen/CodeKitchen Product Direction.md](../CodeKitchen/CodeKitchen%20Product%20Direction.md).
In CodeKitchen I want to **embed** a terminal in the window (for example,
a shell or the OpenCode TUI running on a bench), not only launch an
external terminal.

CodeKitchen is split into FE, BE, and integration layers. Today the
integration is the local OS; in the future it may be a remote server over
SSH or similar, which is not designed yet. The transport must therefore
be swappable without touching the FE library.

## Product decisions

### Scope boundary

- `UnoTerminal.FE` handles layers 2 and 3 only: parsing, screen buffer,
  rendering, and translating Uno input events into terminal input.
- The FE library has no OS integration and no dependency on a specific
  PTY or SSH implementation. The host app owns the transport: spawning,
  session lifecycle, process exit, and resize delivery.
- The boundary between layer 1 and the FE is a byte channel in both
  directions plus resize notifications. Its exact shape is defined in the
  technical notes; the product requirement is that a local PTY and a
  future remote transport can both implement it.

### Platforms

- Supported targets: Uno Skia desktop and the Windows App SDK (WASDK)
  target. Both are in scope from the beginning.
- Each target renders through the platform-appropriate Skia host for
  that target, behind one shared drawing implementation.
- A WASDK host app must enable Skia support for its Windows target to
  use the control; this is a documented consumer requirement.

### Feature target and stages

The feature target is parity with the Avalonia sibling control
(Iciclecreek.Avalonia.Terminal), delivered in stages:

- **Stage 1 — Core.** Interactive shell and basic TUI apps are usable:
  text rendering with attributes and wide characters, alternate screen,
  keyboard input, resize, bracketed paste, scrollback.
- **Stage 2 — Input-complete.** Comfortable daily use, including
  full-screen TUI apps such as the OpenCode TUI: application mouse
  events, keyboard chords that legacy encodings cannot distinguish,
  focus events, local text selection, and clipboard copy/paste.
  A terminal is not done until OpenCode runs comfortably at this stage.
- **Stage 3 — Parity.** Graphics protocols, clickable links, URL
  detection, font-size zoom, find, and the remaining sibling-control surface.

### Input and IME

- Keyboard input covers printable text, control keys, navigation and
  function keys, and modified chords, encoded according to the modes
  the running app negotiates.
- IME and dead-key composition are **commit-only** for now: composed
  text reaches the terminal on commit, with no pre-edit composition
  display. A composing overlay is a later, optional addition.
- Mouse behavior follows the running app: when the app has mouse
  reporting on, pointer events go to the app; holding Shift forces
  local text selection instead. When mouse reporting is off, the mouse
  drives local selection and scrolling, subject to the alternate-screen
  wheel setting below.
- Local selection is shown with translucent cell-background highlights.
- Local selection can be disabled by the host with `IsSelectionEnabled`.
- In local mouse mode, the context menu offers Copy when text is selected and
  Paste, labelled with the active copy/paste shortcut (Copy's label follows
  `EnableSelectionCopyShortcuts`). Hosts can replace or extend the control's
  `ContextFlyout`, using `CopySelectionToClipboard` and
  `PasteFromClipboard` for its built-in actions.
- In the alternate screen with mouse reporting off, wheel-to-arrow
  forwarding is configurable and off by default. When enabled, wheel
  input sends Up/Down keys to the app. Mouse reporting continues to
  receive wheel events regardless of this setting.
- System clipboard integration is in scope: copy selection, paste
  (respecting bracketed-paste mode; an image-only clipboard pastes a
  temporary PNG file's path only when `EnableImageFilePaste` is on —
  disabled by default, since it writes files), and terminal clipboard
  requests from the running app.
- OSC 52 clipboard reads use a separate `Never` / `Callback` / `Always`
  policy, defaulting to `Callback`. The callback lets the host ask for
  consent or apply its own policy; without a callback, reads are denied.
  OSC 52 writes are independently configurable and allowed by default.
  These policies do not gate user-initiated paste from the system
  clipboard. Other terminal clipboard-read protocols routed through the
  same XTerm.NET callback use the same read policy.

### Shortcuts

- Host shortcuts win by default. Hosts can opt for terminal-priority
  handling; this is best-effort on Skia. On WASDK, hosts must disable
  conflicting accelerators while the terminal is focused because
  accelerators can run before the control receives the key.
- Plain Ctrl+C and plain Ctrl+V are sent to the app as `\x03` and `\x16`,
  matching other terminals; an app that binds Ctrl+V (for example to read
  the host clipboard itself, including images) therefore receives it.
  Terminal paste uses Ctrl+Shift+V or Shift+Insert.
- Ctrl+Shift+C and Ctrl+Insert copy the local selection by default. Hosts can
  disable those shortcuts with `EnableSelectionCopyShortcuts`; disabled chords
  are passed to the running app.
- On macOS, plain Command+V pastes and plain Command+C copies the local
  selection (when selection copy shortcuts are enabled and a selection
  exists; otherwise it is a no-op), matching other macOS terminals. No other
  Command combinations are intercepted.
- Font-size zoom is enabled by default with `EnableFontZoom`; Ctrl+Plus,
  Ctrl+Minus, and Ctrl+mouse wheel adjust the control's `FontSize`. Disabling it
  leaves those inputs to the normal terminal input and scrolling paths.

### Out of scope

- OS/PTY/SSH transport implementations inside `UnoTerminal.FE`
  (adapters belong to the host app; the Demo app contains one for
  local use).
- Accessibility beyond keeping the control focusable and keyboard
  reachable.
- IME pre-edit composition display.

## Deliverables

- **UnoTerminal.FE** — the FE terminal library described above.
- **UnoTerminal.Demo** — a demo app showing a real shell (and the
  transport adapter pattern) driving the FE control.

## Caveats

Uno keyboard handling has suppression traps: marking a key event
handled does not stop every consumer of that key. The traps, the
worked-around cases in UnoVibe, and the rules the control must follow
are documented in the technical notes.

## Reference projects

- https://github.com/tomlm/Porta.Pty
- https://github.com/tomlm/XTerm.NET
- https://github.com/tomlm/Iciclecreek.Avalonia.Terminal
- https://github.com/unoplatform/uno (locally cloned: `/mnt/Data/Codes/.GitHubClone/uno/`)
- `/mnt/Data/Codes/CodeKitchen/`
- `/mnt/Data/Codes/UnoVibe/`
- `/mnt/Data/Codes/.GitHubClone/opencode/` (OpenCode TUI reference)
