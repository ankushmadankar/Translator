using System.ComponentModel;
using System.Windows;
using Translator.Services;
using Translator.ViewModels;

namespace Translator.Views;

/// <summary>
/// Hosts the <see cref="MainViewModel"/> and manages WPF window, keyboard hook, and global hotkey lifecycles.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private KeyboardHook? _keyboard;
    private GlobalHotkey? _liveKey;
    private bool _initialized;
    private bool _closing;
    private bool _allowClose;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
        Loaded += OnLoaded;
        Closing += OnClosing;
        _viewModel.StartupFailed += OnStartupFailed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        try
        {
            _keyboard = new KeyboardHook(_viewModel.HoldKey);
            _keyboard.Pressed += (_, _) =>
            {
                Dispatcher.BeginInvoke(() => _viewModel.StartClipCommand.Execute(null));
            };
            _keyboard.Released += (_, _) =>
            {
                Dispatcher.BeginInvoke(() => _viewModel.StopClipCommand.Execute(null));
            };

            _liveKey = new GlobalHotkey(_viewModel.LiveToggleKey, _viewModel.HoldKey);
            _liveKey.Pressed += (_, _) =>
            {
                Dispatcher.BeginInvoke(() => _viewModel.ToggleLiveCommand.Execute(null));
            };
        }
        catch (Exception ex)
        {
            _viewModel.StartupFailed -= OnStartupFailed;
            MessageBox.Show(
                this,
                ex.Message,
                "Translator input setup failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        await _viewModel.InitializeAsync();
    }

    private void OnStartupFailed(object? sender, Exception ex)
    {
        MessageBox.Show(
            this,
            ex.Message,
            "Translator could not start",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        // Cancel the initial close so async disposal finishes cleanly before the window tears down.
        e.Cancel = true;
        if (_closing)
        {
            return;
        }

        _closing = true;
        _keyboard?.Dispose();
        _liveKey?.Dispose();
        _viewModel.StartupFailed -= OnStartupFailed;

        await _viewModel.DisposeAsync();
        _allowClose = true;
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }
}
