using System.IO;
using Serilog;

namespace Silo.Providers.Format.Tables;

/// <summary>
///     Tells when a file changes (written, replaced, renamed or deleted; a database's <c>-wal</c>/<c>.wal</c> beside it counts).
///     Watching starts with the first handler and stops with the last, so an object that has one costs nothing until someone
///     listens; a burst of writes is told once, after it settles. Handlers run on a pool thread.
/// </summary>
public sealed class FileChangeNotifier(string path, System.Action? invalidate = null)
{
    private const int SettleMilliseconds = 300;

    private readonly Lock    _gate = new();
    private          System.Action? _handlers;
    private          FileSystemWatcher? _watcher;
    private          Timer?  _settle;

    public void Add(System.Action? handler)
    {
        if (handler is null) return;

        lock (_gate)
        {
            _handlers += handler;
            if (_watcher is null) Start();
        }
    }

    public void Remove(System.Action? handler)
    {
        if (handler is null) return;

        lock (_gate)
        {
            _handlers -= handler;
            if (_handlers is null) Stop();
        }
    }

    // with the gate held
    private void Start()
    {
        try
        {
            string full = Path.GetFullPath(path);
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(full)!, Path.GetFileName(full) + "*")
                       {
                           NotifyFilter        = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                           EnableRaisingEvents = true
                       };
            _watcher.Changed += (_, _) => Poke();
            _watcher.Created += (_, _) => Poke();
            _watcher.Deleted += (_, _) => Poke();
            _watcher.Renamed += (_, _) => Poke();
            _settle = new Timer(_ => Tell());
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Debug(ex, "{Path} cannot be watched", path);
            _watcher = null;
        }
    }

    // with the gate held
    private void Stop()
    {
        _watcher?.Dispose();
        _watcher = null;
        _settle?.Dispose();
        _settle = null;
    }

    private void Poke()
    {
        lock (_gate) _settle?.Change(SettleMilliseconds, Timeout.Infinite);
    }

    private void Tell()
    {
        System.Action? handlers;
        lock (_gate) handlers = _handlers;

        invalidate?.Invoke();
        handlers?.Invoke();
    }
}
