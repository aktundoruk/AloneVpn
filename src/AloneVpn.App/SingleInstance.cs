namespace AloneVpn.App;

/// <summary>
/// Makes sure only one copy of the app runs per desktop session. The app can
/// sit hidden beside the clock; someone who starts it again from the Start
/// menu expects its window, not a second copy with a second icon. A second
/// copy therefore asks the first to show itself and leaves.
///
/// Works through a named event, which only Windows has; elsewhere every start
/// simply gets its own copy, as before.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly EventWaitHandle? _signal;
    private volatile bool _disposed;

    private SingleInstance(EventWaitHandle? signal)
    {
        _signal = signal;
        if (signal is null)
            return;

        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    signal.WaitOne();
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                if (_disposed)
                    return;
                Activated?.Invoke();
            }
        })
        {
            IsBackground = true,
            Name = "second-launch listener",
        };
        thread.Start();
    }

    /// <summary>Another copy was started. Raised on a background thread.</summary>
    public event Action? Activated;

    /// <summary>
    /// Returns null when another copy is already running under <paramref name="name"/>;
    /// that copy has then been told to show its window.
    /// </summary>
    public static SingleInstance? TryAcquire(string? name)
    {
        if (name is null || !OperatingSystem.IsWindows())
            return new SingleInstance(null);

        try
        {
            var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + name, out var created);
            if (created)
                return new SingleInstance(signal);

            signal.Set();
            signal.Dispose();
            return null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            // The name is taken by something we may not open: run as a copy of our own.
            return new SingleInstance(null);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _signal?.Set();
        }
        catch (ObjectDisposedException)
        {
        }

        _signal?.Dispose();
    }
}
