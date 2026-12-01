using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DesktopBox.Models;
using DesktopBox.Native;
using Microsoft.Win32;

namespace DesktopBox.Services;

public class IconExtractorService : IIconExtractorService
{
    private const string RecycleBinClsid = "::{645FF040-5081-101B-9F08-00AA002F954E}";
    private const string RecycleBinRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\DefaultIcon";
    private const string RecycleBinClassesSubKey = @"SOFTWARE\Classes\CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\DefaultIcon";
    private static readonly string CacheDir = AppPaths.IconCacheDir;
    private static readonly object SystemIconCacheGate = new();
    private static bool _cacheDirEnsured;

    public string? Extract(string targetPath) => Extract(targetPath, forceRefresh: false);

    /// <param name="forceRefresh">true 时删除系统图标的旧缓存,重新提取当前状态(回收站空/满切换后用)。</param>
    public string? Extract(string targetPath, bool forceRefresh)
    {
        try
        {
            if (string.IsNullOrEmpty(targetPath)) return null;
            if (!_cacheDirEnsured)
            {
                Directory.CreateDirectory(CacheDir);
                _cacheDirEnsured = true;
            }

            // 系统图标(Shell 虚拟项,如 ::{645FF040-...})用 PIDL 方式
            if (targetPath.StartsWith("::")) return ExtractSystemIcon(targetPath, forceRefresh);

            if (targetPath.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;

            if (targetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var shortcutIcon = ExtractShortcutIcon(targetPath, forceRefresh);
                if (!string.IsNullOrEmpty(shortcutIcon))
                    return shortcutIcon;
            }

            return ExtractPathIcon(targetPath, forceRefresh);
        }
        catch
        {
            return null;
        }
    }

    private string? ExtractPathIcon(string targetPath, bool forceRefresh)
    {
        var stamp = "0";
        try { if (File.Exists(targetPath) || Directory.Exists(targetPath)) stamp = File.GetLastWriteTimeUtc(targetPath).Ticks.ToString(); } catch { }
        var key = StableKey(targetPath.ToLowerInvariant() + "|" + stamp);
        var png = Path.Combine(CacheDir, key + ".png");
        if (forceRefresh)
        {
            try { if (File.Exists(png)) File.Delete(png); } catch { }
        }
        if (File.Exists(png)) return png;

        var info = new Shell32.SHFILEINFO();
        var size = (uint)Marshal.SizeOf<Shell32.SHFILEINFO>();
        Shell32.SHGetFileInfo(targetPath, 0, ref info, size, Shell32.SHGFI_ICON | Shell32.SHGFI_LARGEICON);
        if (info.hIcon == IntPtr.Zero) return null;

        try
        {
            using var icon = Icon.FromHandle(info.hIcon);
            using var bmp = icon.ToBitmap();
            bmp.Save(png, ImageFormat.Png);
        }
        finally
        {
            User32.DestroyIcon(info.hIcon);
        }
        return png;
    }

    private string? ExtractShortcutIcon(string lnkPath, bool forceRefresh = false)
    {
        try
        {
            var (iconPath, iconIndex) = ShellLinkResolver.ResolveIconLocation(lnkPath);
            if (!string.IsNullOrWhiteSpace(iconPath))
            {
                iconPath = Environment.ExpandEnvironmentVariables(iconPath.Trim().Trim('"'));
                if (!iconPath.StartsWith("::", StringComparison.Ordinal) && !Path.IsPathRooted(iconPath))
                {
                    var shortcutDir = Path.GetDirectoryName(lnkPath);
                    if (!string.IsNullOrWhiteSpace(shortcutDir))
                        iconPath = Path.GetFullPath(Path.Combine(shortcutDir, iconPath));
                }

                if (iconPath.StartsWith("::", StringComparison.Ordinal))
                {
                    var systemIcon = Extract(iconPath, forceRefresh);
                    if (!string.IsNullOrEmpty(systemIcon))
                        return systemIcon;
                }
                else
                {
                    var resourceIcon = ExtractIconResource(iconPath, iconIndex, forceRefresh);
                    if (!string.IsNullOrEmpty(resourceIcon))
                        return resourceIcon;
                }
            }

            var targetPath = ShellLinkResolver.ResolveTarget(lnkPath);
            if (!string.IsNullOrWhiteSpace(targetPath))
            {
                var targetIcon = ExtractPathIcon(targetPath, forceRefresh);
                if (!string.IsNullOrEmpty(targetIcon))
                    return targetIcon;
            }

            return ExtractPathIcon(lnkPath, forceRefresh);
        }
        catch
        {
            return null;
        }
    }

    private string? ExtractIconResource(string iconPath, int iconIndex, bool forceRefresh)
    {
        try
        {
            if (!File.Exists(iconPath))
                return null;

            var iconStamp = "0";
            try { iconStamp = File.GetLastWriteTimeUtc(iconPath).Ticks.ToString(); } catch { }
            var key = StableKey("lnk|" + iconPath.ToLowerInvariant() + "|" + iconIndex + "|" + iconStamp);
            var png = Path.Combine(CacheDir, key + ".png");
            if (forceRefresh)
            {
                try { if (File.Exists(png)) File.Delete(png); } catch { }
            }
            if (File.Exists(png) && !forceRefresh) return png;

            var large = IntPtr.Zero;
            var small = IntPtr.Zero;
            try
            {
                var count = Shell32.ExtractIconEx(iconPath, iconIndex, out large, out small, 1);
                var hIcon = large != IntPtr.Zero ? large : small;
                if (count == 0 || hIcon == IntPtr.Zero)
                    return null;
                using var icon = Icon.FromHandle(hIcon);
                using var bmp = icon.ToBitmap();
                bmp.Save(png, ImageFormat.Png);
                return png;
            }
            finally
            {
                if (large != IntPtr.Zero) User32.DestroyIcon(large);
                if (small != IntPtr.Zero) User32.DestroyIcon(small);
            }
        }
        catch
        {
            return null;
        }
    }

    private string? ExtractSystemIcon(string clsidPath, bool forceRefresh = false)
    {
        lock (SystemIconCacheGate)
        {
            // 回收站具有动态空/满两种状态：直接通过 SHQueryRecycleBin 实时探测真实条目数与字节数，
            // 分别映射到独立的 empty / full 确定性缓存文件。避免：
            // 1) Explorer DefaultIcon 注册表异步更新滞后导致清空后仍拿到“满”图标；
            // 2) 启动时命中历史缓存导致空/满图标停留在上一次会话状态；
            // 3) 多个盒子/标签共享系统图标时互删缓存文件导致退化为文字占位符。
            if (string.Equals(clsidPath, RecycleBinClsid, StringComparison.OrdinalIgnoreCase))
            {
                return ExtractRecycleBinIcon(forceRefresh);
            }

            var key = StableKey("sys|" + clsidPath);
            var png = Path.Combine(CacheDir, key + ".png");
            if (!forceRefresh && File.Exists(png))
            {
                return png;
            }

            try
            {
                var pngBytes = TryExtractClsidDefaultIconBytes(clsidPath)
                    ?? StaTaskRunner.RunSync(() => ExtractSystemIconBytesCore(clsidPath));
                if (pngBytes is null || pngBytes.Length == 0)
                    return File.Exists(png) ? png : null;

                if (File.Exists(png))
                {
                    try
                    {
                        var existingBytes = File.ReadAllBytes(png);
                        if (existingBytes.AsSpan().SequenceEqual(pngBytes))
                            return png;
                    }
                    catch { }
                }

                WriteAllBytesAtomic(png, pngBytes);
                if (!forceRefresh)
                    return png;

                var contentHash = Convert.ToHexString(SHA256.HashData(pngBytes), 0, 6).ToLowerInvariant();
                var versioned = Path.Combine(CacheDir, $"{key}_{contentHash}.png");
                WriteAllBytesAtomic(versioned, pngBytes);
                return versioned;
            }
            catch (Exception ex)
            {
                App.LogError(ex, "ExtractSystemIcon.STA");
                return File.Exists(png) ? png : null;
            }
        }
    }

    private static string? ExtractRecycleBinIcon(bool forceRefresh)
    {
        bool isEmpty = IsRecycleBinEmpty();
        var (iconFile, iconIndex) = ResolveRecycleBinIconResource(isEmpty);
        var key = StableKey($"sys|recyclebin|{(isEmpty ? "empty" : "full")}|{iconFile.ToLowerInvariant()}|{iconIndex}");
        var png = Path.Combine(CacheDir, key + ".png");

        if (!forceRefresh && File.Exists(png))
            return png;

        if (TryExtractIconResourceToPng(iconFile, iconIndex, png))
            return png;

        try
        {
            var fallbackBytes = StaTaskRunner.RunSync(() => ExtractSystemIconBytesCore(RecycleBinClsid));
            if (fallbackBytes is { Length: > 0 })
            {
                WriteAllBytesAtomic(png, fallbackBytes);
                return png;
            }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "ExtractRecycleBinIcon.Fallback");
        }

        return File.Exists(png) ? png : null;
    }

