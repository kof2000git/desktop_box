using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBox.Models;
using DesktopBox.Services;
using DesktopBox.Views;
using Microsoft.Extensions.DependencyInjection;

namespace DesktopBox.Controls;

public partial class ItemTile : UserControl
{
    private static readonly SemaphoreSlim ShellMenuGate = new(1, 1);
    private Point _dragStart;
    private bool _dragCandidate;

    /// <summary>磁贴渲染尺寸/布局(由盒子 ViewMode 决定)。变化时重排内部元素。</summary>
    public static readonly DependencyProperty IconSizeProperty =
        DependencyProperty.Register(nameof(IconSize), typeof(TileSize), typeof(ItemTile),
            new PropertyMetadata(TileSize.Large, OnIconSizeChanged));

    public TileSize IconSize
    {
        get => (TileSize)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    private ILocalizerService? _localizer;
    private ILocalizerService Localizer =>
        _localizer ??= App.Services.GetRequiredService<ILocalizerService>();

    public ItemTile()
    {
        InitializeComponent();
        // WPF-UI hover 动画打 frozen 主题画刷会致命崩溃（v1.7.10）：Loaded 后把实例画刷解冻。
        // 盒子后续新增的磁贴走这里（BoxControl.Loaded 只覆盖首屏已建磁贴）。
        Loaded += (_, _) =>
        {
            try { WpfUiAnimationGuard.UnfreezeSubtree(this); } catch { }
        };
        Unloaded += (_, _) =>
        {
            if (_subscribedItem is not null)
            {
                _subscribedItem.PropertyChanged -= OnItemPropertyChanged;
                _subscribedItem = null;
            }
        };
        DataContextChanged += OnDataContextChanged;
        // 单击选中(普通=单选,Ctrl=多选)。不拦截双击打开(OnDoubleClick 仍触发)。
        PreviewMouseLeftButtonDown += OnTileMouseDown;
        PreviewMouseMove += OnTileMouseMove;
        PreviewMouseLeftButtonUp += OnTileMouseUp;
    }

    private BoxItem? _subscribedItem;
    private Guid _healedItemId;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedItem is not null)
        {
            _subscribedItem.PropertyChanged -= OnItemPropertyChanged;
            _subscribedItem = null;
        }

        if (DataContext is BoxItem item)
        {
            _subscribedItem = item;
            item.PropertyChanged += OnItemPropertyChanged;
        }

