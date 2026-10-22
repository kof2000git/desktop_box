using System;

namespace DesktopBox.Services;

/// <summary>
/// 桌面文件实时变动监听服务（基于 Windows 内核事件，平时 0% CPU 占用）。
/// 监听新下载/新建文件、外部删除、外部重命名事件并通知上层同步。
/// </summary>
public interface IDesktopWatcherService : IDisposable
{
    event Action<string>? FileCreated;
    event Action<string>? FileDeleted;
    event Action<string, string>? FileRenamed;

    bool IsEnabled { get; set; }
    void Start();
    void Stop();
}
