# UnoTerminal

**An embeddable, Skia-rendered terminal control for Uno Platform.**

Build terminal experiences directly into your Uno app. UnoTerminal handles
terminal emulation, rendering, and user input; your app owns the terminal
session and how it is transported. Use a local PTY or provide your own
transport for another backend.

## Features

- Designed for interactive shells and terminal UI apps.
- Renders styled text, colors, and wide Unicode characters.
- Handles keyboard input, resizing, alternate screen, and scrollback.
- Supports terminal mouse reporting, local text selection, and clipboard
  copy/paste, including bracketed paste.
- Offers font sizing and configurable terminal clipboard access.

Terminal graphics such as Sixel and Kitty images are not currently rendered.

## Platforms

- Uno Skia desktop
- Windows App SDK (WASDK; not yet tested)

WASDK apps must enable Uno's Skia support for the Windows target.

## Get started

Reference `src/UnoTerminal.FE/UnoTerminal.FE.csproj` from your Uno app, then
place the control in your view:

```xml
<Page
    x:Class="MyApp.TerminalPage"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:terminal="using:UnoTerminal.FE">
    <terminal:TerminalControl
        x:Name="TerminalView"
        FontSize="14"
        Scrollback="1000" />
</Page>
```

The host provides an `ITerminalTransport` and attaches it to the control:

```csharp
TerminalView.AttachTransport(transport);
```

The host remains responsible for starting and stopping the shell or other
terminal session. Attach the transport before starting the session so it can
receive the control's initial terminal size.

## Try the demo

The demo launches a local shell through a PTY transport:

```sh
dotnet run --project src/UnoTerminal.Demo/UnoTerminal.Demo.csproj
```

See the [demo app](src/UnoTerminal.Demo) for a working host and transport
adapter, and [`ITerminalTransport`](src/UnoTerminal.Contracts/ITerminalTransport.cs)
for the boundary between the control and the host.
