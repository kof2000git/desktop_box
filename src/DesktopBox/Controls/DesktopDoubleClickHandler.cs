using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using DesktopBox.Native;

namespace DesktopBox.Controls;

public sealed class DesktopDoubleClickHandler : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int SM_CXDOUBLECLK = 36;
    private const int SM_CYDOUBLECLK = 37;
    private const uint LVM_GETSELECTEDCOUNT = 0x1032;

    private readonly LowLevelMouseProc _callback;
    private IntPtr _hook;
    private bool _disposed;
    private uint _lastClickTime;
    private POINT _lastClickPoint;

    public event Action? DesktopDoubleClicked;

    public DesktopDoubleClickHandler()
    {
        _callback = HookCallback;
        EnsureHook();
    }

    public void Enable() => EnsureHook();

    public void Disable()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private void EnsureHook()
    {
        if (_hook != IntPtr.Zero || _disposed) return;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _callback, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            App.LogError(new InvalidOperationException($"SetWindowsHookEx(WH_MOUSE_LL) failed: {Marshal.GetLastWin32Error()}"),
                nameof(DesktopDoubleClickHandler));
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)WM_LBUTTONDOWN)
        {
            try
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                uint now = info.time;
                uint doubleClickTime = GetDoubleClickTime();
                if (doubleClickTime == 0) doubleClickTime = 500;
                int maxDx = Math.Max(4, GetSystemMetrics(SM_CXDOUBLECLK));
                int maxDy = Math.Max(4, GetSystemMetrics(SM_CYDOUBLECLK));

                if (_lastClickTime > 0 &&
                    now - _lastClickTime <= doubleClickTime &&
                    Math.Abs(info.pt.X - _lastClickPoint.X) <= maxDx &&
                    Math.Abs(info.pt.Y - _lastClickPoint.Y) <= maxDy)
                {
                    // 检测到连续快速点击两次，判定目标窗口
                    var hwnd = User32.WindowFromPoint(info.pt.X, info.pt.Y);
                    var cls = GetDesktopWindowClass(hwnd);
                    if (cls is not null)
                    {
                        _lastClickTime = 0;
                        TriggerOnUIThread(hwnd, info.pt, cls);
                    }
                    else
                    {
                        _lastClickTime = now;
                        _lastClickPoint = info.pt;
                    }
                }
                else
                {
                    _lastClickTime = now;
                    _lastClickPoint = info.pt;
                }
            }
            catch { }
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    internal static bool IsDesktopBackgroundClass(string? className) =>
        className is "SHELLDLL_DefView" or "SysListView32" or "WorkerW" or "Progman";

    internal static bool ShouldTreatAccessibleHitAsIcon(object? child) =>
        child is int childId && childId > 0;

    private static string? GetDesktopWindowClass(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;

        // 若点击命中的是本进程窗口(盒子/设置/弹窗/自绘桌面画板)，则不是原生桌面背景
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == Environment.ProcessId) return null;

        var sb = new StringBuilder(64);
        User32.GetClassName(hwnd, sb, sb.Capacity);
        var cls = sb.ToString();
        return IsDesktopBackgroundClass(cls) ? cls : null;
    }

    private void TriggerOnUIThread(IntPtr hwnd, POINT pt, string className)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(new Action(() =>
        {
            if (string.Equals(className, "SysListView32", StringComparison.Ordinal)
                && IsPointOnDesktopIcon(hwnd, pt))
            {
                return;
            }
            DesktopDoubleClicked?.Invoke();
        }));
    }

    /// <summary>
    /// 判断原生桌面 SysListView32 上的点击坐标是否落在桌面图标上（而非桌面空白处）。
    /// 优先使用 UIA/MSAA AccessibleObjectFromPoint 精确命中测试：childId &gt; 0 表示命中具体图标项，0 表示空白背景；
    /// 失败时退回 LVM_GETSELECTEDCOUNT 判断当前是否有图标被单击选中。
    /// </summary>
    private static bool IsPointOnDesktopIcon(IntPtr listViewHwnd, POINT screenPt)
    {
        object? acc = null;
        try
        {
            if (AccessibleObjectFromPoint(screenPt, out acc, out var child) == 0)
                return ShouldTreatAccessibleHitAsIcon(child);
        }
        catch { }
        finally
        {
            if (acc is not null && Marshal.IsComObject(acc))
            {
                try { Marshal.ReleaseComObject(acc); } catch { }
            }
        }

        try
        {
            if (listViewHwnd != IntPtr.Zero &&
                User32.SendMessageTimeout(listViewHwnd, LVM_GETSELECTEDCOUNT, IntPtr.Zero, IntPtr.Zero,
                    User32.SMTO_ABORTIFHUNG, 50, out var selectedCount) != IntPtr.Zero)
            {
                return selectedCount.ToInt64() > 0;
            }
        }
        catch { }

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Disable();
    }

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromPoint(
        POINT pt,
        [MarshalAs(UnmanagedType.Interface)] out object? ppacc,
        out object? pvarChild);
}
