namespace LanguageSwitcher;

internal enum LaunchIntent
{
    Normal,
    Background,
    ShowSettings
}

internal sealed class SingleInstanceCoordinator : IDisposable
{
    private const string DefaultInstanceName =
        "LanguageSwitcher.v09";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activationEvent;
    private readonly EventWaitHandle _showSettingsEvent;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly bool _ownsMutex;
    private Task? _listener;
    private bool _disposed;

    public SingleInstanceCoordinator(
        string instanceName = DefaultInstanceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceName);

        var mutexName = $@"Local\{instanceName}.Mutex";
        var activationEventName =
            $@"Local\{instanceName}.Activate";

        _mutex = new Mutex(
            initiallyOwned: true,
            mutexName,
            out var createdNew);
        _ownsMutex = createdNew;
        IsPrimaryInstance = createdNew;
        _activationEvent = new EventWaitHandle(
            initialState: false,
            EventResetMode.AutoReset,
            activationEventName);
        _showSettingsEvent = new EventWaitHandle(
            initialState: false,
            EventResetMode.AutoReset,
            $@"Local\{instanceName}.ShowSettings");
    }

    public event Action<LaunchIntent>? ActivationRequested;

    public bool IsPrimaryInstance { get; }

    public void StartListening()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!IsPrimaryInstance || _listener is not null)
        {
            return;
        }

        _listener = Task.Run(Listen);
    }

    public void NotifyPrimaryInstance(LaunchIntent intent)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!IsPrimaryInstance && intent != LaunchIntent.Background)
        {
            (intent == LaunchIntent.ShowSettings ? _showSettingsEvent : _activationEvent).Set();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancellation.Cancel();
        if (_listener is not null)
        {
            _activationEvent.Set();
        }

        try
        {
            _listener?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException exception)
            when (exception.InnerExceptions.All(inner =>
                inner is OperationCanceledException))
        {
            // Штатная остановка ожидания.
        }

        if (_ownsMutex)
        {
            _mutex.ReleaseMutex();
        }

        _activationEvent.Dispose();
        _showSettingsEvent.Dispose();
        _mutex.Dispose();
        _cancellation.Dispose();
    }

    private void Listen()
    {
        var waitHandles = new WaitHandle[]
        {
            _activationEvent,
            _showSettingsEvent,
            _cancellation.Token.WaitHandle
        };

        while (!_cancellation.IsCancellationRequested)
        {
            var signaled = WaitHandle.WaitAny(waitHandles);
            if (signaled == 2 || _cancellation.IsCancellationRequested)
            {
                return;
            }

            try
            {
                ActivationRequested?.Invoke(signaled == 1 ? LaunchIntent.ShowSettings : LaunchIntent.Normal);
            }
            catch
            {
                // Повторный запуск не должен остановить основную копию.
            }
        }
    }
}
