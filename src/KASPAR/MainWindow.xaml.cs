using KASPAR.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace KASPAR;

/// <summary>
/// The application window. This hosts a Frame that displays pages. Add your
/// UI and logic to MainPage.xaml / MainPage.xaml.cs instead of here so you
/// can use Page features such as navigation events and the Loaded lifecycle.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        // The app is always dark; without this the minimize and close buttons follow the Windows theme.
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.Dark;

        // Not a relative path: the elevated instance does not start in the app's folder.
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        WindowPlacement.CenterOnScreen(this, 960, 680);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 760;
            presenter.PreferredMinimumHeight = 520;
        }

        // A repair stops services and starts them again at the end, so the app must not go away in between.
        AppWindow.Closing += (_, args) =>
        {
            if (RunProgressDialog.Working is { } dialog)
            {
                args.Cancel = true;
                dialog.AskToWait();
            }
        };

        // Navigate the root frame to the main page on startup.
        RootFrame.Navigate(typeof(MainPage));
    }
}
