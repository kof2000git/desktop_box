using System;
using System.Runtime.InteropServices;

namespace DesktopBox.Native;

public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

public static class User32
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const uint LWA_ALPHA = 0x00000002;
    public const uint SMTO_NORMAL = 0x0000;
    public const uint SMTO_ABORTIFHUNG = 0x0002;
    public const uint WM_COMMAND = 0x0111;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string? lpszWindow);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ScreenToClient(IntPtr hWnd, ref Point point);

    public static (int X, int Y) ScreenPointToClient(IntPtr parent, double screenX, double screenY)
    {
        var point = new Point
        {
            X = (int)Math.Round(screenX),
            Y = (int)Math.Round(screenY)
        };
        if (parent != IntPtr.Zero)
            ScreenToClient(parent, ref point);
        return (point.X, point.Y);
    }

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public const int SW_HIDE = 0;
    public const int SW_SHOW = 5;
    public const int SW_RESTORE = 9;
    public const int SW_SHOWNOACTIVATE = 4;

    [DllImport("user32.dll")]
    public static extern IntPtr GetShellWindow();

    /// <summary>当前全屏透明桌面画板窗口的 HWND 句柄（用于命中测试识别为桌面层）。</summary>
    public static IntPtr DesktopCanvasHwnd { get; set; } = IntPtr.Zero;

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    /// <summary>x64 正确的指针宽度版本（GetWindowLong 在 x64 下会截断指针型索引）。新代码用这个。</summary>
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    /// <summary>HWND_TOP:把窗口置于非 topmost 序列顶部(不置顶,不挡后续激活的窗口)。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool SetWindowText(IntPtr hWnd, string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetParent(IntPtr hWnd);

    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
    public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
    public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_HIDEWINDOW = 0x0080;
    /// <summary>异步排队，不等 explorer 重排完成。跨进程 SetWindowPos 必备，否则 explorer 忙则 UI 卡死。</summary>
    public const uint SWP_ASYNCWINDOWPOS = 0x4000;
    /// <summary>跨进程 SetWindowPos 标准标志：不抢焦点 + 异步。</summary>
    public const uint SWP_CROSSPROC = SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_ASYNCWINDOWPOS;
    public const int GWL_STYLE = -16;
    public const int WS_CHILD = 0x40000000;
    public const int WS_POPUP = unchecked((int)0x80000000);
    public const int WS_VISIBLE = 0x10000000;
    public const int WS_CLIPSIBLINGS = 0x04000000;
    public const int WS_CLIPCHILDREN = 0x02000000;

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    /// <summary>取屏幕点处最上层可见窗口（用于遮挡检测：盒子中心点返回的若不是自己，就是被盖住了）。</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT pt);

    public static IntPtr WindowFromPoint(int x, int y) => WindowFromPoint(new POINT { X = x, Y = y });

    public const uint GA_ROOT = 2;

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    /// <summary>注册一个全局唯一的窗口消息号(用于 shell 变化通知等自定义消息)。</summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string lpString);

    public const uint WM_SPAWN_WORKERW = 0x052C;

    public static IntPtr GetProgman()
    {
        var shell = GetShellWindow();
        if (shell != IntPtr.Zero && IsWindow(shell)) return shell;
        var h = FindWindow("Progman", null);
        if (h != IntPtr.Zero) return h;
        // 兜底:部分 Win11 环境 FindWindow("Progman") 返回0但窗口实际存在(实测 10.0.26200),
        // 用 EnumWindows 按类名查找绕过。否则 GetWorkerW 链路第一步就断,导致 reparent 失败。
        IntPtr found = IntPtr.Zero;
        var sb = new System.Text.StringBuilder(256);
        EnumWindows((topHwnd, _) =>
        {
            sb.Clear();
            GetClassName(topHwnd, sb, 256);
            if (sb.ToString() == "Progman") { found = topHwnd; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static IntPtr GetWorkerW()
    {
        // 缓存：0x052C 会让 Progman 新建 WorkerW，高频调用=狂建壁纸层窗口=桌面闪。
        // 缓存有效（IsWindow）直接返回；失效才重新 spawn，且 spawn 消息只发一次。
        lock (_workerWGate)
        {
            if (_cachedWorkerW != IntPtr.Zero && IsWindow(_cachedWorkerW))
                return _cachedWorkerW;
            var progman = GetProgman();
            if (progman == IntPtr.Zero) return IntPtr.Zero;
            SendMessageTimeout(progman, WM_SPAWN_WORKERW, IntPtr.Zero, IntPtr.Zero, SMTO_NORMAL, 1000, out _);
            // 0x052C 让 Progman 创建 WorkerW,但创建有延迟,需重试几次 EnumWindows 才能找到
            for (int attempt = 0; attempt < 5; attempt++)
            {
                var workerW = FindWorkerWForDefView();
                if (workerW != IntPtr.Zero)
                {
                    _cachedWorkerW = workerW;
                    return workerW;
                }
                System.Threading.Thread.Sleep(30);
            }
            return IntPtr.Zero;
        }
    }

    private static readonly object _workerWGate = new();
    private static IntPtr _cachedWorkerW = IntPtr.Zero;

    /// <summary>explorer 重启后缓存失效，下次 GetWorkerW 会重新 spawn。TaskbarCreated 时调用。</summary>
    public static void InvalidateWorkerWCache()
    {
        lock (_workerWGate)
        {
            _cachedWorkerW = IntPtr.Zero;
        }
    }

    private static IntPtr FindWorkerWForDefView()
    {
        IntPtr workerW = IntPtr.Zero;
        EnumWindows((topHwnd, _) =>
        {
            var shellDefView = FindWindowEx(topHwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (shellDefView != IntPtr.Zero)
            {
                workerW = FindWindowEx(IntPtr.Zero, topHwnd, "WorkerW", null);
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return workerW;
    }

    /// <summary>
    /// 桌面宿主解析（共享唯一入口）。
    /// DefView 优先：它是图标层本身，盒子作为其子窗口天然在壁纸层之上，保证可见。
    /// Progman 次之，WorkerW（带缓存，只 spawn 一次）最后兜底。
    /// 历史：v1.7.10 曾改 Progman 优先降闪烁，结果 Win11 上盒子被盖住不可见
    /// （v1.7.12 日志：窗 alive/visible 但人眼看不见），v1.7.13 改回 DefView 优先。
    /// </summary>
    public static IntPtr ResolveDesktopHost()
    {
        var def = FindShellDefView();
        if (def != IntPtr.Zero && IsWindow(def))
            return def;
        var progman = GetProgman();
        if (progman != IntPtr.Zero && IsWindow(progman))
            return progman;
        var worker = GetWorkerW();
        return IsWindow(worker) ? worker : IntPtr.Zero;
    }

    /// <summary>定位桌面图标视图窗口 SHELLDLL_DefView(用于控制桌面图标显隐)。</summary>
    public static IntPtr FindShellDefView()
    {
        var def = FindWindowEx(GetProgman(), IntPtr.Zero, "SHELLDLL_DefView", null);
        if (def != IntPtr.Zero) return def;

        IntPtr found = IntPtr.Zero;
        EnumWindows((topHwnd, _) =>
        {
            var d = FindWindowEx(topHwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (d != IntPtr.Zero) { found = d; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32.dll")]
    public static extern IntPtr GetDesktopWindow();

    /// <summary>定位桌面图标 ListView。实际图标可见性以它为准,注册表可能滞后或被外部工具改坏。</summary>
    public static IntPtr FindDesktopListView()
    {
        var def = FindShellDefView();
        if (def == IntPtr.Zero)
            return IntPtr.Zero;

        var view = FindWindowEx(def, IntPtr.Zero, "SysListView32", "FolderView");
        return view != IntPtr.Zero ? view : FindWindowEx(def, IntPtr.Zero, "SysListView32", null);
    }

    /// <summary>判断给定的窗口句柄是否属于 Windows 桌面层（Progman / WorkerW / SHELLDLL_DefView / SysListView32）。</summary>
    public static bool IsDesktopWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return false;
        if (hWnd == GetDesktopWindow()) return true;
        if (DesktopCanvasHwnd != IntPtr.Zero && (hWnd == DesktopCanvasHwnd || GetParent(hWnd) == DesktopCanvasHwnd || GetAncestor(hWnd, GA_ROOT) == DesktopCanvasHwnd))
            return true;

        var defView = FindShellDefView();
        if (defView != IntPtr.Zero && (hWnd == defView || GetParent(hWnd) == defView))
            return true;

        var progman = GetProgman();
        var worker = GetWorkerW();
        var root = GetAncestor(hWnd, GA_ROOT);
        if ((progman != IntPtr.Zero && (root == progman || hWnd == progman))
            || (worker != IntPtr.Zero && (root == worker || hWnd == worker)))
            return true;

        var sb = new System.Text.StringBuilder(256);
        GetClassName(hWnd, sb, 256);
        var cls = sb.ToString();
        if (cls is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "SysListView32")
            return true;

        if (root != IntPtr.Zero && root != hWnd)
        {
            var sbRoot = new System.Text.StringBuilder(256);
            GetClassName(root, sbRoot, 256);
            var rootCls = sbRoot.ToString();
            if (rootCls is "Progman" or "WorkerW")
                return true;
        }

        return false;
    }

}
