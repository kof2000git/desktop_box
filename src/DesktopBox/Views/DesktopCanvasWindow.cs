using System;
using System.Windows;
using System.Windows.Interop;
using DesktopBox.Controls;
using DesktopBox.ViewModels;

namespace DesktopBox.Views;

public sealed class DesktopCanvasWindow : IDisposable
{
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_CLIPSIBLINGS = 0x04000000;
    private const int WS_CLIPCHILDREN = 0x02000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;

    private readonly HwndSource _source;
    private readonly IntPtr _handle;
    private readonly DesktopCanvasControl _content;
    private bool _disposed;

    public IntPtr Handle => _handle;
    public bool IsHandleAlive => !_disposed && _handle != IntPtr.Zero && Native.User32.IsWindow(_handle);

    public DesktopCanvasWindow(MainViewModel mainVm, IntPtr parent)
    {
        var bounds = GetVirtualDesktopBounds();
        var clientPos = Native.User32.ScreenPointToClient(parent, bounds.Left, bounds.Top);

        var parameters = new HwndSourceParameters("DesktopBox.DesktopCanvas")
        {
            ParentWindow = parent,
            WindowStyle = WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
            ExtendedWindowStyle = WS_EX_TOOLWINDOW | WS_EX_LAYERED,
            PositionX = clientPos.X,
            PositionY = clientPos.Y,
            Width = Math.Max(1, (int)Math.Ceiling(bounds.Width)),
            Height = Math.Max(1, (int)Math.Ceiling(bounds.Height)),
            UsesPerPixelOpacity = false
        };

        _source = new HwndSource(parameters);
        _handle = _source.Handle;
        Native.User32.DesktopCanvasHwnd = _handle;
        _source.CompositionTarget.BackgroundColor = System.Windows.Media.Colors.Transparent;

        _content = new DesktopCanvasControl
        {
            DataContext = mainVm
        };
        _source.RootVisual = _content;

        SendToBottom();
    }

    public void SendToBottom()
    {
        if (IsHandleAlive)
        {
            Native.User32.SetWindowPos(
                _handle,
                Native.User32.HWND_BOTTOM,
                0, 0, 0, 0,
                Native.User32.SWP_NOMOVE | Native.User32.SWP_NOSIZE | Native.User32.SWP_NOACTIVATE);
        }
    }

    public void SetVisible(bool visible)
    {
        if (IsHandleAlive)
        {
            Native.User32.ShowWindow(_handle, visible ? 5 : 0);
        }
    }

    private static Rect GetVirtualDesktopBounds()
    {
        try
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            if (screens.Length > 0)
            {
                var left = screens.Min(s => s.Bounds.Left);
                var top = screens.Min(s => s.Bounds.Top);
                var right = screens.Max(s => s.Bounds.Right);
                var bottom = screens.Max(s => s.Bounds.Bottom);
                return new Rect(left, top, right - left, bottom - top);
            }
        }
        catch { }

        return new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            Math.Max(800, SystemParameters.VirtualScreenWidth),
            Math.Max(600, SystemParameters.VirtualScreenHeight));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Native.User32.DesktopCanvasHwnd == _handle)
            Native.User32.DesktopCanvasHwnd = IntPtr.Zero;
        try
        {
            if (Native.User32.IsWindow(_handle))
            {
                Native.User32.ShowWindow(_handle, 0);
                Native.User32.SetParent(_handle, IntPtr.Zero);
            }
        }
        catch { }
        _source.RootVisual = null;
        _source.Dispose();
    }
}
