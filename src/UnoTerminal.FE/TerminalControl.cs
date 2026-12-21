using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;
using UnoTerminal.Contracts;
using UnoTerminal.FE.Engine;
using UnoTerminal.FE.Input;
using UnoTerminal.FE.Rendering;
using Windows.Foundation;
using Windows.UI;
using XTerm.Input;
using Windows.System;
#if !WASDK
using Uno.WinUI.Graphics2DSK;
#endif
#if WASDK
using SkiaSharp.Views.Windows;
#endif

namespace UnoTerminal.FE;

#if WASDK
public partial class TerminalControl : Grid
#else
public partial class TerminalControl : SKCanvasElement
#endif
{
    public static readonly DependencyProperty FontFamilyProperty = DependencyProperty.Register(
        nameof(FontFamily),
        typeof(FontFamily),
        typeof(TerminalControl),
        new PropertyMetadata(null, (o, _) => ((TerminalControl)o).RefreshFont()));

    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize),
        typeof(double),
        typeof(TerminalControl),
        new PropertyMetadata(14d, (o, _) => ((TerminalControl)o).RefreshFont()));

    public static readonly DependencyProperty EnableFontZoomProperty = DependencyProperty.Register(
        nameof(EnableFontZoom),
        typeof(bool),
        typeof(TerminalControl),
        new PropertyMetadata(true));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground),
        typeof(Brush),
        typeof(TerminalControl),
        new PropertyMetadata(new SolidColorBrush(Colors.White), (o, _) => ((TerminalControl)o).RefreshBrushes()));

    public static readonly DependencyProperty ScrollbackProperty = DependencyProperty.Register(
        nameof(Scrollback),
        typeof(int),
        typeof(TerminalControl),
        new PropertyMetadata(1000, (o, args) => ((TerminalControl)o).OnScrollbackChanged((int)args.NewValue)));

    public static readonly DependencyProperty ClipboardReadPolicyProperty = DependencyProperty.Register(
        nameof(ClipboardReadPolicy),
        typeof(ClipboardReadPolicy),
        typeof(TerminalControl),
        new PropertyMetadata(ClipboardReadPolicy.Callback, (o, args) => ((TerminalControl)o).OnClipboardReadPolicyChanged((ClipboardReadPolicy)args.NewValue)));

    public static readonly DependencyProperty AllowClipboardWritesProperty = DependencyProperty.Register(
        nameof(AllowClipboardWrites),
        typeof(bool),
        typeof(TerminalControl),
        new PropertyMetadata(true, (o, args) => ((TerminalControl)o).OnClipboardWritesChanged((bool)args.NewValue)));

    public static readonly DependencyProperty EnableAlternateScreenWheelKeysProperty = DependencyProperty.Register(
        nameof(EnableAlternateScreenWheelKeys),
        typeof(bool),
        typeof(TerminalControl),
        new PropertyMetadata(false));

    public static readonly DependencyProperty ShortcutPriorityProperty = DependencyProperty.Register(
        nameof(ShortcutPriority),
        typeof(TerminalShortcutPriority),
        typeof(TerminalControl),
        new PropertyMetadata(TerminalShortcutPriority.HostWins));

    public static readonly DependencyProperty SelectionBrushProperty = DependencyProperty.Register(
        nameof(SelectionBrush),
        typeof(Brush),
        typeof(TerminalControl),
        new PropertyMetadata(
            new SolidColorBrush(Color.FromArgb(128, 74, 144, 226)),
            (o, _) => ((TerminalControl)o).RefreshSelectionBrush()));

    public static readonly DependencyProperty IsSelectionEnabledProperty = DependencyProperty.Register(
        nameof(IsSelectionEnabled),
        typeof(bool),
        typeof(TerminalControl),
        new PropertyMetadata(true, (o, _) => ((TerminalControl)o).OnSelectionEnabledChanged()));

    public static readonly DependencyProperty EnableSelectionCopyShortcutsProperty = DependencyProperty.Register(
        nameof(EnableSelectionCopyShortcuts),
        typeof(bool),
        typeof(TerminalControl),
        new PropertyMetadata(true));

    public static readonly DependencyProperty EnableImageFilePasteProperty = DependencyProperty.Register(
        nameof(EnableImageFilePaste),
        typeof(bool),
        typeof(TerminalControl),
        new PropertyMetadata(false, (o, args) => ((TerminalControl)o).OnImageFilePasteChanged((bool)args.NewValue)));

    private readonly TerminalEngine _engine;
    private readonly TerminalClipboardController _clipboard;
    private readonly TerminalRenderer _renderer;
    private readonly MenuFlyout _defaultContextFlyout = new();
    private readonly MenuFlyoutItem _copySelectionMenuItem = new() { Text = "Copy", Icon = new SymbolIcon(Symbol.Copy) };
    private readonly MenuFlyoutItem _pasteMenuItem = new() { Text = "Paste", Icon = new SymbolIcon(Symbol.Paste) };
    private readonly DispatcherTimer _renderTimer;
    private readonly DispatcherTimer _blinkTimer;
    private Microsoft.UI.Dispatching.DispatcherQueue? _dispatcherQueue;
    private readonly TerminalSelection _selection = new();
    private readonly Dictionary<VirtualKey, PressedTerminalKey> _pressedTerminalKeys = [];
    private readonly HashSet<MouseButton> _appMouseButtons = [];
    private bool _shiftDown;
    private bool _controlDown;
    private bool _altDown;
    private bool _windowsDown;
    private bool _suppressNextCharacter;
    private bool _localSelectionActive;
    private bool _cursorBlinkOn = true;
    private bool _hasFocus;
    private bool _renderDirty;
    private long _lastRenderTicks;
    private int _postPending;
    private uint? _capturedPointerId;
    private MouseCoordinates? _lastMouseCoordinates;
    private char? _pendingHighSurrogate;
