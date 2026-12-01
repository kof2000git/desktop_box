using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopBox.Models;
using DesktopBox.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DesktopBox.ViewModels;

public partial class BoxViewModel : ObservableObject
{
    public Guid Id { get; }

    [ObservableProperty] private string _name;
    /// <summary>程序生成盒子的稳定标识(box.organize / box.sysicons);用户手建为 null。逻辑匹配用 Key。</summary>
    public string? Key { get; }
    [ObservableProperty] private double _x;
    [ObservableProperty] private double _y;
    [ObservableProperty] private double _width;
    [ObservableProperty] private double _height;
    [ObservableProperty] private string? _accentColor;

    /// <summary>卷帘折叠态的标准逻辑高度（DIP，96 DPI 基准），确保标题文字、按钮与圆角边框完整显示不被裁剪。</summary>
    public const double CollapsedDipHeight = 46;

    /// <summary>按当前显示器纵向 DPI 缩放比换算折叠态所需的物理像素高度。</summary>
    public static double GetCollapsedPixelHeight(double dpiScaleY = 1.0) =>
        Math.Ceiling(CollapsedDipHeight * (dpiScaleY > 0 ? dpiScaleY : 1.0));

    /// <summary>卷帘折叠状态：true 时仅显示标题栏（类似 360 Mini Bar）。</summary>
    [ObservableProperty] private bool _isCollapsed;
    /// <summary>折叠前记录的原始高度，展开时恢复。</summary>
    [ObservableProperty] private double _restoreHeight = 200;
    /// <summary>贴边时是否允许自动隐藏为边缘细条。</summary>
    [ObservableProperty] private bool _autoHideAtEdge = true;
    /// <summary>当前停靠的屏幕边缘（None/Left/Right/Top）。</summary>
    [ObservableProperty] private BoxEdgeDock _edgeDock = BoxEdgeDock.None;
    /// <summary>是否已贴边隐藏进屏幕外（仅留几像素把手）。</summary>
    [ObservableProperty] private bool _isDockedHidden;
    /// <summary>停靠所在显示器的边缘坐标（屏幕物理坐标）。</summary>
    public double DockedScreenEdge { get; set; }

    public ObservableCollection<BoxItem> Items { get; } = new();
    public ObservableCollection<BoxTab> Tabs { get; } = new();

    [ObservableProperty] private BoxTab? _selectedTab;

    /// <summary>是否为标签模式(Tabs 非空)。</summary>
    public bool IsTabbed => Tabs.Count > 0;

    /// <summary>当前盒子在 UI 上应渲染的条目集合:普通模式=Items,标签模式=选中标签的 Items。</summary>
    public ObservableCollection<BoxItem> DisplayItems =>
        IsTabbed && SelectedTab is not null ? SelectedTab.Items : Items;

    /// <summary>显示名:有 Key 时取当前语言翻译,否则用 Name。语言切换时由 MainViewModel 触发刷新。</summary>
    public string Header
    {
        get
        {
            if (!string.IsNullOrEmpty(Key))
            {
                var loc = App.Services.GetRequiredService<ILocalizerService>();
                return loc[Key];
            }
            return Name;
        }
    }

    /// <summary>语言切换后重算 Header(触发 PropertyChanged)。</summary>
    public void RefreshHeader() => OnPropertyChanged(nameof(Header));

    // ---- 视图模式:统一用全局(MainViewModel.GlobalViewMode),所有盒子/标签一致 ----
    // ViewMode 字段保留为"当前视图"的只读镜像,IsLarge 等基于它;由 MainViewModel 广播刷新。
    public ViewMode ViewMode
    {
        get => _viewMode;
        set
        {
            if (_viewMode == value) return;
            _viewMode = value;
            OnPropertyChanged(nameof(ViewMode));
            RefreshViewMode();
        }
    }
    private ViewMode _viewMode = ViewMode.Large;

