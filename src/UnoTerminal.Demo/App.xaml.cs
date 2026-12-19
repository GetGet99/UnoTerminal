namespace UnoTerminal.Demo;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var window = new Window
        {
            Title = "UnoTerminal Demo",
            Content = new MainWindow(),
        };
        window.Activate();
    }
}