#if WASDK
    private readonly SKXamlCanvas _wasdkCanvas;
#endif

    public TerminalControl()
    {
        _dispatcherQueue = DispatcherQueue;
        IsTabStop = true;
        Background = new SolidColorBrush(Colors.Black);

        _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _renderTimer.Tick += OnRenderTimerTick;
        _blinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _blinkTimer.Tick += (_, _) =>
        {
            _cursorBlinkOn = !_cursorBlinkOn;
            RequestRender();
        };

        _engine = new TerminalEngine(TerminalSize.Default, 1000, "#ffffff", "#000000");
        _clipboard = new TerminalClipboardController(_engine, _dispatcherQueue);
        _engine.OutputWritten += RequestRender;
        _engine.TitleChanged += OnEngineTitleChanged;
        _engine.ClipboardWriteRequested += _clipboard.HandleClipboardWriteRequested;
        _engine.ClipboardReadRequested += _clipboard.HandleClipboardReadRequested;
        _engine.TransportClosed += OnEngineTransportClosed;
        _engine.ClipboardWritesEnabled = AllowClipboardWrites;
        _clipboard.EnableImageFilePaste = EnableImageFilePaste;
        _clipboard.SetReadPolicy(ClipboardReadPolicy);

        _renderer = new TerminalRenderer();
        _renderer.SetFont(ResolveFontFamilyName(), (float)Math.Max(1, FontSize), RasterizationScaleSafe);
        RefreshBrushes();
        RefreshSelectionBrush();

        _copySelectionMenuItem.Click += (_, _) => CopySelectionToClipboard();
        _defaultContextFlyout.Items.Add(_copySelectionMenuItem);
        _pasteMenuItem.Click += (_, _) => PasteFromClipboard();
        _defaultContextFlyout.Items.Add(_pasteMenuItem);
        _defaultContextFlyout.Opened += (_, _) => RefreshContextMenu();
        ContextFlyout ??= _defaultContextFlyout;
        ContextRequested += OnContextRequested;

        RegisterPropertyChangedCallback(BackgroundProperty, (_, _) => RefreshBrushes());

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerCanceled;
        PointerCaptureLost += OnPointerCaptureLost;
        PointerWheelChanged += OnPointerWheelChanged;
        CharacterReceived += OnCharacterReceived;
        KeyDown += OnTerminalKeyDown;
        KeyUp += OnTerminalKeyUp;
        GotFocus += OnTerminalGotFocus;
        LostFocus += OnTerminalLostFocus;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;

#if WASDK
        _wasdkCanvas = new SKXamlCanvas
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _wasdkCanvas.PaintSurface += OnWasdkPaintSurface;
        Children.Add(_wasdkCanvas);
#endif
#if !WASDK
        PreviewKeyDown += OnTerminalPreviewKeyDown;
#endif
    }

    public FontFamily? FontFamily
    {
        get => (FontFamily?)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public bool EnableFontZoom
    {
        get => (bool)GetValue(EnableFontZoomProperty);
        set => SetValue(EnableFontZoomProperty, value);
    }

    public Brush? Foreground
    {
        get => (Brush?)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public int Scrollback
    {
        get => (int)GetValue(ScrollbackProperty);
        set => SetValue(ScrollbackProperty, value);
    }

    public ClipboardReadPolicy ClipboardReadPolicy
    {
        get => (ClipboardReadPolicy)GetValue(ClipboardReadPolicyProperty);
        set => SetValue(ClipboardReadPolicyProperty, value);
    }

    public bool AllowClipboardWrites
    {
        get => (bool)GetValue(AllowClipboardWritesProperty);
        set => SetValue(AllowClipboardWritesProperty, value);
    }

    public bool EnableAlternateScreenWheelKeys
    {
        get => (bool)GetValue(EnableAlternateScreenWheelKeysProperty);
        set => SetValue(EnableAlternateScreenWheelKeysProperty, value);
    }

    public TerminalShortcutPriority ShortcutPriority
    {
        get => (TerminalShortcutPriority)GetValue(ShortcutPriorityProperty);
        set => SetValue(ShortcutPriorityProperty, value);
    }

    public Brush? SelectionBrush
    {
        get => (Brush?)GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    public bool IsSelectionEnabled
    {
        get => (bool)GetValue(IsSelectionEnabledProperty);
        set => SetValue(IsSelectionEnabledProperty, value);
    }

    public bool EnableSelectionCopyShortcuts
    {
        get => (bool)GetValue(EnableSelectionCopyShortcutsProperty);
        set => SetValue(EnableSelectionCopyShortcutsProperty, value);
    }

    public bool EnableImageFilePaste
    {
        get => (bool)GetValue(EnableImageFilePasteProperty);
        set => SetValue(EnableImageFilePasteProperty, value);
    }

    public Func<TerminalClipboardReadRequest, CancellationToken, Task<bool>>? ClipboardReadConsentCallback
    {
        get => _clipboard.ConsentCallback;
        set => _clipboard.ConsentCallback = value;
    }

    public string Title { get; private set; } = string.Empty;

    public bool IsAttached => _engine.IsAttached;

    public bool IsAlternateBufferActive => _engine.IsAlternateBufferActive;

    internal TerminalEngine Engine => _engine;

    public event Action<string>? TitleChanged;

    public event Action? TransportClosed;

    public void AttachTransport(ITerminalTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ApplySize();
        _engine.AttachTransport(transport);
    }

    public void DetachTransport()
    {
        _clipboard.CancelPending();
        _engine.DetachTransport();
    }

    public void CopySelectionToClipboard()
    {
        if (!IsSelectionEnabled || !_selection.HasSelection)
        {
            return;
        }

        var text = _engine.GetSelectedText(_selection);
        if (text.Length > 0)
        {
            _clipboard.CopyText(text);
        }
    }

    public void PasteFromClipboard()
    {
        _clipboard.Paste();
    }

    private void OnTerminalKeyDown(object sender, KeyRoutedEventArgs e)
    {
        ProcessTerminalKeyDown(e);
    }

#if !WASDK
    private void OnTerminalPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (ShortcutPriority == TerminalShortcutPriority.TerminalWins)
        {
            ProcessTerminalKeyDown(e);
        }
    }
#endif

    private void ProcessTerminalKeyDown(KeyRoutedEventArgs e)
    {
        UpdateModifierState(e.Key, true);

        // The macOS native host synthesizes a unicode value for modifier-only
        // flagsChanged events, which InputManager forwards as a bogus
        // CharacterReceived right after this KeyDown. Arm suppression for the
        // character belonging to a modifier (or unmapped) key press; any
        // printable key press disarms it for its own character.
        _suppressNextCharacter = IsModifierKey(e.Key) || e.Key == VirtualKey.None;

        if (e.Handled)
        {
            return;
        }

        if (HandleKeyDown(e))
        {
            e.Handled = true;
        }
    }

    private void OnTerminalKeyUp(object sender, KeyRoutedEventArgs e)
    {
        UpdateModifierState(e.Key, false);
        if (IsModifierKey(e.Key))
        {
            _suppressNextCharacter = false;
        }
        if (_pressedTerminalKeys.Remove(e.Key, out var pressed))
        {
            SendKeyRelease(pressed, CurrentModifiers);

            if (pressed.Consumed)
            {
                e.Handled = true;
            }
        }
    }

    private void OnTerminalGotFocus(object sender, RoutedEventArgs e)
    {
        ReleasePressedKeys();
        _hasFocus = true;
        _engine.SendFocus(true);
        RequestRender();
    }

    private void OnTerminalLostFocus(object sender, RoutedEventArgs e)
    {
        _hasFocus = false;
        ReleasePressedKeys();
        if (_appMouseButtons.Count > 0 && _lastMouseCoordinates is { } coordinates)
        {
            ReleaseAppMouseButtons(coordinates);
        }

        _engine.SendFocus(false);
        _localSelectionActive = false;
        _appMouseButtons.Clear();
        _capturedPointerId = null;
        RequestRender();
    }

    private void ReleasePressedKeys()
    {
        foreach (var (key, pressed) in _pressedTerminalKeys)
        {
            if (!IsModifierKey(key))
            {
                SendKeyRelease(pressed, CurrentModifiers);
            }
        }

        foreach (var (key, pressed) in _pressedTerminalKeys)
        {
            if (IsModifierKey(key))
            {
                UpdateModifierState(key, false);
                SendKeyRelease(pressed, CurrentModifiers);
            }
        }

        _pressedTerminalKeys.Clear();
        _shiftDown = false;
        _controlDown = false;
        _altDown = false;
        _windowsDown = false;
        _suppressNextCharacter = false;
    }

    private void SendKeyRelease(PressedTerminalKey pressed, PlainModifiers modifiers)
    {
        if (pressed.PlainKey is { } plainKey)
        {
            _engine.SendKeyEvent(plainKey, modifiers, KittyKeyboardEventType.Release);
        }
        else
        {
            _engine.SendKeyEvent(pressed.Key, pressed.Code, modifiers, KittyKeyboardEventType.Release);
        }
    }

    private PlainModifiers CurrentModifiers => new(_shiftDown, _controlDown, _altDown);

#if !WASDK
    protected override void RenderOverride(SKCanvas canvas, Windows.Foundation.Size area)
    {
        lock (_engine.TerminalSyncRoot)
        {
            _renderer.Draw(canvas, area.Width, area.Height, _engine.Terminal, _cursorBlinkOn, _hasFocus, _selection);
        }
    }
#endif

    private double RasterizationScaleSafe => XamlRoot?.RasterizationScale ?? 1;

    private string ResolveFontFamilyName()
    {
        var family = FontFamily;
        if (!string.IsNullOrWhiteSpace(family?.Source))
        {
            return family.Source;
        }

#if DESKTOP_WINDOWS || WINDOWS
        return "Consolas";
#elif DESKTOP_LINUX
        return "DejaVu Sans Mono";
#elif DESKTOP_MACOS
        return "Menlo";
#else
        return "Consolas";
#endif
    }

    private void RefreshFont()
    {
        _renderer.SetFont(ResolveFontFamilyName(), (float)Math.Max(1, FontSize), RasterizationScaleSafe);
        ApplySize();
        RequestRender();
    }

    private void RefreshBrushes()
    {
        var foreground = ResolveBrush(Foreground) ?? SKColors.White;
        var background = ResolveBrush(Background);
        _renderer.DefaultForeground = foreground;
        _renderer.DefaultBackground = background;
        _engine.SetDefaultColors(ToHex(foreground), ToHex(background ?? SKColors.Black));
        RequestRender();
    }

    private static SKColor? ResolveBrush(Brush? brush)
    {
        return brush is SolidColorBrush solid
            ? new SKColor(solid.Color.R, solid.Color.G, solid.Color.B, solid.Color.A)
            : null;
    }

    private static string ToHex(SKColor color) => $"#{color.Red:x2}{color.Green:x2}{color.Blue:x2}";

    private void OnScrollbackChanged(int value)
    {
        _engine.SetScrollback(value);
    }

    private void OnClipboardReadPolicyChanged(ClipboardReadPolicy policy)
    {
        _clipboard.SetReadPolicy(policy);
    }

    private void OnClipboardWritesChanged(bool enabled)
    {
        _engine.ClipboardWritesEnabled = enabled;
    }

    private void OnImageFilePasteChanged(bool enabled)
    {
        _clipboard.EnableImageFilePaste = enabled;
    }

    private void OnSelectionEnabledChanged()
    {
        if (!IsSelectionEnabled)
        {
            _selection.Clear();
            _localSelectionActive = false;
        }

        RequestRender();
    }

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (ShouldRouteMouseToApplication())
        {
            e.Handled = true;
            return;
        }

        RefreshContextMenu();
    }

    private void RefreshContextMenu()
    {
        _copySelectionMenuItem.IsEnabled = IsSelectionEnabled && _engine.GetSelectedText(_selection).Length > 0;
        var isMacOS = OperatingSystem.IsMacOS();
        _copySelectionMenuItem.KeyboardAcceleratorTextOverride =
            EnableSelectionCopyShortcuts && IsSelectionEnabled
                ? isMacOS ? "⌘C" : "Ctrl+Shift+C"
                : string.Empty;
        _pasteMenuItem.KeyboardAcceleratorTextOverride = isMacOS ? "⌘V" : "Ctrl+Shift+V";
    }

    private void RefreshSelectionBrush()
    {
        _renderer.SelectionColor = ResolveBrush(SelectionBrush) ?? new SKColor(74, 144, 226, 128);
        RequestRender();
    }

    private TerminalSize ComputeSize()
    {
        if (ActualWidth > 0 && ActualHeight > 0)
        {
            var metrics = _renderer.Metrics;
            return ResizeMath.Compute(ActualWidth, ActualHeight, metrics.CellWidth, metrics.CellHeight);
        }

        return _engine.Size;
    }

    private void ApplySize()
    {
        _renderer.UpdateRasterizationScale(RasterizationScaleSafe);
        _engine.Resize(ComputeSize());
        var metrics = _renderer.Metrics;
        _engine.SetCellPixels(metrics.CellWidthPixels, metrics.CellHeightPixels);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Volatile.Write(ref _dispatcherQueue, _dispatcherQueue ?? DispatcherQueue);
        _clipboard.SetDispatcherQueue(Volatile.Read(ref _dispatcherQueue));
        RefreshFont();
        RefreshBrushes();
        _blinkTimer.Start();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ReleasePressedKeys();
        _blinkTimer.Stop();
        _renderTimer.Stop();
        DetachTransport();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplySize();
        RequestRender();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Focus(FocusState.Pointer);
        var point = e.GetCurrentPoint(this);
        var coordinates = GetMouseCoordinates(point.Position);
        var reporting = ShouldRouteMouseToApplication();
        if (reporting)
        {
            if (point.Properties.IsLeftButtonPressed)
            {
                SendMousePress(MouseButton.Left, coordinates);
            }

            if (point.Properties.IsMiddleButtonPressed)
            {
                SendMousePress(MouseButton.Middle, coordinates);
            }

            if (point.Properties.IsRightButtonPressed)
            {
                SendMousePress(MouseButton.Right, coordinates);
            }

            CaptureTerminalPointer(e.Pointer);
        }
        else if (point.Properties.IsLeftButtonPressed && IsSelectionEnabled)
        {
            BeginLocalSelection(coordinates);
            CaptureTerminalPointer(e.Pointer);
        }

        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var coordinates = GetMouseCoordinates(e.GetCurrentPoint(this).Position);
        if (_localSelectionActive && IsCapturedPointer(e.Pointer))
        {
            ExtendLocalSelection(coordinates);
            e.Handled = true;
            return;
        }

        if (_engine.IsMouseReportingActive)
        {
            if (_appMouseButtons.Count == 0)
            {
                SendMouse(MouseButton.None, coordinates, MouseEventType.Move);
            }
            else
            {
                foreach (var button in _appMouseButtons)
                {
                    SendMouse(button, coordinates, MouseEventType.Drag);
                }
            }

            e.Handled = true;
        }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        var coordinates = GetMouseCoordinates(point.Position);
        if (_localSelectionActive && IsCapturedPointer(e.Pointer))
        {
            ExtendLocalSelection(coordinates);
            _localSelectionActive = false;
            ReleaseCapturedPointer(e.Pointer);
            e.Handled = true;
            return;
        }

        if (IsCapturedPointer(e.Pointer))
        {
            ReleaseAppMouseButtons(coordinates, point.Properties);
            if (_appMouseButtons.Count == 0)
            {
                ReleaseCapturedPointer(e.Pointer);
            }

            e.Handled = true;
        }
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        CancelPointerInput(e);
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        CancelPointerInput(e);
    }

    private void CancelPointerInput(PointerRoutedEventArgs e)
    {
        if (!IsCapturedPointer(e.Pointer))
        {
            return;
        }

        if (_appMouseButtons.Count > 0)
        {
            ReleaseAppMouseButtons(GetMouseCoordinates(e.GetCurrentPoint(this).Position));
        }

        _localSelectionActive = false;
        _capturedPointerId = null;
        RequestRender();
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }

        if (EnableFontZoom && e.KeyModifiers == VirtualKeyModifiers.Control)
        {
            var zoomNotches = Math.Clamp(Math.Abs(delta) / 120, 1, 5);
            AdjustFontSize(Math.Sign(delta) * zoomNotches);
            e.Handled = true;
            return;
        }

        var notches = Math.Clamp(Math.Abs(delta) / 120, 1, 5);
        var coordinates = GetMouseCoordinates(e.GetCurrentPoint(this).Position);
        if (_engine.IsMouseReportingActive)
        {
            var button = delta > 0 ? MouseButton.WheelUp : MouseButton.WheelDown;
            var eventType = delta > 0 ? MouseEventType.WheelUp : MouseEventType.WheelDown;
            for (var i = 0; i < notches; i++)
            {
                SendMouse(button, coordinates, eventType);
            }
        }
        else if (_engine.IsAlternateBufferActive)
        {
            if (EnableAlternateScreenWheelKeys)
            {
                var key = delta > 0 ? PlainKey.Up : PlainKey.Down;
                for (var i = 0; i < notches; i++)
                {
                    _engine.SendKey(key, PlainModifiers.None);
                }
            }
        }
        else
        {
            _engine.ScrollLines(Math.Sign(delta) * -notches * 3);
        }

        e.Handled = true;
    }

    private void BeginLocalSelection(MouseCoordinates coordinates)
    {
        if (!IsSelectionEnabled)
        {
            return;
        }

        if (!_engine.BeginSelection(_selection, coordinates.Row, coordinates.Column))
        {
            return;
        }

        _localSelectionActive = true;
        RequestRender();
    }

    private void ExtendLocalSelection(MouseCoordinates coordinates)
    {
        if (_engine.ExtendSelection(_selection, coordinates.Row, coordinates.Column))
        {
            RequestRender();
        }
    }

    private void SendMousePress(MouseButton button, MouseCoordinates coordinates)
    {
        if (_appMouseButtons.Add(button))
        {
            SendMouse(button, coordinates, MouseEventType.Down);
        }
    }

    private void ReleaseAppMouseButtons(MouseCoordinates coordinates)
    {
        ReleaseAppMouseButtons(coordinates, null);
    }

    private void ReleaseAppMouseButtons(MouseCoordinates coordinates, PointerPointProperties? properties)
    {
        var releasedButtons = _appMouseButtons
            .Where(button => properties is null || !IsMouseButtonPressed(properties, button))
            .ToArray();
        foreach (var button in releasedButtons)
        {
            SendMouse(button, coordinates, MouseEventType.Up);
            _appMouseButtons.Remove(button);
        }
    }

    private static bool IsMouseButtonPressed(PointerPointProperties properties, MouseButton button) => button switch
    {
        MouseButton.Left => properties.IsLeftButtonPressed,
        MouseButton.Middle => properties.IsMiddleButtonPressed,
        MouseButton.Right => properties.IsRightButtonPressed,
        _ => false,
    };

    private void SendMouse(MouseButton button, MouseCoordinates coordinates, MouseEventType eventType)
    {
        _lastMouseCoordinates = coordinates;
        _engine.SendMouse(
            button,
            coordinates.Column,
            coordinates.Row,
            coordinates.PixelX,
            coordinates.PixelY,
            eventType,
            CurrentModifiers);
    }

    private MouseCoordinates GetMouseCoordinates(Point position)
    {
        var size = _engine.Size;
        var metrics = _renderer.Metrics;
        var column = Math.Clamp((int)(position.X / metrics.CellWidth), 0, size.Cols - 1);
        var row = Math.Clamp((int)(position.Y / metrics.CellHeight), 0, size.Rows - 1);
        return new MouseCoordinates(
            column,
            row,
            Math.Max(0, (int)(position.X * RasterizationScaleSafe)),
            Math.Max(0, (int)(position.Y * RasterizationScaleSafe)));
    }

    private void CaptureTerminalPointer(Pointer pointer)
    {
        _capturedPointerId = pointer.PointerId;
        base.CapturePointer(pointer);
    }

    private bool IsCapturedPointer(Pointer pointer) => _capturedPointerId == pointer.PointerId;

    private void ReleaseCapturedPointer(Pointer pointer)
    {
        _capturedPointerId = null;
        ReleasePointerCapture(pointer);
    }

    private void OnCharacterReceived(object sender, CharacterReceivedRoutedEventArgs e)
    {
        if (_suppressNextCharacter)
        {
            _suppressNextCharacter = false;
            return;
        }

        if (_controlDown || _altDown || _windowsDown)
        {
            return;
        }

        var character = e.Character;
        if (character < 0x20 || character == 0x7F)
        {
            return;
        }

        // macOS reports function and special keys (arrows, F1-F20) as
        // private-use characters with no printable text behind them.
        if (character is >= '\uE000' and <= '\uF8FF')
        {
            return;
        }

        string text;
        if (char.IsHighSurrogate(character))
        {
            _pendingHighSurrogate = character;
            return;
        }

        if (_pendingHighSurrogate is { } high)
        {
            _pendingHighSurrogate = null;
            text = char.IsLowSurrogate(character)
                ? new string(new[] { high, character })
                : character.ToString();
        }
        else
        {
            text = character.ToString();
        }

        _engine.SendText(text);
        e.Handled = true;
    }

    private bool HandleKeyDown(KeyRoutedEventArgs e)
    {
        var modifiers = new PlainModifiers(_shiftDown, _controlDown, _altDown);
        var key = e.Key;

        if (EnableFontZoom
            && modifiers.Control
            && !modifiers.Alt
            && TryGetFontZoomDelta(key, modifiers, out var fontSizeDelta))
        {
            AdjustFontSize(fontSizeDelta);
            return true;
        }

        var commandDown = OperatingSystem.IsMacOS() && _windowsDown;
        if (commandDown && !modifiers.Control && !modifiers.Alt && !modifiers.Shift)
        {
            if (key == VirtualKey.V)
            {
                _suppressNextCharacter = true;
                _clipboard.Paste();
                return true;
            }

            if (key == VirtualKey.C)
            {
                _suppressNextCharacter = true;
                if (EnableSelectionCopyShortcuts && IsSelectionEnabled && _selection.HasSelection)
                {
                    CopySelectionToClipboard();
                }

                return true;
            }
        }

        if (key == VirtualKey.C && modifiers.Control && !modifiers.Shift && !modifiers.Alt)
        {
            _engine.SendChar('c', modifiers);
            return true;
        }

        if (key == VirtualKey.V && modifiers.Control && modifiers.Shift && !modifiers.Alt)
        {
            _clipboard.Paste();
            return true;
        }

        if (key == VirtualKey.V && modifiers.Control && !modifiers.Shift && !modifiers.Alt)
        {
            _engine.SendChar('v', modifiers);
            return true;
        }

        if (key == VirtualKey.Insert && modifiers.Shift && !modifiers.Control && !modifiers.Alt)
        {
            _clipboard.Paste();
            return true;
        }

        if (EnableSelectionCopyShortcuts
            && IsSelectionEnabled
            && ((key == VirtualKey.C && modifiers.Control && modifiers.Shift && !modifiers.Alt)
                || (key == VirtualKey.Insert && modifiers.Control && !modifiers.Shift && !modifiers.Alt)))
        {
            CopySelectionToClipboard();
            return true;
        }

        if (IsModifierKey(key))
        {
            if (!_pressedTerminalKeys.ContainsKey(key)
                && TryGetModifierKey(key, out var modifierKey, out var modifierCode))
            {
                _engine.SendKeyEvent(modifierKey, modifierCode, modifiers, KittyKeyboardEventType.Press);
                _pressedTerminalKeys[key] = new PressedTerminalKey(null, modifierKey, modifierCode, false);
            }

            return false;
        }

        if (TryMapSpecialKey(key, out var plainKey))
        {
            _engine.SendKeyEvent(plainKey, modifiers, KittyKeyboardEventType.Press);
            _pressedTerminalKeys[key] = new PressedTerminalKey(plainKey, string.Empty, string.Empty, true);
            return true;
        }

        if ((modifiers.Control || modifiers.Alt) && TryMapChordKey(key, modifiers, out var chordKey, out var chordCode))
        {
            _engine.SendKeyEvent(chordKey, chordCode, modifiers, KittyKeyboardEventType.Press);
            _pressedTerminalKeys[key] = new PressedTerminalKey(null, chordKey, chordCode, true);
            return true;
        }

        if (TryGetPrintableKey(key, modifiers, out var printableKey, out var printableCode))
        {
            var consumed = false;
#if !WASDK
            consumed = true;
#endif
            _pressedTerminalKeys[key] = new PressedTerminalKey(null, printableKey, printableCode, consumed);
            return consumed;
        }

        return false;
    }

    private void AdjustFontSize(int steps)
    {
        FontSize = Math.Max(1, FontSize + steps);
    }

    private static bool TryGetFontZoomDelta(VirtualKey key, PlainModifiers modifiers, out int delta)
    {
        if (key == VirtualKey.Add || (key == (VirtualKey)0xBB && modifiers.Shift))
        {
            delta = 1;
            return true;
        }

        if (key == VirtualKey.Subtract || (key == (VirtualKey)0xBD && !modifiers.Shift))
        {
            delta = -1;
            return true;
        }

        delta = 0;
        return false;
    }

    private void UpdateModifierState(VirtualKey key, bool down)
    {
        switch (key)
        {
            case VirtualKey.Shift:
            case VirtualKey.LeftShift:
            case VirtualKey.RightShift:
                _shiftDown = down;
                break;
            case VirtualKey.Control:
            case VirtualKey.LeftControl:
            case VirtualKey.RightControl:
                _controlDown = down;
                break;
            case VirtualKey.Menu:
            case VirtualKey.LeftMenu:
            case VirtualKey.RightMenu:
                _altDown = down;
                break;
            case VirtualKey.LeftWindows:
            case VirtualKey.RightWindows:
                _windowsDown = down;
                break;
        }
    }

    private static bool IsModifierKey(VirtualKey key) => key is
        VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
        or VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
        or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
        or VirtualKey.LeftWindows or VirtualKey.RightWindows;

    private static bool TryGetModifierKey(VirtualKey key, out string name, out string code)
    {
        (name, code) = key switch
        {
            VirtualKey.Shift or VirtualKey.LeftShift => ("Shift", "ShiftLeft"),
            VirtualKey.RightShift => ("Shift", "ShiftRight"),
            VirtualKey.Control or VirtualKey.LeftControl => ("Control", "ControlLeft"),
            VirtualKey.RightControl => ("Control", "ControlRight"),
            VirtualKey.Menu or VirtualKey.LeftMenu => ("Alt", "AltLeft"),
            VirtualKey.RightMenu => ("Alt", "AltRight"),
            VirtualKey.LeftWindows => ("Meta", "MetaLeft"),
            VirtualKey.RightWindows => ("Meta", "MetaRight"),
            _ => (string.Empty, string.Empty),
        };
        return name.Length > 0;
    }

    private static bool TryMapSpecialKey(VirtualKey key, out PlainKey plainKey)
    {
        switch (key)
        {
            case VirtualKey.Enter:
                plainKey = PlainKey.Enter;
                return true;
            case VirtualKey.Tab:
                plainKey = PlainKey.Tab;
                return true;
            case VirtualKey.Back:
                plainKey = PlainKey.Backspace;
                return true;
            case VirtualKey.Escape:
                plainKey = PlainKey.Escape;
                return true;
            case VirtualKey.Up:
                plainKey = PlainKey.Up;
                return true;
            case VirtualKey.Down:
                plainKey = PlainKey.Down;
                return true;
            case VirtualKey.Left:
                plainKey = PlainKey.Left;
                return true;
            case VirtualKey.Right:
                plainKey = PlainKey.Right;
                return true;
            case VirtualKey.Home:
                plainKey = PlainKey.Home;
                return true;
            case VirtualKey.End:
                plainKey = PlainKey.End;
                return true;
            case VirtualKey.PageUp:
                plainKey = PlainKey.PageUp;
                return true;
            case VirtualKey.PageDown:
                plainKey = PlainKey.PageDown;
                return true;
            case VirtualKey.Insert:
                plainKey = PlainKey.Insert;
                return true;
            case VirtualKey.Delete:
                plainKey = PlainKey.Delete;
                return true;
            case VirtualKey.F1:
                plainKey = PlainKey.F1;
                return true;
            case VirtualKey.F2:
                plainKey = PlainKey.F2;
                return true;
            case VirtualKey.F3:
                plainKey = PlainKey.F3;
                return true;
            case VirtualKey.F4:
                plainKey = PlainKey.F4;
                return true;
            case VirtualKey.F5:
                plainKey = PlainKey.F5;
                return true;
            case VirtualKey.F6:
                plainKey = PlainKey.F6;
                return true;
            case VirtualKey.F7:
                plainKey = PlainKey.F7;
                return true;
            case VirtualKey.F8:
                plainKey = PlainKey.F8;
                return true;
            case VirtualKey.F9:
                plainKey = PlainKey.F9;
                return true;
            case VirtualKey.F10:
                plainKey = PlainKey.F10;
                return true;
            case VirtualKey.F11:
                plainKey = PlainKey.F11;
                return true;
            case VirtualKey.F12:
                plainKey = PlainKey.F12;
                return true;
            default:
                plainKey = PlainKey.Enter;
                return false;
        }
    }

    private static bool TryGetPrintableKey(
        VirtualKey key,
        PlainModifiers modifiers,
        out string keyName,
        out string code)
    {
        if (key is >= VirtualKey.A and <= VirtualKey.Z)
        {
            var letter = (char)key;
            keyName = modifiers.Shift ? letter.ToString() : char.ToLowerInvariant(letter).ToString();
            code = $"Key{letter}";
            return true;
        }

        if (key is >= VirtualKey.Number0 and <= VirtualKey.Number9)
        {
            var digit = (char)key;
            keyName = modifiers.Shift ? GetShiftedDigit(digit) : digit.ToString();
            code = $"Digit{digit}";
            return true;
        }

        if (key is >= VirtualKey.NumberPad0 and <= VirtualKey.NumberPad9)
        {
            keyName = ((char)('0' + (key - VirtualKey.NumberPad0))).ToString();
            code = $"Numpad{key - VirtualKey.NumberPad0}";
            return true;
        }

        if (key == VirtualKey.Space)
        {
            keyName = " ";
            code = "Space";
            return true;
        }

        var punctuation = key switch
        {
            (VirtualKey)0xBA => (modifiers.Shift ? ":" : ";", "Semicolon"),
            (VirtualKey)0xBB => (modifiers.Shift ? "+" : "=", "Equal"),
            (VirtualKey)0xBC => (modifiers.Shift ? "<" : ",", "Comma"),
            (VirtualKey)0xBD => (modifiers.Shift ? "_" : "-", "Minus"),
            (VirtualKey)0xBE => (modifiers.Shift ? ">" : ".", "Period"),
            (VirtualKey)0xBF => (modifiers.Shift ? "?" : "/", "Slash"),
            (VirtualKey)0xC0 => (modifiers.Shift ? "~" : "`", "Backquote"),
            (VirtualKey)0xDB => (modifiers.Shift ? "{" : "[", "BracketLeft"),
            (VirtualKey)0xDC => (modifiers.Shift ? "|" : "\\", "Backslash"),
            (VirtualKey)0xDD => (modifiers.Shift ? "}" : "]", "BracketRight"),
            (VirtualKey)0xDE => (modifiers.Shift ? "\"" : "'", "Quote"),
            (VirtualKey)0xE2 => (modifiers.Shift ? "|" : "\\", "IntlBackslash"),
            VirtualKey.Add => ("+", "NumpadAdd"),
            VirtualKey.Subtract => ("-", "NumpadSubtract"),
            VirtualKey.Multiply => ("*", "NumpadMultiply"),
            VirtualKey.Divide => ("/", "NumpadDivide"),
            VirtualKey.Decimal => (".", "NumpadDecimal"),
            _ => (string.Empty, string.Empty),
        };
        if (punctuation.Item1.Length > 0)
        {
            keyName = punctuation.Item1;
            code = punctuation.Item2;
            return true;
        }

        keyName = string.Empty;
        code = string.Empty;
        return false;
    }

    private static string GetShiftedDigit(char digit) => digit switch
    {
        '0' => ")",
        '1' => "!",
        '2' => "@",
        '3' => "#",
        '4' => "$",
        '5' => "%",
        '6' => "^",
        '7' => "&",
        '8' => "*",
        '9' => "(",
        _ => digit.ToString(),
    };

    private static bool TryMapChordKey(VirtualKey key, PlainModifiers modifiers, out string keyName, out string code)
    {
        return TryGetPrintableKey(key, modifiers, out keyName, out code);
    }

    private bool ShouldRouteMouseToApplication() =>
        _engine.IsMouseReportingActive && (!_shiftDown || !IsSelectionEnabled);

    private void OnEngineTitleChanged(string title)
    {
        EnqueueOnUi(() =>
        {
            Title = title;
            TitleChanged?.Invoke(title);
        });
    }

    private void OnEngineTransportClosed()
    {
        _clipboard.CancelPending();
        EnqueueOnUi(() => TransportClosed?.Invoke());
    }

    private void EnqueueOnUi(Action action)
    {
        var queue = Volatile.Read(ref _dispatcherQueue);
        if (queue is null)
        {
            return;
        }

        if (queue.HasThreadAccess)
        {
            action();
        }
        else
        {
            queue.TryEnqueue(() => action());
        }
    }

    private void RequestRender()
    {
        var queue = Volatile.Read(ref _dispatcherQueue);
        if (queue is null)
        {
            return;
        }

        if (queue.HasThreadAccess)
        {
            RequestRenderOnUi();
            return;
        }

        if (Interlocked.Exchange(ref _postPending, 1) == 0)
        {
            queue.TryEnqueue(() =>
            {
                Volatile.Write(ref _postPending, 0);
                RequestRenderOnUi();
            });
        }
    }

    private void RequestRenderOnUi()
    {
        var now = Environment.TickCount64;
        if (now - _lastRenderTicks >= 33)
        {
            _lastRenderTicks = now;
            _renderDirty = false;
            _renderTimer.Stop();
            InvalidateDraw();
        }
        else
        {
            _renderDirty = true;
            if (!_renderTimer.IsEnabled)
            {
                _renderTimer.Start();
            }
        }
    }

    private void OnRenderTimerTick(object? sender, object e)
    {
        if (!_renderDirty)
        {
            _renderTimer.Stop();
            return;
        }

        _renderDirty = false;
        _lastRenderTicks = Environment.TickCount64;
        InvalidateDraw();
        _renderTimer.Stop();
    }

    private void InvalidateDraw()
    {
#if WASDK
        _wasdkCanvas.InvalidateSurface();
#else
        Invalidate();
#endif
    }

#if WASDK
    private void OnWasdkPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        lock (_engine.TerminalSyncRoot)
        {
            _renderer.Draw(e.Surface.Canvas, ActualWidth, ActualHeight, _engine.Terminal, _cursorBlinkOn, _hasFocus, _selection);
        }
    }
#endif

    private readonly record struct PressedTerminalKey(PlainKey? PlainKey, string Key, string Code, bool Consumed);

    private readonly record struct MouseCoordinates(int Column, int Row, int PixelX, int PixelY);
}