    public bool IsLarge => ViewMode == ViewMode.Large;
    public bool IsMedium => ViewMode == ViewMode.Medium;
    public bool IsSmall => ViewMode == ViewMode.Small;
    public bool IsList => ViewMode == ViewMode.List;
    public bool IsDetail => ViewMode == ViewMode.Detail;
    public bool IsTile => ViewMode == ViewMode.Tile;

    /// <summary>同步全局模式到本盒子,并刷新所有视图相关属性(由 MainViewModel.GlobalViewMode 变化时调用)。</summary>
    public void SyncViewMode(ViewMode global)
    {
        _viewMode = global;
        OnPropertyChanged(nameof(ViewMode));
        RefreshViewMode();
    }

    /// <summary>重新计算并通知所有视图模式相关属性。</summary>
    public void RefreshViewMode()
    {
        OnPropertyChanged(nameof(IsLarge));
        OnPropertyChanged(nameof(IsMedium));
        OnPropertyChanged(nameof(IsSmall));
        OnPropertyChanged(nameof(IsList));
        OnPropertyChanged(nameof(IsDetail));
        OnPropertyChanged(nameof(IsTile));
        ViewModeChanged?.Invoke(this);
    }

    /// <summary>视图模式变更时触发(供 BoxControl 在切到详细信息时惰性填充大小/时间)。</summary>
    public event Action<BoxViewModel>? ViewModeChanged;

    /// <summary>条目总数(跨所有标签)。用于判断盒子是否允许删除。</summary>
    public int TotalItemCount =>
        IsTabbed ? Tabs.Sum(t => t.Items.Count) : Items.Count;

