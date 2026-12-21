using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UnoTerminal.Demo.Transport;
using UnoTerminal.FE;

namespace UnoTerminal.Demo;

public partial class MainWindow : UserControl
{
    private PortaTerminalTransport? _transport;
    private bool _started;

    public MainWindow()
    {
        InitializeComponent();
        OptionsButton.Click += OnOptionsButtonClick;
        FontSizeBox.ValueChanged += OnNumberBoxChanged;
        ScrollbackBox.ValueChanged += OnNumberBoxChanged;
        SelectionCheckBox.Checked += OnCheckBoxChanged;
        SelectionCheckBox.Unchecked += OnCheckBoxChanged;
        CopyShortcutsCheckBox.Checked += OnCheckBoxChanged;
        CopyShortcutsCheckBox.Unchecked += OnCheckBoxChanged;
        AlternateWheelCheckBox.Checked += OnCheckBoxChanged;
        AlternateWheelCheckBox.Unchecked += OnCheckBoxChanged;
        ImageFilePasteCheckBox.Checked += OnCheckBoxChanged;
        ImageFilePasteCheckBox.Unchecked += OnCheckBoxChanged;
        ClipboardWritesCheckBox.Checked += OnCheckBoxChanged;
        ClipboardWritesCheckBox.Unchecked += OnCheckBoxChanged;
        ShortcutPriorityPicker.SelectionChanged += OnSelectionChanged;
        ClipboardReadPolicyPicker.SelectionChanged += OnSelectionChanged;
        TerminalView.ClipboardReadConsentCallback = ConfirmClipboardReadAsync;
        ApplyTerminalOptions();
        TerminalView.Loaded += OnTerminalLoaded;
        TerminalView.TitleChanged += OnTerminalTitleChanged;
        TerminalView.TransportClosed += OnTerminalTransportClosed;
        Unloaded += (_, _) => _transport?.Dispose();
    }

    private void OnOptionsButtonClick(object sender, RoutedEventArgs e)
    {
        var isVisible = OptionsPanel.Visibility == Visibility.Visible;
        OptionsPanel.Visibility = isVisible ? Visibility.Collapsed : Visibility.Visible;
        OptionsButton.Content = isVisible ? "Terminal options" : "Hide options";
    }

    private void OnNumberBoxChanged(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        ApplyTerminalOptions();
    }

    private void OnCheckBoxChanged(object sender, RoutedEventArgs e)
    {
        ApplyTerminalOptions();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ApplyTerminalOptions();
    }

    private void ApplyTerminalOptions()
    {
        if (double.IsFinite(FontSizeBox.Value))
        {
            TerminalView.FontSize = FontSizeBox.Value;
        }

        if (double.IsFinite(ScrollbackBox.Value))
        {
            TerminalView.Scrollback = (int)Math.Round(ScrollbackBox.Value);
        }

        TerminalView.IsSelectionEnabled = SelectionCheckBox.IsChecked == true;
        TerminalView.EnableSelectionCopyShortcuts = CopyShortcutsCheckBox.IsChecked == true;
        TerminalView.EnableAlternateScreenWheelKeys = AlternateWheelCheckBox.IsChecked == true;
        TerminalView.ImageFilePasteCallback = ImageFilePasteCheckBox.IsChecked == true
            ? WritePastedImageAsync
            : null;
        TerminalView.AllowClipboardWrites = ClipboardWritesCheckBox.IsChecked == true;
        TerminalView.ShortcutPriority = ShortcutPriorityPicker.SelectedIndex == 1
            ? TerminalShortcutPriority.TerminalWins
            : TerminalShortcutPriority.HostWins;
        TerminalView.ClipboardReadPolicy = ClipboardReadPolicyPicker.SelectedIndex switch
        {
            0 => ClipboardReadPolicy.Never,
            2 => ClipboardReadPolicy.Always,
            _ => ClipboardReadPolicy.Callback,
        };
    }

    private static async Task<string?> WritePastedImageAsync(byte[] pngBytes, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Path.GetTempPath(), $"UnoTerminal-{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(path, pngBytes, cancellationToken);
        return path;
    }

    private async Task<bool> ConfirmClipboardReadAsync(
        TerminalClipboardReadRequest request,
        CancellationToken cancellationToken)
    {
        var dialog = new ContentDialog
        {
            Title = "Terminal clipboard request",
            Content = $"Allow this app to read the clipboard?\nTarget: {request.Target}\nFormat: {request.MimeType}",
            PrimaryButtonText = "Allow once",
            CloseButtonText = "Deny",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = TerminalView.XamlRoot,
        };
        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary && !cancellationToken.IsCancellationRequested;
    }

    private async void OnTerminalLoaded(object sender, RoutedEventArgs e)
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _transport = new PortaTerminalTransport();
        TerminalView.AttachTransport(_transport);

        var size = _transport.LastSize;
        var options = ShellLauncher.CreateOptions(size.Cols, size.Rows);
        try
        {
            await _transport.StartAsync(options);
            StatusText.Text = $"Running {options.App} (pid {_transport.Pid}) at {size.Cols}x{size.Rows}";
            TerminalView.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Failed to start shell: {ex.Message}";
        }
    }

    private void OnTerminalTitleChanged(string title)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            StatusText.Text = title;
        }
    }

    private void OnTerminalTransportClosed()
    {
        var exitCode = _transport?.ExitCode;
        StatusText.Text = exitCode is { } code
            ? $"Shell exited with code {code}. Close the window to quit."
            : "Shell exited.";
    }
}
