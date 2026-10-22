using System;
using System.IO;
using DesktopBox.Models;

namespace DesktopBox.Services;

/// <summary>
/// 抽屉文件物理存储管理服务：
/// 负责实现桌面图标与抽屉图标“二选一”的物理文件夹映射机制。
/// 拖入抽屉时移入抽屉存储目录（桌面消失）；拖出到桌面时移回桌面目录（桌面重新显示）。
/// </summary>
public static class DrawerStorageService
{
    private static readonly string UserDesktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
    private static readonly string PublicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

    public static bool IsDesktopPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir)) return false;
            return string.Equals(dir, UserDesktop, StringComparison.OrdinalIgnoreCase)
                || string.Equals(dir, PublicDesktop, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static bool IsInsideBoxStorage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var fullStorage = Path.GetFullPath(AppPaths.BoxesStorageDir);
            var fullPath = Path.GetFullPath(path);
            return fullPath.StartsWith(fullStorage, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>
    /// 方案1：采用全托管虚拟桌面视图，物理文件永远保留在桌面原生目录（F:\Desktop），绝不搬运。
    /// 此方法保留作为引用路径校验，不再移动硬盘文件。
    /// </summary>
    public static string? MoveFileToDrawer(string sourcePath, Guid targetBoxId)
    {
        return sourcePath;
    }

    /// <summary>
    /// 方案1：物理文件始终在桌面，拖出盒子时仅需从盒子中移除，无需在磁盘上移动文件。
    /// </summary>
    public static string? MoveDrawerFileToDesktop(string sourcePath)
    {
        return sourcePath;
    }

    /// <summary>通知 Windows Explorer 桌面目录已变更，即时刷新桌面图标显示。</summary>
    public static void NotifyShellDesktopChanged()
    {
        try
        {
            Native.Shell32.SHChangeNotify(
                Native.Shell32.SHCNE_UPDATEDIR,
                Native.Shell32.SHCNF_PATHW | Native.Shell32.SHCNF_FLUSH,
                UserDesktop,
                null);
        }
        catch { }
    }

    /// <summary>在两个抽屉盒子之间迁移条目（物理文件不移动）。</summary>
    public static string? MoveBetweenDrawers(string sourcePath, Guid targetBoxId)
    {
        return sourcePath;
    }

    /// <summary>生成不冲突的目标文件/目录路径。</summary>
    public static string GetUniquePath(string targetDir, string fileName)
    {
        Directory.CreateDirectory(targetDir);
        var dest = Path.Combine(targetDir, fileName);
        if (!File.Exists(dest) && !Directory.Exists(dest)) return dest;

        var nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);

        for (int i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(targetDir, $"{nameWithoutExt} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }

        return Path.Combine(targetDir, $"{nameWithoutExt}_{Guid.NewGuid():N}{ext}");
    }
}
