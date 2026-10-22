using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace DesktopBox.Services;

public sealed class DesktopWatcherService : IDesktopWatcherService
{
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly ConcurrentDictionary<string, Timer> _pendingCreated = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private bool _isEnabled = true;
    private bool _disposed;

    public event Action<string>? FileCreated;
    public event Action<string>? FileDeleted;
    public event Action<string, string>? FileRenamed;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;
            _isEnabled = value;
            if (_isEnabled) Start();
            else Stop();
        }
    }

    public DesktopWatcherService()
    {
        InitializeWatchers();
    }

    private void InitializeWatchers()
    {
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        }.Distinct().Where(Directory.Exists);

        foreach (var dir in dirs)
        {
            try
            {
                var watcher = new FileSystemWatcher(dir)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                    IncludeSubdirectories = false,
                    InternalBufferSize = 65536 // 64KB 缓冲区防溢出
                };

                watcher.Created += OnCreated;
                watcher.Deleted += OnDeleted;
                watcher.Renamed += OnRenamed;
                watcher.Error += OnWatcherError;

                _watchers.Add(watcher);
            }
            catch (Exception ex)
            {
                LogService.Error(ex, $"DesktopWatcher.Init({dir})");
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var w in _watchers)
            {
                try { w.EnableRaisingEvents = true; } catch { }
            }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            foreach (var w in _watchers)
            {
                try { w.EnableRaisingEvents = false; } catch { }
            }
            CancelAllPending();
        }
    }

    private void OnCreated(object sender, FileSystemEventArgs e)
    {
        if (!_isEnabled || _disposed) return;
        if (IsIgnoredFile(e.FullPath)) return;

        ScheduleCreated(e.FullPath);
    }

    private void OnDeleted(object sender, FileSystemEventArgs e)
    {
        if (!_isEnabled || _disposed) return;
        if (IsIgnoredFileName(e.Name)) return;

        CancelPending(e.FullPath);
        Dispatch(() => FileDeleted?.Invoke(e.FullPath));
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (!_isEnabled || _disposed) return;

        // 特殊场景：浏览器下载完成时，将 "xxx.crdownload" 改名为 "xxx.docx"
        if (IsTempDownloadExtension(e.OldFullPath) && !IsTempDownloadExtension(e.FullPath) && !IsIgnoredFile(e.FullPath))
        {
            CancelPending(e.OldFullPath);
            ScheduleCreated(e.FullPath);
            return;
        }

        if (IsIgnoredFileName(e.Name) || IsIgnoredFileName(e.OldName))
            return;

        CancelPending(e.OldFullPath);
        Dispatch(() => FileRenamed?.Invoke(e.OldFullPath, e.FullPath));
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        LogService.Warn("DesktopWatcher.Error", e.GetException()?.Message ?? "Buffer overflow");
    }

    private void ScheduleCreated(string fullPath)
    {
        lock (_gate)
        {
            if (_disposed) return;
            CancelPending(fullPath);

            // 防抖 400ms: 避免浏览器/Office 频繁写入期间多次触发
            var timer = new Timer(_ =>
            {
                CancelPending(fullPath);
                try
                {
                    if (File.Exists(fullPath) || Directory.Exists(fullPath))
                    {
                        Dispatch(() => FileCreated?.Invoke(fullPath));
                    }
                }
                catch { }
            }, null, 400, Timeout.Infinite);

            _pendingCreated[fullPath] = timer;
        }
    }

    private void CancelPending(string fullPath)
    {
        if (_pendingCreated.TryRemove(fullPath, out var timer))
        {
            try { timer.Dispose(); } catch { }
        }
    }

    private void CancelAllPending()
    {
        foreach (var key in _pendingCreated.Keys.ToList())
        {
            CancelPending(key);
        }
    }

    private static bool IsIgnoredFile(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return true;
        var name = Path.GetFileName(fullPath);
        return IsIgnoredFileName(name) || IsTempDownloadExtension(fullPath);
    }

    private static bool IsIgnoredFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.StartsWith("~$", StringComparison.OrdinalIgnoreCase)) return true; // Office 临时文件
        if (name.StartsWith(".")) return true; // 隐藏文件
        return false;
    }

    private static bool IsTempDownloadExtension(string path)
    {
        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) return false;
        return ext.Equals(".crdownload", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".part", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".download", StringComparison.OrdinalIgnoreCase);
    }

    private static void Dispatch(Action action)
    {
        var app = Application.Current;
        if (app is not null && !app.Dispatcher.HasShutdownStarted)
        {
            app.Dispatcher.BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            foreach (var w in _watchers)
            {
                try
                {
                    w.Created -= OnCreated;
                    w.Deleted -= OnDeleted;
                    w.Renamed -= OnRenamed;
                    w.Error -= OnWatcherError;
                    w.Dispose();
                }
                catch { }
            }
            _watchers.Clear();
            foreach (var key in _pendingCreated.Keys.ToList())
            {
                CancelPending(key);
            }
        }
    }
}
