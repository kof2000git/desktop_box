using System;
using DesktopBox.Native;
using Microsoft.Win32;

namespace DesktopBox.Services;

/// <summary>
/// 控制 Windows 桌面图标显隐。优先读取 Explorer 桌面 ListView 的实际可见性,
/// 注册表 HideIcons 仅作为兜底状态来源/持久化状态,
/// 用 WM_COMMAND 0x7073 发给 SHELLDLL_DefView 来即时切换(实测在 Win11 26200 有效)。
/// 不移动任何文件,纯视觉开关。
/// </summary>
public class DesktopIconsService : IDesktopIconsService
{
    private const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string ValueName = "HideIcons";
    private const int TOGGLE_CMD = 0x7073; // 实测有效的桌面图标显隐切换命令

    public bool AreIconsVisible
    {
        get
        {
            try
            {
                var listView = User32.FindDesktopListView();
                if (listView != IntPtr.Zero)
                    return User32.IsWindowVisible(listView);

                using var key = Registry.CurrentUser.OpenSubKey(AdvancedKey);
                return key?.GetValue(ValueName) is not int v || v == 0;
            }
            catch { return true; }
        }
    }

    public void SetVisible(bool visible)
    {
        try
        {
            var listView = User32.FindDesktopListView();
            if (listView != IntPtr.Zero && User32.IsWindow(listView))
            {
                bool currentlyVisible = User32.IsWindowVisible(listView);
                if (currentlyVisible != visible)
                {
                    if (visible)
                    {
                        User32.ShowWindow(listView, User32.SW_SHOW);
                        User32.SetWindowPos(listView, IntPtr.Zero, 0, 0, 0, 0,
                            User32.SWP_NOMOVE | User32.SWP_NOSIZE | User32.SWP_NOZORDER | User32.SWP_NOACTIVATE | User32.SWP_SHOWWINDOW);
                    }
                    else
                    {
                        User32.ShowWindow(listView, User32.SW_HIDE);
                        User32.SetWindowPos(listView, IntPtr.Zero, 0, 0, 0, 0,
                            User32.SWP_NOMOVE | User32.SWP_NOSIZE | User32.SWP_NOZORDER | User32.SWP_NOACTIVATE | User32.SWP_HIDEWINDOW);
                    }
                    LogService.Info("DesktopIcons.SetVisible", $"SysListView32=0x{listView:X} targetVisible={visible}");
                }
                SetRegistry(visible ? 0 : 1);
                return;
            }

            // 兜底：若未直接定位到 ListView，尝试通过 DefView 0x7073 切换
            if (AreIconsVisible == visible) return;
            var def = User32.FindShellDefView();
            if (def != IntPtr.Zero && User32.IsWindow(def))
            {
                var ok = User32.SendMessageTimeout(def, User32.WM_COMMAND, (IntPtr)TOGGLE_CMD, IntPtr.Zero,
                    User32.SMTO_ABORTIFHUNG, 2000, out _) != IntPtr.Zero;
                if (!ok)
                    LogService.Warn("DesktopIcons.Toggle", "SendMessageTimeout 超时/失败，已只写注册表兜底");
                SetRegistry(visible ? 0 : 1);
                LogService.Info("DesktopIcons.Toggle", $"defView targetVisible={visible} sendOk={ok}");
                return;
            }
            // 兜底:只写注册表
            SetRegistry(visible ? 0 : 1);
            LogService.Info("DesktopIcons.Toggle", $"targetVisible={visible} viaRegistryOnly (defView=0)");
        }
        catch (Exception ex) { LogService.Error(ex, "DesktopIcons.SetVisible"); }
    }

    private static void SetRegistry(int hideIcons)
    {
        using var key = Registry.CurrentUser.CreateSubKey(AdvancedKey);
        key?.SetValue(ValueName, hideIcons, RegistryValueKind.DWord);
    }
}
