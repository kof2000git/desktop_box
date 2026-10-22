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
                    if (IsDesktopBackgroundWindow(hwnd))
                    {
                        _lastClickTime = 0;
                        TriggerOnUIThread();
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

    private static bool IsDesktopBackgroundWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;

        // 若点击命中的是本进程窗口(盒子/设置/弹窗)，则不是桌面背景
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == Environment.ProcessId) return false;

        var sb = new StringBuilder(64);
        User32.GetClassName(hwnd, sb, sb.Capacity);
        var cls = sb.ToString();

        return cls is "SHELLDLL_DefView" or "SysListView32" or "WorkerW" or "Progman";
    }

    private void TriggerOnUIThread()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(new Action(() => DesktopDoubleClicked?.Invoke()));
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
}
