namespace RevitAgent.Host
{
    using System;
    using System.ComponentModel;
    using System.Runtime.InteropServices;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Input;
    using System.Windows.Interop;
    using RevitAgent.Host.Services;
    using RevitAgent.Host.ViewModels;

    /// <summary>
    /// Pure View code-behind for MainWindow.xaml.
    /// All business logic, automation, and IPC orchestration is delegated to MainViewModel.
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _viewModel;
        private readonly UiTicker _ticker;

        public MainWindow(MainViewModel viewModel, IThemeService? theme = null)
        {
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = _viewModel;

            if (theme is not null)
            {
                SourceInitialized += (_, _) => PaintTitleBar(theme.ActiveTheme);
                theme.ThemeChanged += active => Dispatcher.BeginInvoke(() => PaintTitleBar(active));
            }

            InitializeComponent();

            _ticker = new UiTicker(Dispatcher, TimeSpan.FromSeconds(1), _viewModel.OnTick);

            PreviewKeyDown += MainWindow_PreviewKeyDown;
            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
        }

        /// <summary>The title bar belongs to Windows; ask it for the dark one with the dark theme.</summary>
        private void PaintTitleBar(string theme)
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
            {
                var dark = theme == ThemeService.ThemeDark ? 1 : 0;
                _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int));

                // Windows 10 only draws the new colour when the bar changes between active and inactive.
                _ = SendMessage(handle, NcActivate, IsActive ? 0 : 1, 0);
                _ = SendMessage(handle, NcActivate, IsActive ? 1 : 0, 0);
            }
        }

        private const int UseImmersiveDarkMode = 20;
        private const int NcActivate = 0x0086;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern nint SendMessage(IntPtr window, int message, nint wParam, nint lParam);

        /// <summary>Esc closes the open box, except while a list in it is dropped down (then it closes the list).</summary>
        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _viewModel.HasOverlay && Keyboard.FocusedElement is not ComboBoxItem)
            {
                _viewModel.CloseOverlayCommand.Execute(null);
                e.Handled = true;
            }
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            _ticker.Start();
            await _viewModel.InitializeAsync();
        }

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            _ticker.Dispose();
        }
    }
}
