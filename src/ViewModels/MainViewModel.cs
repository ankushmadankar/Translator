using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Translator.Models;
using Translator.Services;
using Keys = System.Windows.Forms.Keys;

namespace Translator.ViewModels;

/// <summary>
/// Manages state, commands, and translation workflow orchestration for the main window.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private const int MaxResults = 100;

    private readonly AppSettings _settings;
    private readonly TranslationPipeline _pipeline;
    private readonly LiveTranscriber _live;
    private readonly IClipboardService _clipboard;
    private readonly SynchronizationContext? _uiContext;
    private readonly List<TranslationResult> _results = new();

    private bool _closing;
    private bool _isRecording;
    private bool _isReady;
    private bool _isLoading;
    private bool _isLive;
    private bool _liveSwitching;
    private AudioSource _audioSource;
    private QualityMode _quality;
    private string _statusText = "Starting...";
    private string _holdButtonText = "Loading translation model...";

    /// <summary>
    /// Initializes a new instance of the <see cref="MainViewModel"/> class using persisted settings and the Windows clipboard.
    /// </summary>
    public MainViewModel()
        : this(AppSettings.Load(), new WindowsClipboardService())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MainViewModel"/> class with explicit dependencies.
    /// </summary>
    public MainViewModel(AppSettings settings, IClipboardService clipboard)
    {
        _settings = settings;
        _clipboard = clipboard;
        _uiContext = SynchronizationContext.Current;
        _pipeline = new TranslationPipeline(settings);
        _live = new LiveTranscriber(settings, _pipeline);
        _audioSource = settings.AudioSource;
        _quality = settings.Quality;

        StartClipCommand = new RelayCommand(StartClip, () => IsReady && !IsRecording && !_closing);
        StopClipCommand = new AsyncRelayCommand(StopClipAsync, () => IsRecording);
        ClearCommand = new RelayCommand(ClearResults, () => _results.Count > 0);
        CopyAllCommand = new RelayCommand(CopyAllResults, () => _results.Count > 0);
        ToggleLiveCommand = new RelayCommand(
            () => IsLive = !IsLive,
            () => IsReady && !_closing);

        _pipeline.CaptureFailed += OnCaptureFailed;
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Raised when pipeline initialization fails during startup.
    /// </summary>
    public event EventHandler<Exception>? StartupFailed;

    /// <summary>
    /// Gets the command that begins a push-to-talk recording clip.
    /// </summary>
    public ICommand StartClipCommand { get; }

    /// <summary>
    /// Gets the command that stops the active recording clip and translates it.
    /// </summary>
    public ICommand StopClipCommand { get; }

    /// <summary>
    /// Gets the command that clears all displayed translation results.
    /// </summary>
    public ICommand ClearCommand { get; }

    /// <summary>
    /// Gets the command that copies all displayed translation results to the clipboard.
    /// </summary>
    public ICommand CopyAllCommand { get; }

    /// <summary>
    /// Gets the command that toggles continuous live translation on or off.
    /// </summary>
    public ICommand ToggleLiveCommand { get; }

    /// <summary>
    /// Gets the configured hold-to-translate key.
    /// </summary>
    public Keys HoldKey => _settings.HoldKey;

    /// <summary>
    /// Gets the configured hotkey text for toggling live translation.
    /// </summary>
    public string LiveToggleKey => _settings.LiveToggleKey;

    /// <summary>
    /// Gets the current status line shown to the user.
    /// </summary>
    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    /// <summary>
    /// Gets the current label displayed on the hold-to-translate button.
    /// </summary>
    public string HoldButtonText
    {
        get => _holdButtonText;
        private set => Set(ref _holdButtonText, value);
    }

    /// <summary>
    /// Gets a value indicating whether a push-to-talk clip is currently recording.
    /// </summary>
    public bool IsRecording
    {
        get => _isRecording;
        private set
        {
            if (Set(ref _isRecording, value))
            {
                UpdateCommandStates();
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether audio capture and the Whisper model are ready for use.
    /// </summary>
    public bool IsReady
    {
        get => _isReady;
        private set
        {
            if (Set(ref _isReady, value))
            {
                UpdateCommandStates();
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether the user can change quality mode.
    /// </summary>
    public bool IsQualityEnabled => IsReady && !_isLoading && !IsRecording;

    /// <summary>
    /// Gets or sets the selected audio capture source.
    /// </summary>
    public AudioSource AudioSource
    {
        get => _audioSource;
        set
        {
            if (value != _audioSource)
            {
                _ = SwitchSourceAsync(value);
            }
        }
    }

    /// <summary>
    /// Gets or sets the selected translation quality mode.
    /// </summary>
    public QualityMode Quality
    {
        get => _quality;
        set
        {
            if (value != _quality)
            {
                _ = SwitchQualityAsync(value);
            }
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether continuous live translation is enabled.
    /// </summary>
    public bool IsLive
    {
        get => _isLive;
        set
        {
            if (value != _isLive)
            {
                _ = SetLiveAsync(value);
            }
        }
    }

    /// <summary>
    /// Gets the display label for the Accurate quality option.
    /// </summary>
    public string AccurateLabel => $"Accurate ({_settings.AccurateModel})";

    /// <summary>
    /// Gets the display label for the Fast quality option.
    /// </summary>
    public string FastLabel => $"Fast ({_settings.FastModel})";

    /// <summary>
    /// Gets the display label for the live translation toggle control.
    /// </summary>
    public string LiveLabel => string.IsNullOrWhiteSpace(_settings.LiveToggleKey)
        ? "Live translation"
        : $"Live translation ({_settings.LiveToggleKey})";

    /// <summary>
    /// Gets the formatted transcript text of all stored translation results, newest first.
    /// </summary>
    public string ResultsText => string.Join(Environment.NewLine + Environment.NewLine, _results);

    /// <summary>
    /// Starts audio capture and loads the active Whisper model.
    /// </summary>
    public async Task InitializeAsync()
    {
        if (_isReady || _isLoading)
        {
            return;
        }

        _isLoading = true;
        OnPropertyChanged(nameof(IsQualityEnabled));
        try
        {
            await _pipeline.InitializeAsync(new Progress<string>(text => StatusText = text));
            IsReady = true;
            ShowReady();
        }
        catch (Exception ex)
        {
            StatusText = "Startup failed: " + ex.Message;
            HoldButtonText = "Unable to start";
            StartupFailed?.Invoke(this, ex);
        }
        finally
        {
            _isLoading = false;
            OnPropertyChanged(nameof(IsQualityEnabled));
        }
    }

    private void StartClip()
    {
        if (!IsReady || IsRecording || _closing)
        {
            return;
        }

        try
        {
            _pipeline.BeginClip();
            IsRecording = true;
            HoldButtonText = $"Recording... release to translate ({_settings.HoldKey})";
            StatusText = "Recording speech...";
            OnPropertyChanged(nameof(IsQualityEnabled));
        }
        catch (Exception ex)
        {
            StatusText = "Could not start recording: " + ex.Message;
        }
    }

    private async Task StopClipAsync()
    {
        if (!IsRecording)
        {
            return;
        }

        IsRecording = false;
        HoldButtonText = $"Hold to translate ({_settings.HoldKey})";
        OnPropertyChanged(nameof(IsQualityEnabled));

        try
        {
            var result = await _pipeline.FinishClipAsync(new Progress<string>(text => StatusText = text));
            if (result.Result is not null)
            {
                AddResult(result.Result);
            }

            StatusText = result.Status;
        }
        catch (OperationCanceledException)
        {
            // Expected when the app shuts down mid-translation.
        }
        catch (Exception ex)
        {
            StatusText = "Translation failed: " + ex.Message;
        }
        finally
        {
            if (!IsLive)
            {
                ShowReady();
            }
        }
    }

    private async Task SwitchQualityAsync(QualityMode next)
    {
        if (!IsReady || IsRecording || _isLoading)
        {
            OnPropertyChanged(nameof(Quality));
            return;
        }

        var previous = _quality;
        _quality = next;
        _isLoading = true;
        OnPropertyChanged(nameof(Quality));
        OnPropertyChanged(nameof(IsQualityEnabled));

        try
        {
            await _pipeline.SwitchQualityAsync(next, new Progress<string>(text => StatusText = text));
            OnPropertyChanged(nameof(AccurateLabel));
            OnPropertyChanged(nameof(FastLabel));
            ShowReady();
        }
        catch (Exception ex)
        {
            _quality = previous;
            OnPropertyChanged(nameof(Quality));
            StatusText = $"Could not switch to {next}: {ex.Message}";
        }
        finally
        {
            _isLoading = false;
            OnPropertyChanged(nameof(IsQualityEnabled));
        }
    }

    private Task SwitchSourceAsync(AudioSource next)
    {
        if (!IsReady || IsRecording || IsLive)
        {
            OnPropertyChanged(nameof(AudioSource));
            return Task.CompletedTask;
        }

        try
        {
            _pipeline.SwitchSource(next);
            _audioSource = next;
            OnPropertyChanged(nameof(AudioSource));
            ShowReady();
        }
        catch (Exception ex)
        {
            OnPropertyChanged(nameof(AudioSource));
            StatusText = $"Could not open {next}: {ex.Message}";
        }

        return Task.CompletedTask;
    }

    private async Task SetLiveAsync(bool enabled)
    {
        if (_liveSwitching || !IsReady || _closing)
        {
            OnPropertyChanged(nameof(IsLive));
            return;
        }

        _liveSwitching = true;
        try
        {
            if (enabled)
            {
                await _live.StartAsync(
                    new Progress<string>(text => StatusText = text),
                    new Progress<ClipOutcome>(OnLiveResult));
                _isLive = true;
            }
            else
            {
                _isLive = false;
                OnPropertyChanged(nameof(IsLive));
                StatusText = "Live: finishing the current phrase...";
                await _live.StopAsync();
            }

            OnPropertyChanged(nameof(IsLive));
            ShowReady();
        }
        catch (Exception ex)
        {
            _isLive = false;
            OnPropertyChanged(nameof(IsLive));
            StatusText = "Live translation failed: " + ex.Message;
        }
        finally
        {
            _liveSwitching = false;
        }
    }

    private void OnLiveResult(ClipOutcome outcome)
    {
        if (outcome.Result is not null)
        {
            AddResult(outcome.Result);
        }

        if (IsLive && !IsRecording)
        {
            StatusText = "Live: " + outcome.Status;
        }
    }

    private void AddResult(TranslationResult result)
    {
        _results.Insert(0, result);
        if (_results.Count > MaxResults)
        {
            _results.RemoveAt(_results.Count - 1);
        }

        OnPropertyChanged(nameof(ResultsText));
        UpdateCommandStates();
    }

    private void ClearResults()
    {
        _results.Clear();
        OnPropertyChanged(nameof(ResultsText));
        UpdateCommandStates();
    }

    private void CopyAllResults()
    {
        if (_results.Count > 0 && _clipboard.TrySetText(ResultsText))
        {
            StatusText = "Translations copied to clipboard.";
        }
    }

    private void ShowReady()
    {
        if (!IsReady)
        {
            return;
        }

        HoldButtonText = $"Hold to translate ({_settings.HoldKey})";
        StatusText = IsLive
            ? $"Live: listening ({_pipeline.EngineName}). {_pipeline.DeviceName}"
            : $"Ready ({_pipeline.EngineName}). Listening to: {_pipeline.DeviceName}";
    }

    private void OnCaptureFailed(object? sender, Exception ex)
    {
        void SetStatus()
        {
            StatusText = "Audio capture stopped: " + ex.Message;
        }

        if (_uiContext is null || SynchronizationContext.Current == _uiContext)
        {
            SetStatus();
        }
        else
        {
            _uiContext.Post(_ => SetStatus(), null);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _closing = true;
        UpdateCommandStates();

        try
        {
            if (_live.IsRunning)
            {
                await _live.StopAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Write("Could not finish live translation during close: " + ex.Message);
        }

        _live.Dispose();
        _pipeline.CaptureFailed -= OnCaptureFailed;
        _pipeline.Dispose();
    }

    private void UpdateCommandStates()
    {
        (StartClipCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (StopClipCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ToggleLiveCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (ClearCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (CopyAllCommand as RelayCommand)?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(IsQualityEnabled));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>
/// Abstraction for writing text to the system clipboard.
/// </summary>
public interface IClipboardService
{
    /// <summary>
    /// Attempts to place the specified text on the clipboard.
    /// </summary>
    bool TrySetText(string text);
}

/// <summary>
/// Default <see cref="IClipboardService"/> implementation backed by the Windows clipboard.
/// </summary>
public sealed class WindowsClipboardService : IClipboardService
{
    /// <inheritdoc />
    public bool TrySetText(string text)
    {
        return ClipboardService.TrySetText(text);
    }
}

/// <summary>
/// Synchronous <see cref="ICommand"/> implementation that delegates execution to an action.
/// </summary>
public sealed class RelayCommand(Action action, Func<bool>? canExecute = null) : ICommand
{
    /// <inheritdoc />
    public event EventHandler? CanExecuteChanged;

    /// <inheritdoc />
    public bool CanExecute(object? parameter)
    {
        return canExecute?.Invoke() ?? true;
    }

    /// <inheritdoc />
    public void Execute(object? parameter)
    {
        action();
    }

    /// <summary>
    /// Notifies bound controls to re-evaluate <see cref="CanExecute"/>.
    /// </summary>
    public void RaiseCanExecuteChanged()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// Asynchronous <see cref="ICommand"/> implementation that prevents re-entrant execution while running.
/// </summary>
public sealed class AsyncRelayCommand(Func<Task> action, Func<bool>? canExecute = null) : ICommand
{
    private bool _isExecuting;

    /// <inheritdoc />
    public event EventHandler? CanExecuteChanged;

    /// <inheritdoc />
    public bool CanExecute(object? parameter)
    {
        return !_isExecuting && (canExecute?.Invoke() ?? true);
    }

    /// <inheritdoc />
    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        _isExecuting = true;
        RaiseCanExecuteChanged();
        try
        {
            await action();
        }
        finally
        {
            _isExecuting = false;
            RaiseCanExecuteChanged();
        }
    }

    /// <summary>
    /// Notifies bound controls to re-evaluate <see cref="CanExecute"/>.
    /// </summary>
    public void RaiseCanExecuteChanged()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