        SetFallback();
        ApplyLayout();
    }

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoxItem.IconCachePath))
        {
            if (Dispatcher.CheckAccess())
            {
                SetFallback();
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(SetFallback));
            }
        }
    }

    private void OnTileMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Item is null) return;
        if (e.ClickCount >= 2)
        {
            Item.IsSelected = true;
            return;
        }
        _dragStart = e.GetPosition(null);
        _dragCandidate = ItemDragDrop.CanDragAsFile(Item);
        var vm = App.Services.GetRequiredService<ViewModels.MainViewModel>();
        vm.HandleTileClick(Item, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }

    private void OnTileMouseMove(object sender, MouseEventArgs e)
    {
        var item = Item;
        if (!_dragCandidate || item is null || e.LeftButton != MouseButtonState.Pressed)
            return;

        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _dragCandidate = false;
        var vm = App.Services.GetRequiredService<ViewModels.MainViewModel>();
        var selectedItems = vm.GetSelectedItems();
        var extraItems = (item.IsSelected && selectedItems.Count > 1) ? selectedItems : null;
        var data = ItemDragDrop.CreateFileDropData(item, extraItems);
        var boxBounds = vm.Boxes
            .Select(b => new Rect(b.X, b.Y, b.Width, b.Height))
            .ToList();

        using var desktopDrop = DesktopDropOverlay.TryCreate(boxBounds);

        // 创建跟随光标的拖拽半透明动效窗口
        var dragVisual = new DragVisualWindow(item, extraItems?.Count ?? 1);
        Native.User32.GetCursorPos(out var startPt);
        dragVisual.Show();
        dragVisual.UpdatePosition(startPt.X, startPt.Y);

        GiveFeedbackEventHandler onGiveFeedback = (s, args) =>
        {
            if (Native.User32.GetCursorPos(out var pt))
            {
                dragVisual.UpdatePosition(pt.X, pt.Y);
            }
        };

        bool dragCancelled = false;
        QueryContinueDragEventHandler onQueryContinueDrag = (s, args) =>
        {
            if (args.Action == DragAction.Cancel)
            {
                dragCancelled = true;
            }
        };

        this.GiveFeedback += onGiveFeedback;
        this.QueryContinueDrag += onQueryContinueDrag;
        DragDropEffects result = DragDropEffects.None;
        ItemDragDrop.IsDragging = true;
        try
        {
            result = DragDrop.DoDragDrop(this, data, DragDropEffects.Copy | DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "ItemTile.DragOut");
        }
        finally
        {
            ItemDragDrop.IsDragging = false;
            this.GiveFeedback -= onGiveFeedback;
            this.QueryContinueDrag -= onQueryContinueDrag;
            try { dragVisual.Close(); } catch { }
        }

        bool droppedOnDesktop = false;
        if (!dragCancelled)
        {
            bool overlayDropped = desktopDrop?.DroppedOnDesktop == true;
            bool droppedInsideBox = false;
            bool targetIsDesktop = false;

            if (!overlayDropped && Native.User32.GetCursorPos(out var endPt))
            {
                droppedInsideBox = vm.Boxes.Any(b =>
                    endPt.X >= b.X && endPt.X <= b.X + b.Width &&
                    endPt.Y >= b.Y && endPt.Y <= b.Y + b.Height);

                if (!droppedInsideBox)
                {
                    var targetHwnd = Native.User32.WindowFromPoint(endPt.X, endPt.Y);
                    targetIsDesktop = Native.User32.IsDesktopWindow(targetHwnd);
                }
            }

            droppedOnDesktop = ShouldMoveDraggedItemToDesktop(
                dragCancelled,
                overlayDropped,
                result,
                droppedInsideBox,
                targetIsDesktop);
        }

        if (droppedOnDesktop && ReferenceEquals(Item, item))
        {
            var found = vm.FindItemAndContainer(item.Id);
            if (found is not null && found.Value.Box is not null)
            {
                Native.User32.GetCursorPos(out var endPt);
                var itemsToMove = extraItems is not null && extraItems.Count > 1 ? extraItems : new List<BoxItem> { item };
                vm.MoveItemsToDesktop(itemsToMove.Select(i => i.Id), endPt.X, endPt.Y);
            }
        }
        else if (!dragCancelled && result.HasFlag(DragDropEffects.Move) && IsLocalPathItem(item) && !TargetExists(item.TargetPath))
        {
            // 仅当外部资源管理器真正执行了跨目录剪切/移动且原路径文件已不存在时，才清理盒子引用；
            // 拖拽发送给微信/QQ/浏览器上传等场景原文件仍在原处，条目保留在标签内不消失。
            _ = RefreshAfterDeleteAsync(item);
        }
        e.Handled = true;
    }

    /// <summary>
    /// 判定从盒子拖出的条目是否真正落在了系统桌面上：
    /// 若外部应用(如微信/浏览器/编辑器)接收了拖放(dragResult != None 且非桌面覆盖层触发)，
    /// 说明只是发送/复制/打开文件，绝不能把条目从原盒子/标签中移走。
    /// </summary>
    internal static bool ShouldMoveDraggedItemToDesktop(
        bool dragCancelled,
        bool overlayDroppedOnDesktop,
        DragDropEffects dragResult,
        bool droppedInsideBox,
        bool targetIsDesktopWindow)
    {
        if (dragCancelled) return false;
        if (overlayDroppedOnDesktop) return true;
        if (dragResult != DragDropEffects.None) return false;
        return !droppedInsideBox && targetIsDesktopWindow;
    }

    private void OnTileMouseUp(object sender, MouseButtonEventArgs e)
        => _dragCandidate = false;

    private void SetFallback()
    {
        if (DataContext is not BoxItem item) return;
        FallbackText.Text = GetGlyph(item);
        Fallback.Background = Brushes.Transparent;
        bool hasIcon = !string.IsNullOrEmpty(item.IconCachePath) && File.Exists(item.IconCachePath);
        if (hasIcon)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(item.IconCachePath!, UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                Img.Source = bmp;
            }
            catch
            {
                // Fallback to existing binding source if manual load fails
            }
            Img.Visibility = Visibility.Visible;
            Fallback.Visibility = Visibility.Collapsed;
        }
        else
        {
            Img.Source = null;
            Img.Visibility = Visibility.Collapsed;
            Fallback.Visibility = Visibility.Visible;
            if (item.Type != ItemType.Url && !string.IsNullOrWhiteSpace(item.TargetPath) && _healedItemId != item.Id)
            {
                _healedItemId = item.Id;
                try { App.Services?.GetService<ViewModels.MainViewModel>()?.HealMissingIcon(item); } catch { }
            }
        }
    }

    private static string GetGlyph(BoxItem item)
    {
        var c = string.IsNullOrEmpty(item.DisplayName) ? '?' : item.DisplayName[0];
        if (!char.IsLetterOrDigit(c)) c = item.Type switch
        {
            ItemType.Folder => '文',
            ItemType.Url => '链',
            _ => '件'
        };
        return char.ToUpperInvariant(c).ToString();
    }

    /// <summary>根据 TileSize 调整行列定义、图标尺寸、详情可见性。</summary>
    private static void OnIconSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((ItemTile)d).ApplyLayout();

    private static readonly GridLength Star = new(1, GridUnitType.Star);
    private static readonly GridLength Auto = GridLength.Auto;
    private static GridLength Fix(double v) => new(v, GridUnitType.Pixel);

    private const double DetailModifiedWidth = 108;
    private const double DetailSizeWidth = 68;

    private void ApplyLayout()
    {
        if (!IsInitialized) return;
        var size = IconSize;

        foreach (var child in new UIElement[] { IconBox, NameText, ModifiedText, SizeText })
        {
            Grid.SetColumnSpan(child, 1);
            Grid.SetRowSpan(child, 1);
        }
        IconBox.HorizontalAlignment = HorizontalAlignment.Center;
        IconBox.VerticalAlignment = VerticalAlignment.Top;
        ModifiedText.Visibility = Visibility.Collapsed;
        SizeText.Visibility = Visibility.Collapsed;

        switch (size)
        {
            case TileSize.Large:
                SetCols(LayoutGrid, Star);
                SetRows(LayoutGrid, Auto, Auto);
                Place(IconBox, 0, 0); Place(NameText, 0, 1);
                SetIcon(56, 50, 28);
                NameText.TextAlignment = TextAlignment.Center;
                NameText.FontSize = 12;
                NameText.VerticalAlignment = VerticalAlignment.Top;
                NameText.Margin = new Thickness(0, 3, 0, 0);
                break;
            case TileSize.Medium:
                SetCols(LayoutGrid, Star);
                SetRows(LayoutGrid, Auto, Auto);
                Place(IconBox, 0, 0); Place(NameText, 0, 1);
                SetIcon(44, 38, 22);
                NameText.TextAlignment = TextAlignment.Center;
                NameText.FontSize = 11;
                NameText.VerticalAlignment = VerticalAlignment.Top;
                NameText.Margin = new Thickness(0, 3, 0, 0);
                break;
            case TileSize.Small:
            case TileSize.List:
                SetCols(LayoutGrid, Auto, Star);
                SetRows(LayoutGrid, Auto);
                Place(IconBox, 0, 0); Place(NameText, 1, 0);
                SetIcon(26, 22, 15);
                IconBox.HorizontalAlignment = HorizontalAlignment.Left;
                IconBox.VerticalAlignment = VerticalAlignment.Center;
                NameText.TextAlignment = TextAlignment.Left;
                NameText.FontSize = 12;
                NameText.VerticalAlignment = VerticalAlignment.Center;
                NameText.Margin = new Thickness(6, 0, 4, 0);
                break;
            case TileSize.Detail:
                SetCols(LayoutGrid, Auto, Star, Fix(DetailModifiedWidth), Fix(DetailSizeWidth));
                SetRows(LayoutGrid, Auto);
                Place(IconBox, 0, 0); Place(NameText, 1, 0);
                Place(ModifiedText, 2, 0); Place(SizeText, 3, 0);
                SetIcon(26, 22, 15);
                IconBox.HorizontalAlignment = HorizontalAlignment.Left;
                IconBox.VerticalAlignment = VerticalAlignment.Center;
                NameText.TextAlignment = TextAlignment.Left;
                NameText.FontSize = 12;
                NameText.VerticalAlignment = VerticalAlignment.Center;
                NameText.Margin = new Thickness(6, 0, 8, 0);
                ModifiedText.Visibility = Visibility.Visible;
                SizeText.Visibility = Visibility.Visible;
                ModifiedText.VerticalAlignment = VerticalAlignment.Center;
                ModifiedText.Margin = new Thickness(0, 0, 8, 0);
                SizeText.VerticalAlignment = VerticalAlignment.Center;
                break;
            case TileSize.Tile:
                SetCols(LayoutGrid, Auto, Star);
                SetRows(LayoutGrid, Auto, Auto, Auto);
                Place(IconBox, 0, 0, rowSpan: 3);
                Place(NameText, 1, 0);
                Place(ModifiedText, 1, 1);
                Place(SizeText, 1, 2);
                SetIcon(44, 38, 22);
                IconBox.HorizontalAlignment = HorizontalAlignment.Left;
                IconBox.VerticalAlignment = VerticalAlignment.Center;
                NameText.TextAlignment = TextAlignment.Left;
                NameText.FontSize = 12;
                NameText.VerticalAlignment = VerticalAlignment.Top;
                NameText.Margin = new Thickness(8, 2, 8, 2);
                ModifiedText.Visibility = Visibility.Visible;
                SizeText.Visibility = Visibility.Visible;
                ModifiedText.VerticalAlignment = VerticalAlignment.Center;
                ModifiedText.Margin = new Thickness(8, 0, 8, 1);
                SizeText.VerticalAlignment = VerticalAlignment.Center;
                SizeText.Margin = new Thickness(8, 0, 8, 2);
                break;
        }
    }

    private static void SetCols(Grid g, params GridLength[] widths)
    {
        g.ColumnDefinitions.Clear();
        foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
    }

    private static void SetRows(Grid g, params GridLength[] heights)
    {
        g.RowDefinitions.Clear();
        foreach (var h in heights) g.RowDefinitions.Add(new RowDefinition { Height = h });
    }

    private static void Place(UIElement e, int col, int row, int colSpan = 1, int rowSpan = 1)
    {
        Grid.SetColumn(e, col);
        Grid.SetRow(e, row);
        Grid.SetColumnSpan(e, colSpan);
        Grid.SetRowSpan(e, rowSpan);
    }

    private void SetIcon(double box, double img, double fallbackFont)
    {
        IconBox.Width = box; IconBox.Height = box;
        Img.Width = img; Img.Height = img;
        FallbackText.FontSize = fallbackFont;
    }

    private BoxItem? Item => DataContext as BoxItem;

    private void OnDoubleClick(object sender, MouseButtonEventArgs e) => OpenItem();

    private void OpenItem()
    {
        if (Item is null) return;
        if (IsLocalPathItem(Item) && !TargetExists(Item.TargetPath))
        {
            NotifyTargetUnavailable();
            return;
        }
        try
        {
            if (Item.Type == ItemType.SystemIcon || Item.TargetPath.StartsWith("::"))
                Process.Start(new ProcessStartInfo("explorer.exe", Item.TargetPath) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(Item.TargetPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.LogError(ex, "ItemTile.OpenItem");
            MessageBox.Show(string.Format(Localizer["dialog.openFail"], ex.Message),
                Localizer["app.errorTitle"], MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>右键:原生 Shell 菜单由独立 helper 进程提供,把第三方 Shell 扩展与主进程隔离。</summary>
    private async void OnPreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var item = Item;
        if (item is null) return;

        // 多选批量场景:若当前处于多选(>1)且右键的是已选中项,不弹单文件 shell 菜单,
        // 让事件冒泡到 BoxControl 的 ContextMenu(含"从盒子移除选中项"等批量操作)。
        // 资源管理器也是这种行为:多选后右键弹的是批量菜单,而非单文件 verb 菜单。
        if (item.IsSelected)
        {
            var vm = App.Services.GetRequiredService<ViewModels.MainViewModel>();
            if (vm.GetSelectedItems().Count > 1) return;   // 放行 → 冒泡到 BoxControl 菜单
        }

        e.Handled = true;

        // 目标已不存在时 helper 常崩溃/失败,直接弹出精简菜单(含"从盒子移除")。
        if (IsLocalPathItem(item) && !TargetExists(item.TargetPath))
        {
            ShowFallbackMenu();
            return;
        }

        if (!await ShellMenuGate.WaitAsync(0))
            return;

        var pt = PointToScreen(new Point(0, ActualHeight));
        try
        {
            bool fallback = item.Type == ItemType.Url;
            if (!fallback)
            {
                try
                {
                    var runner = App.Services.GetRequiredService<IShellMenuRunner>();
                    var helperResult = await runner.ShowAsync(item.TargetPath, (int)pt.X, (int)pt.Y);
                    switch (helperResult.Status)
                    {
                        case ShellMenuRunStatus.StartFailed:
                        case ShellMenuRunStatus.IsolationUnavailable:
                            fallback = true;
                            break;
                        case ShellMenuRunStatus.RemoveFromBox:
                            RemoveFromBox();
                            return;
                        case ShellMenuRunStatus.TargetDeleted:
                            await RefreshAfterDeleteAsync(item);
                            App.Services?.GetService<ViewModels.MainViewModel>()?.ScheduleDelayedSystemIconRefresh();
                            return;
                        case ShellMenuRunStatus.Crashed or ShellMenuRunStatus.TimedOut:
                            App.LogError(
                                new InvalidOperationException(
                                    $"Shell menu helper {helperResult.Status}; exitCode={helperResult.ExitCode?.ToString() ?? "unknown"}; target={Services.LogService.Truncate(item.TargetPath)}"),
                                "ItemTile.ShellMenuHelper");
                            // 目标可能在菜单期间被删掉:优先给可操作的回退菜单,而不是只弹错误。
                            if (IsLocalPathItem(item) && !TargetExists(item.TargetPath))
                            {
                                fallback = true;
                                break;
                            }
                            InputDialog.Inform(Localizer["dialog.shellMenuFailed"]);
                            return;
                        case ShellMenuRunStatus.Completed:
                            if (item.Type == ItemType.SystemIcon || item.TargetPath.StartsWith("::", StringComparison.Ordinal))
                                App.Services?.GetService<ViewModels.MainViewModel>()?.ScheduleDelayedSystemIconRefresh();
                            break;
                    }
                }
                catch (Exception ex)
                {
                    App.LogError(ex, "ItemTile.ShowShellMenu");
                    fallback = true;
                }
            }
            if (fallback)
            {
                ShowFallbackMenu();
                return;
            }

            // 原生菜单可能执行了"删除/剪切/重命名"等命令,使目标路径失效。延一帧校验刷新。
            await Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Item is not null && ReferenceEquals(Item, item) && IsLocalPathItem(item) && !TargetExists(item.TargetPath))
                    NotifyTargetUnavailable();
            }));
        }
        finally
        {
            ShellMenuGate.Release();
        }
    }

    private void ShowFallbackMenu()
    {
        if (Item is null) return;
        var menu = BuildContextMenu();
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static bool IsLocalPathItem(BoxItem item) =>
        item.Type != ItemType.SystemIcon && item.Type != ItemType.Url
        && !item.TargetPath.StartsWith("::", StringComparison.Ordinal);

    private static bool TargetExists(string path) =>
        File.Exists(path) || Directory.Exists(path);

    private async Task RefreshAfterDeleteAsync(BoxItem item)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (!ReferenceEquals(Item, item)) return;
            if (!TargetExists(item.TargetPath))
            {
                App.Services.GetRequiredService<ViewModels.MainViewModel>().RemoveItemAnywhere(item);
                return;
            }
            await Task.Delay(100);
        }
    }

    private void NotifyTargetUnavailable()
    {
        if (Item is null) return;
        InputDialog.Inform(string.Format(Localizer["dialog.targetGone"], Item.DisplayName));
    }

    private ContextMenu BuildContextMenu()
    {
        var item = Item;
        var menu = new ContextMenu();
        if (item is null) return menu;

        if (item.Type != ItemType.SystemIcon && item.Type != ItemType.Url
            && !item.TargetPath.StartsWith("::"))
        {
            string[] verbs = Array.Empty<string>();
            try { verbs = new ProcessStartInfo(item.TargetPath) { UseShellExecute = true }.Verbs; }
            catch (Exception ex) { App.LogError(ex, "ItemTile.QueryVerbs"); }

            bool added = false;
            foreach (var v in verbs)
            {
                if (string.IsNullOrEmpty(v)) continue;
                var verb = v;
                var mi = new MenuItem { Header = VerbDisplayName(verb) };
                mi.Click += (_, _) =>
                {
                    try { Process.Start(new ProcessStartInfo(item.TargetPath) { Verb = verb, UseShellExecute = true }); }
                    catch (Exception ex) { App.LogError(ex, "ItemTile.VerbInvoke"); }
                };
                menu.Items.Add(mi);
                added = true;
            }
            if (added) menu.Items.Add(new Separator());

            var miLoc = new MenuItem { Header = Localizer["item.showInExplorer"] };
            miLoc.Click += (_, _) => OpenLocation();
            menu.Items.Add(miLoc);
        }
        else
        {
            var miOpen = new MenuItem { Header = Localizer["item.open"] };
            miOpen.Click += (_, _) => OpenItem();
            menu.Items.Add(miOpen);
        }

        var miCopy = new MenuItem { Header = Localizer["item.copyPath"] };
        miCopy.Click += (_, _) =>
        {
            try { Clipboard.SetText(item.TargetPath); } catch { }
        };
        menu.Items.Add(miCopy);

        menu.Items.Add(new Separator());

        var miRemove = new MenuItem { Header = Localizer["item.remove"] };
        miRemove.Click += (_, _) => RemoveFromBox();
        menu.Items.Add(miRemove);

        return menu;
    }

    /// <summary>Shell 动词 → 显示名:先查本地化 verb.&lt;name&gt;,找不到则首字母大写原样显示。</summary>
    private string VerbDisplayName(string verb)
    {
        if (string.IsNullOrEmpty(verb)) return verb;
        var key = "verb." + verb.ToLowerInvariant();
        var localized = Localizer[key];
        if (!ReferenceEquals(localized, key) && localized != key) return localized;
        return char.ToUpperInvariant(verb[0]) + verb[1..].ToLowerInvariant();
    }

    private void OpenLocation()
    {
        if (Item is null) return;
        try
        {
            var original = Item.TargetPath;
            var target = original;
            if (original.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var resolved = Native.ShellLinkResolver.ResolveTarget(original);
                target = !string.IsNullOrEmpty(resolved) ? resolved : original;
            }
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { App.LogError(ex, "ItemTile.OpenLocation"); }
    }

    /// <summary>从盒子移除当前磁贴(不删文件本体)。</summary>
    private void RemoveFromBox()
    {
        if (Item is null) return;
        var vm = App.Services.GetRequiredService<ViewModels.MainViewModel>();
        vm.RemoveItemAnywhere(Item);
    }
}
