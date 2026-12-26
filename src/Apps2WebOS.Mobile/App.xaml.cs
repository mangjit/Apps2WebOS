namespace Apps2WebOS.Mobile;

public partial class App : Application
{
    private readonly IServiceProvider _services;

    public App(IServiceProvider services)
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Dark;
        _services = services;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        try
        {
            var shell = _services.GetRequiredService<AppShell>();
            return new Window(shell);
        }
        catch (Exception ex)
        {
            return new Window(BuildFallbackErrorPage(ex));
        }
    }

    private static ContentPage BuildFallbackErrorPage(Exception ex)
    {
        var details = ex.ToString();
        var copyBtn = new Button { Text = "Copy Error Details" };
        copyBtn.Clicked += async (_, _) =>
        {
            try { await Clipboard.Default.SetTextAsync(details); } catch { }
        };

        return new ContentPage
        {
            BackgroundColor = Color.FromArgb("#111318"),
            Content = new ScrollView
            {
                Content = new VerticalStackLayout
                {
                    Padding = 20,
                    Spacing = 12,
                    Children =
                    {
                        new Label { Text = "Apps2WebOS Startup Diagnostics", FontSize = 18, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                        copyBtn,
                        new Label { Text = details, FontSize = 11, TextColor = Color.FromArgb("#FF8888") }
                    }
                }
            }
        };
    }
}