    public BoxViewModel(Box model)
    {
        Id = model.Id;
        _name = model.Name;
        Key = model.Key;
        _x = model.X; _y = model.Y;
        _width = model.Width; _height = model.Height;
        _accentColor = model.AccentColor;
        _viewMode = model.ViewMode;
        _isCollapsed = model.IsCollapsed;
        _restoreHeight = model.RestoreHeight >= Controls.BoxResize.MinHeight
            ? model.RestoreHeight
            : (model.Height >= Controls.BoxResize.MinHeight ? model.Height : 200);
        _autoHideAtEdge = model.AutoHideAtEdge;
        if (_isCollapsed)
        {
            _height = CollapsedDipHeight;
        }

        foreach (var i in model.Items) Items.Add(i);
        foreach (var t in model.Tabs) Tabs.Add(t);
        if (Tabs.Count > 0) _selectedTab = Tabs[0];

        // 增删标签后通知 IsTabbed / DisplayItems,并自动选首个标签
        Tabs.CollectionChanged += OnTabsChanged;
    }

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(IsTabbed));
        OnPropertyChanged(nameof(DisplayItems));
        if (SelectedTab is null || !Tabs.Contains(SelectedTab))
            SelectedTab = Tabs.FirstOrDefault();
    }

    partial void OnSelectedTabChanged(BoxTab? value)
        => OnPropertyChanged(nameof(DisplayItems));

    /// <summary>清空所有条目(普通模式清 Items,标签模式清每个标签)。</summary>
    public void ClearAll()
    {
        Items.Clear();
        foreach (var t in Tabs) t.Items.Clear();
    }

    /// <summary>新建一个空标签并选中它。name 为空时用当前语言的默认标签名。</summary>
    public BoxTab AddTab(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            name = $"{App.Services.GetRequiredService<ILocalizerService>()["tab.default"]} {Tabs.Count + 1}";
        var tab = new BoxTab { Name = name };
        Tabs.Add(tab);
        SelectedTab = tab;
        return tab;
    }

    /// <summary>切换卷帘折叠状态（折叠至仅剩标题栏，或展开回原高度）。</summary>
    public void ToggleCollapse(double dpiScaleY = 1.0)
    {
        if (IsCollapsed)
        {
            IsCollapsed = false;
            Height = Math.Max(Controls.BoxResize.MinHeight, RestoreHeight);
        }
        else
        {
            if (Height >= Controls.BoxResize.MinHeight)
                RestoreHeight = Height;
            IsCollapsed = true;
            Height = GetCollapsedPixelHeight(dpiScaleY);
        }
    }

    /// <summary>按指定维度对当前展示的条目进行多维排序并更新序号。</summary>
    public void SortItems(SortDimension dimension)
    {
        var targetCollection = DisplayItems;
        if (targetCollection.Count <= 1) return;

        var naturalComparer = new NaturalStringComparer();
        List<BoxItem> sorted;
        switch (dimension)
        {
            case SortDimension.Name:
                sorted = targetCollection
                    .OrderBy(it => it.DisplayName, naturalComparer)
                    .ToList();
                break;
            case SortDimension.DateModified:
                sorted = targetCollection
                    .OrderByDescending(it => GetItemDateModified(it.TargetPath))
                    .ThenBy(it => it.DisplayName, naturalComparer)
                    .ToList();
                break;
            case SortDimension.Size:
                sorted = targetCollection
                    .OrderByDescending(it => GetItemFileSize(it.TargetPath))
                    .ThenBy(it => it.DisplayName, naturalComparer)
                    .ToList();
                break;
            case SortDimension.Type:
                sorted = targetCollection
                    .OrderBy(it => it.Type == ItemType.Folder ? 0 : (it.Type == ItemType.SystemIcon ? 1 : 2))
                    .ThenBy(it => Path.GetExtension(it.TargetPath).ToLowerInvariant())
                    .ThenBy(it => it.DisplayName, naturalComparer)
                    .ToList();
                break;
            default:
                return;
        }

        bool alreadySorted = true;
        for (int i = 0; i < sorted.Count; i++)
        {
            if (!ReferenceEquals(targetCollection[i], sorted[i]))
            {
                alreadySorted = false;
                break;
            }
        }
        if (alreadySorted)
        {
            for (int i = 0; i < sorted.Count; i++)
                sorted[i].Order = i;
            return;
        }

        for (int i = 0; i < sorted.Count; i++)
        {
            sorted[i].Order = i;
        }

        for (int i = 0; i < sorted.Count; i++)
        {
            int oldIndex = targetCollection.IndexOf(sorted[i]);
            if (oldIndex != i && oldIndex >= 0)
            {
                targetCollection.Move(oldIndex, i);
            }
        }
    }

    private static DateTime GetItemDateModified(string path)
    {
        try
        {
            if (File.Exists(path)) return File.GetLastWriteTime(path);
            if (Directory.Exists(path)) return Directory.GetLastWriteTime(path);
        }
        catch { }
        return DateTime.MinValue;
    }

    private static long GetItemFileSize(string path)
    {
        try
        {
            if (File.Exists(path)) return new FileInfo(path).Length;
        }
        catch { }
        return 0;
    }

    public Box ToModel()
    {
        double saveX = X;
        double saveY = Y;
        if (IsDockedHidden && EdgeDock != BoxEdgeDock.None)
        {
            if (EdgeDock == BoxEdgeDock.Right) saveX = DockedScreenEdge - Width;
            else if (EdgeDock == BoxEdgeDock.Left) saveX = DockedScreenEdge;
            else if (EdgeDock == BoxEdgeDock.Top) saveY = DockedScreenEdge;
        }

        return new()
        {
            Id = Id,
            Name = Name,
            Key = Key,
            X = saveX,
            Y = saveY,
            Width = Width,
            Height = IsCollapsed ? (RestoreHeight >= Controls.BoxResize.MinHeight ? RestoreHeight : 200) : Height,
            AccentColor = AccentColor,
            ViewMode = ViewMode,
            Items = new(Items),
            Tabs = new(Tabs),
            IsCollapsed = IsCollapsed,
            RestoreHeight = RestoreHeight,
            AutoHideAtEdge = AutoHideAtEdge
        };
    }
}

internal sealed class NaturalStringComparer : IComparer<string?>
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string? psz1, string? psz2);

    public int Compare(string? x, string? y)
    {
        if (x is null && y is null) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        return StrCmpLogicalW(x, y);
    }
}