    internal static bool IsRecycleBinEmpty()
    {
        try
        {
            var info = new Shell32.SHQUERYRBINFO { cbSize = Marshal.SizeOf<Shell32.SHQUERYRBINFO>() };
            if (Shell32.SHQueryRecycleBin(null, ref info) == 0)
                return info.i64NumItems <= 0 && info.i64Size <= 0;
        }
        catch { }
        return true;
    }

    internal static (string IconFile, int IconIndex) ResolveRecycleBinIconResource(bool isEmpty)
    {
        var valueName = isEmpty ? "empty" : "full";
        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(RecycleBinRegistrySubKey);
            var raw = hkcu?.GetValue(valueName) as string;
            if (TryParseIconLocation(raw, out var file, out var index) && File.Exists(file))
                return (file, index);
        }
        catch { }

        try
        {
            using var hklm = Registry.LocalMachine.OpenSubKey(RecycleBinClassesSubKey);
            var raw = hklm?.GetValue(valueName) as string;
            if (TryParseIconLocation(raw, out var file, out var index) && File.Exists(file))
                return (file, index);
        }
        catch { }

        var imageres = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "imageres.dll");
        return (imageres, isEmpty ? -55 : -54);
    }

    internal static bool TryParseIconLocation(string? raw, out string iconFile, out int iconIndex)
    {
        iconFile = string.Empty;
        iconIndex = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var expanded = Environment.ExpandEnvironmentVariables(raw.Trim());
        var comma = expanded.LastIndexOf(',');
        if (comma > 0 && int.TryParse(expanded[(comma + 1)..].Trim(), out var parsedIndex))
        {
            iconFile = expanded[..comma].Trim().Trim('"');
            iconIndex = parsedIndex;
            return !string.IsNullOrWhiteSpace(iconFile);
        }

        iconFile = expanded.Trim('"');
        return !string.IsNullOrWhiteSpace(iconFile);
    }

    private static bool TryExtractIconResourceToPng(string iconFile, int iconIndex, string targetPng)
    {
        var bytes = TryExtractIconResourceBytes(iconFile, iconIndex);
        if (bytes is null || bytes.Length == 0)
            return false;

        try
        {
            WriteAllBytesAtomic(targetPng, bytes);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static byte[]? TryExtractClsidDefaultIconBytes(string clsidPath)
    {
        var clsid = clsidPath.StartsWith("::", StringComparison.Ordinal) ? clsidPath[2..].Trim() : clsidPath.Trim();
        if (!clsid.StartsWith("{", StringComparison.Ordinal) || !clsid.EndsWith("}", StringComparison.Ordinal))
            return null;

        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID\{clsid}\DefaultIcon");
            var raw = hkcu?.GetValue(null) as string;
            if (TryParseIconLocation(raw, out var file, out var index))
            {
                var bytes = TryExtractIconResourceBytes(file, index);
                if (bytes is { Length: > 0 }) return bytes;
            }
        }
        catch { }

        try
        {
            using var hklm = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{clsid}\DefaultIcon");
            var raw = hklm?.GetValue(null) as string;
            if (TryParseIconLocation(raw, out var file, out var index))
            {
                var bytes = TryExtractIconResourceBytes(file, index);
                if (bytes is { Length: > 0 }) return bytes;
            }
        }
        catch { }

        return null;
    }

    private static byte[]? TryExtractIconResourceBytes(string iconFile, int iconIndex)
    {
        if (string.IsNullOrWhiteSpace(iconFile) || !File.Exists(iconFile))
            return null;

        IntPtr large = IntPtr.Zero;
        IntPtr small = IntPtr.Zero;
        try
        {
            int hr = Shell32.SHDefExtractIconW(iconFile, iconIndex, 0, out large, out small, 64);
            var hIcon = hr == 0 && large != IntPtr.Zero ? large : IntPtr.Zero;
            if (hIcon == IntPtr.Zero)
            {
                if (large != IntPtr.Zero) { User32.DestroyIcon(large); large = IntPtr.Zero; }
                if (small != IntPtr.Zero) { User32.DestroyIcon(small); small = IntPtr.Zero; }
                var count = Shell32.ExtractIconEx(iconFile, iconIndex, out large, out small, 1);
                if (count > 0)
                    hIcon = large != IntPtr.Zero ? large : small;
            }

            if (hIcon == IntPtr.Zero)
                return null;

            using var icon = Icon.FromHandle(hIcon);
            using var bmp = icon.ToBitmap();
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (large != IntPtr.Zero) User32.DestroyIcon(large);
            if (small != IntPtr.Zero) User32.DestroyIcon(small);
        }
    }

    private static void WriteAllBytesAtomic(string targetPath, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir ?? CacheDir, $".tmp_{Guid.NewGuid():N}.png");
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    /// <summary>在 STA 线程上执行真正的图标提取。用 SHGFI_ICON 直接拿 hIcon(不走 COM 系统图像列表——
    /// 后者在托管环境无论 MTA/STA 都返回 E_NOINTERFACE)。系统虚拟项 CLSID 已在 Load 迁移为当前有效值,
    /// 故 SHGFI_ICON 对此电脑/回收站/控制面板/网络均能返回真实图标。</summary>
    private static byte[]? ExtractSystemIconBytesCore(string clsidPath)
    {
        if (Shell32.SHParseDisplayName(clsidPath, IntPtr.Zero, out var pidl, 0, out _) != 0
            || pidl == IntPtr.Zero) return null;

        try
        {
            var info = new Shell32.SHFILEINFO();
            var size = (uint)Marshal.SizeOf<Shell32.SHFILEINFO>();
            Shell32.SHGetFileInfoByPidl(pidl, 0, ref info, size,
                Shell32.SHGFI_PIDL | Shell32.SHGFI_ICON | Shell32.SHGFI_LARGEICON);
            if (info.hIcon == IntPtr.Zero) return null;
            try
            {
                using var icon = Icon.FromHandle(info.hIcon);
                using var bmp = icon.ToBitmap();
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
            finally { User32.DestroyIcon(info.hIcon); }
        }
        finally { Shell32.ILFree(pidl); }
    }

    private static string StableKey(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes, 0, 12).ToLowerInvariant();
    }
}
