using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using DesktopBox.Models;
using DesktopBox.Native;
using DesktopBox.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DesktopBox.Controls;

public sealed class DragVisualWindow : Window
{
    public DragVisualWindow(BoxItem item, int count)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowActivated = false;
        IsHitTestVisible = false;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;

        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(0xEA, 0x1E, 0x22, 0x2D)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xCC, 0x55, 0x99, 0xFF)),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(10, 8, 12, 8),
            Effect = new DropShadowEffect
            {
                BlurRadius = 12,
                ShadowDepth = 3,
                Opacity = 0.5,
                Color = Colors.Black
            }
        };

        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        ImageSource? iconSource = null;
        if (!string.IsNullOrEmpty(item.IconCachePath) && File.Exists(item.IconCachePath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(item.IconCachePath, UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                iconSource = bmp;
            }
            catch { }
        }

        if (iconSource is not null)
        {
            var img = new Image
            {
                Source = iconSource,
                Width = 32,
                Height = 32,
                Margin = new Thickness(0, 0, 8, 0),
                Stretch = Stretch.Uniform
            };
            stack.Children.Add(img);
        }
        else
        {
            var fallback = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(0x66, 0x55, 0x99, 0xFF)),
                Margin = new Thickness(0, 0, 8, 0)
            };
            var glyph = new TextBlock
            {
                Text = string.IsNullOrEmpty(item.DisplayName) ? "?" : item.DisplayName[0].ToString(),
                Foreground = Brushes.White,
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            fallback.Child = glyph;
            stack.Children.Add(fallback);
        }

        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center
        };
        var titleBlock = new TextBlock
        {
            Text = item.DisplayName,
            Foreground = Brushes.White,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            MaxWidth = 180,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        textStack.Children.Add(titleBlock);

        if (count > 1)
        {
            var loc = App.Services?.GetService<ILocalizerService>();
            var format = loc?["drag.itemsCount"] ?? "共 {0} 个项目";
            var countBlock = new TextBlock
            {
                Text = string.Format(format, count),
                Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x4F, 0xC3, 0xF7)),
                FontSize = 10,
                Margin = new Thickness(0, 2, 0, 0)
            };
            textStack.Children.Add(countBlock);
        }

        stack.Children.Add(textStack);
        border.Child = stack;
        Content = border;

        AllowDrop = true;
        DragOver += (s, e) =>
        {
            e.Effects = DragDropEffects.Move | DragDropEffects.Copy;
            e.Handled = true;
        };
        Drop += (s, e) =>
        {
            Dropped = true;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };
    }

    public bool Dropped { get; private set; }

    private IntPtr _hwnd = IntPtr.Zero;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var helper = new System.Windows.Interop.WindowInteropHelper(this);
        _hwnd = helper.Handle;
        if (_hwnd != IntPtr.Zero)
        {
            int exStyle = User32.GetWindowLong(_hwnd, User32.GWL_EXSTYLE);
            User32.SetWindowLongPtr(_hwnd, User32.GWL_EXSTYLE, new IntPtr(exStyle | User32.WS_EX_TOOLWINDOW | User32.WS_EX_NOACTIVATE | User32.WS_EX_TRANSPARENT));
        }
    }

    public void UpdatePosition(int cursorX, int cursorY)
    {
        if (_hwnd != IntPtr.Zero)
        {
            User32.SetWindowPos(
                _hwnd,
                User32.HWND_TOPMOST,
                cursorX + 16,
                cursorY + 16,
                0, 0,
                User32.SWP_NOSIZE | User32.SWP_NOACTIVATE | User32.SWP_SHOWWINDOW);
        }
        else
        {
            Left = cursorX + 16;
            Top = cursorY + 16;
        }
    }
}
