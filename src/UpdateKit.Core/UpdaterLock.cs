namespace UpdateKit;

/// <summary>
/// The mutex shared by the helper and rollback-on-launch.
/// This is <c>&lt;App&gt;.UpdateKit.Lock</c> in the Local\ namespace.
/// The helper never creates or acquires <c>&lt;App&gt;.Running</c>.
/// </summary>
public sealed class UpdaterLock : IDisposable
{
    private readonly Mutex _mutex;
    private bool _released;

    private UpdaterLock(Mutex mutex) => _mutex = mutex;

    public static string MutexName(string runningMutexName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runningMutexName);
        var app = runningMutexName;
        const string suffix = ".Running";
        if (app.EndsWith(suffix, StringComparison.Ordinal))
        {
            app = app[..^suffix.Length];
        }

        if (app.Length == 0)
        {
            throw new ArgumentException("The mutex name is empty.", nameof(runningMutexName));
        }

        return @"Local\" + Sanitize(app + ".UpdateKit.Lock");
    }

    /// <summary>
    /// Acquires the updater lock. Returns null when the wait times out.
    /// An abandoned mutex (the previous owner crashed) is taken so rollback can continue.
    /// Call <see cref="Dispose"/> on the thread that acquired the lock.
    /// </summary>
    public static UpdaterLock? Acquire(string runningMutexName, TimeSpan timeout)
    {
        var name = MutexName(runningMutexName);
        Mutex mutex;
        try
        {
            mutex = new Mutex(initiallyOwned: false, name);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException
            or WaitHandleCannotBeOpenedException
            or ArgumentException)
        {
            return null;
        }

        try
        {
            if (!mutex.WaitOne(timeout))
            {
                mutex.Dispose();
                return null;
            }
        }
        catch (AbandonedMutexException)
        {
            // WaitOne grants ownership when the previous owner abandoned the mutex.
        }

        return new UpdaterLock(mutex);
    }

    public void Dispose()
    {
        if (_released)
        {
            return;
        }

        _released = true;
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Released from a different thread. The handle is still closed below.
        }
        finally
        {
            _mutex.Dispose();
        }
    }

    private static string Sanitize(string name)
    {
        var chars = new char[Math.Min(name.Length, 200)];
        for (var index = 0; index < chars.Length; index++)
        {
            var character = name[index];
            chars[index] = character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-'
                ? character
                : '_';
        }

        return new string(chars);
    }
}
