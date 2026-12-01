using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopBox.Models;
using DesktopBox.Controls;
using DesktopBox.Services;
using DesktopBox.Views;

namespace DesktopBox.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IPersistenceService _store;
    private readonly IDropParserService _parser;
    private readonly IIconExtractorService _icon;
    private readonly IOrganizeService _organize;
    private readonly ICategorizerService _categorizer;
    private readonly IDesktopIconsService _desktopIcons;
    private readonly ILocalizerService _localizer;
    private readonly IShellChangeNotifierService _shellChange;
    private readonly IDesktopWatcherService? _desktopWatcher;
    private Timer? _debounce;
    private bool _disposed;
    private readonly object _systemIconRefreshGate = new();
    private bool _systemIconRefreshRunning;
    private List<BoxItem>? _pendingSystemIconRefreshItems;

    public event EventHandler<Exception>? PersistenceFailed;

    public ObservableCollection<BoxViewModel> Boxes { get; } = new();

    /// <summary>桌面自由/散落图标集合（未放入任何盒子的图标，或从盒子拖出到桌面的图标）。</summary>
    public ObservableCollection<BoxItem> DesktopItems { get; } = new();

    /// <summary>用于自动布局新盒子的可用画布宽度(由 MainWindow 设置)。</summary>
    public double ScreenWidth { get; set; } = 1600;

    /// <summary>全局视图模式:所有盒子/标签共享。变化时广播给所有盒子刷新。</summary>
    [ObservableProperty] private ViewMode _globalViewMode = ViewMode.Large;

    // 全局视图模式变化 → 通知所有盒子刷新其 IsLarge/.../IsTile
    partial void OnGlobalViewModeChanged(ViewMode value)
    {
        foreach (var b in Boxes) b.SyncViewMode(value);
        if (value == ViewMode.Detail) EnsureDetailFieldsForAll();
        ScheduleSave();
    }

    /// <summary>切换全局视图模式(由 BoxControl 右键菜单调用)。</summary>
    public void SetGlobalViewMode(ViewMode mode) => GlobalViewMode = mode;

    /// <summary>读取当前持久化配置。</summary>
    public AppSettings GetSettings() => _store.Load().Settings;

    /// <summary>统一设置所有盒子的贴边自动隐藏状态。</summary>
    public void SetAllBoxesAutoHide(bool autoHide, bool save = true)
    {
        foreach (var b in Boxes.ToList())
            b.AutoHideAtEdge = autoHide;
        if (save) ScheduleSave();
    }

    /// <summary>把新建/加载的盒子加入集合并同步当前全局视图模式。</summary>
    private void AddBoxSynced(BoxViewModel box)
    {
        box.SyncViewMode(GlobalViewMode);
        Boxes.Add(box);
    }

    /// <summary>切到详细信息时惰性填充所有盒子条目的大小/修改时间。</summary>
    private void EnsureDetailFieldsForAll()
    {
        foreach (var b in Boxes) EnsureDetailFields(b);
    }

    // 分类在标签盒子中的排列顺序
    private static readonly string[] CategoryOrderArr =
        { CategorizerService.Program, CategorizerService.Document, CategorizerService.Image,
          CategorizerService.Video, CategorizerService.Audio, CategorizerService.Shortcut,
          CategorizerService.Archive, CategorizerService.FolderCat, CategorizerService.Other };

    public MainViewModel(IPersistenceService store, IDropParserService parser,
                         IIconExtractorService icon, IOrganizeService organize,
                         ICategorizerService categorizer,
                         IDesktopIconsService desktopIcons, ILocalizerService localizer,
                         IShellChangeNotifierService shellChange,
                         IDesktopWatcherService? desktopWatcher = null)
    {
        _store = store;
        _parser = parser;
        _icon = icon;
        _organize = organize;
        _categorizer = categorizer;
        _desktopIcons = desktopIcons;
        _localizer = localizer;
        _shellChange = shellChange;
        _desktopWatcher = desktopWatcher;
        // 语言切换后刷新所有程序生成盒子/标签的显示名(Header)
        _localizer.LanguageChanged += OnLanguageChanged;
        // 系统图标自动刷新:回收站清空/还原、此电脑盘符变化等 shell 通知 → 重新提取受影响图标
        _shellChange.SystemIconChanged += OnSystemIconChanged;

        if (_desktopWatcher is not null)
        {
            _desktopWatcher.FileCreated += HandleExternalFileCreated;
            _desktopWatcher.FileDeleted += HandleExternalFileDeleted;
            _desktopWatcher.FileRenamed += HandleExternalFileRenamed;
            _desktopWatcher.Start();
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshAllHeaders();

    private void OnSystemIconChanged(object? sender, EventArgs e) => RefreshSystemIcons();

    [RelayCommand]
    private void Load()
    {
        Boxes.Clear();
        var cfg = _store.Load();
        GlobalViewMode = cfg.Settings.GlobalViewMode;

        // 迁移系统图标 item 的旧 CLSID → SystemIcons.cs 当前定义。
        // 历史遗留:旧版用过的 CLSID(如网络曾是 F02C2A56,在 Win11 上已无效)仍存在老 boxes.json 里,
        // 导致图标提取和右键菜单对该项失败(E_INVALIDARG)。按 DisplayName 匹配当前定义并替换。
        var sysClsids = SystemIcons.Definitions
            .ToDictionary(d => d.Name, d => d.Clsid, StringComparer.OrdinalIgnoreCase);
        foreach (var b in cfg.Boxes)
        {
            foreach (var it in b.Items.Concat(b.Tabs.SelectMany(t => t.Items)))
            {
                if (it.Type == ItemType.SystemIcon
                    && sysClsids.TryGetValue(it.DisplayName ?? "", out var clsid)
                    && !string.Equals(it.TargetPath, clsid, StringComparison.OrdinalIgnoreCase))
                {
                    it.TargetPath = clsid;
                    it.IconCachePath = null;   // 清旧图标缓存路径,强制用新 CLSID 重新提取
                }
            }
        }

        // i18n 迁移:旧版程序生成的盒子/标签用中文 Name 当逻辑键。补上 Key,使其按当前语言显示,
        // 且逻辑匹配(找整理盒子/系统图标/分类标签)改用稳定的 Key。仅识别已知的旧中文名。
        foreach (var b in cfg.Boxes)
        {
            if (string.IsNullOrEmpty(b.Key))
            {
                if (b.Name == "桌面整理") b.Key = "box.organize";
                else if (b.Name == "系统图标") b.Key = "box.sysicons";
            }
            foreach (var t in b.Tabs)
            {
                if (string.IsNullOrEmpty(t.Key))
                {
                    if (t.Name == "系统图标") t.Key = "tab.sysicons";
                    else if (CategorizerService.LegacyZhToKey.TryGetValue(t.Name, out var catKey))
                        t.Key = catKey;
                }
            }
        }

        var all = new List<BoxItem>();
        foreach (var b in cfg.Boxes.OrderBy(b => b.Order))
        {
            var vm = new BoxViewModel(b);
            // 启动校正:旧坐标可能在屏外(换分辨率/拔屏幕),拉回可视区,避免"窗口消失找不到"
            var (x, y) = SystemParametersHelper.ClampIntoScreens(vm.X, vm.Y);
            vm.X = x; vm.Y = y;
            AddBoxSynced(vm);
            all.AddRange(vm.Items);
            foreach (var t in vm.Tabs) all.AddRange(t.Items);
        }
        DesktopItems.Clear();
        if (cfg.DesktopItems is not null)
        {
            foreach (var it in cfg.DesktopItems)
            {
                DesktopItems.Add(it);
                all.Add(it);
            }
        }
        // 方案 1 全托管模式严格互斥（二选一）：
        // 若某个文件已经在盒子中，绝不能出现在桌面自由层中，清理冗余项
        if (!cfg.Settings.MultiBoxOrganize)
        {
            ConsolidateMultiBoxesToSingleTabbedBox();
        }

        var boxedPaths = new HashSet<string>(
            Boxes.SelectMany(b => b.Items.Concat(b.Tabs.SelectMany(t => t.Items)))
                 .Select(i => i.TargetPath), StringComparer.OrdinalIgnoreCase);

        var duplicatesOnDesktop = DesktopItems.Where(d => boxedPaths.Contains(d.TargetPath)).ToList();
        foreach (var dup in duplicatesOnDesktop)
        {
            DesktopItems.Remove(dup);
        }

        SyncUnboxedDesktopFiles();

        // 图标缓存可能丢失(icons 目录被删/exe 被搬到别的路径):后台重提。
        // Extract 内部有 File.Exists 检查,命中则跳过、缺失则重建。
        if (all.Count > 0) ExtractIconsInBackground(all);
    }

    /// <summary>
    /// 扫描桌面原生文件，将尚未加入任何盒子且尚未在桌面自由层的文件，自动纳入桌面自由层并排入网格。
    /// </summary>
    public void SyncUnboxedDesktopFiles()
    {
        try
        {
            var scanned = _organize.ScanAndCategorize();
            var knownPaths = new HashSet<string>(AllItems().Select(i => i.TargetPath), StringComparer.OrdinalIgnoreCase);

            var newDesktopFiles = scanned.Where(s => !knownPaths.Contains(s.Path)).ToList();
            if (newDesktopFiles.Count == 0) return;

            var toExtract = new List<BoxItem>();
            foreach (var f in newDesktopFiles)
            {
                var (slotX, slotY) = Helpers.DesktopGridHelper.GetNextFreeSlot(DesktopItems);
                var item = _parser.ParsePath(f.Path);
                item.X = slotX;
                item.Y = slotY;
                item.BoxId = Guid.Empty;
                item.DisplayName = OrganizeDisplayName(f.Path);
                DesktopItems.Add(item);
                toExtract.Add(item);
            }

            if (toExtract.Count > 0)
            {
                ExtractIconsInBackground(toExtract);
                ScheduleSave();
            }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "MainViewModel.SyncUnboxedDesktopFiles");
        }
    }

    /// <summary>
    /// 将桌面自由图标对齐到网格（模仿 Windows 原生与 360 桌面整理）。
    /// </summary>
    public void AlignDesktopItemsToGrid()
    {
        var placed = new List<BoxItem>();
        // 按照当前坐标排布顺序（先按X列排，再按Y行排），保持用户的相对桌面位置习惯
        var sorted = DesktopItems.OrderBy(i => i.X).ThenBy(i => i.Y).ToList();
        foreach (var item in sorted)
        {
            var (x, y) = Helpers.DesktopGridHelper.SnapToGrid(item.X, item.Y, placed);
            item.X = x;
            item.Y = y;
            placed.Add(item);
        }
        ScheduleSave();
    }

    /// <summary>
    /// 响应 Windows 内核通知：新下载/新建文件事件。
    /// 若启用自动收纳，则自动归类到抽屉盒子对应标签；否则排入桌面自由网格。
    /// </summary>
    public void HandleExternalFileCreated(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!File.Exists(path) && !Directory.Exists(path)) return;

            // 若已在任何地方（盒子或桌面自由层），不重复添加
            if (AllItems().Any(i => string.Equals(i.TargetPath, path, StringComparison.OrdinalIgnoreCase)))
                return;

            var settings = GetSettings();
            if (settings.AutoRouteNewFiles)
            {
                var rawCat = _categorizer.Categorize(path);

                BoxViewModel? targetBox = null;
                if (settings.MultiBoxOrganize)
                {
                    string boxKey = rawCat switch
                    {
                        "cat.apps" or "cat.shortcut" => "box.organize.apps",
                        "cat.docs" or "cat.archive" => "box.organize.docs",
                        "cat.folder" => "box.organize.folders",
                        _ => "box.organize.others"
                    };
                    targetBox = Boxes.FirstOrDefault(b => b.Key == boxKey);
                }

                targetBox ??= Boxes.FirstOrDefault(b => b.Key == "box.organize") ?? Boxes.FirstOrDefault();

                if (targetBox is not null)
                {
                    var item = _parser.ParsePath(path);
                    item.BoxId = targetBox.Id;
                    item.DisplayName = OrganizeDisplayName(path);

                    if (targetBox.Tabs.Count > 0)
                    {
                        var tabKey = MapCategoryToTabKey(rawCat);
                        var tab = targetBox.Tabs.FirstOrDefault(t => t.Key == tabKey) ?? NewTab(targetBox, tabKey);
                        item.Order = tab.Items.Count;
                        tab.Items.Add(item);
                    }
                    else
                    {
                        item.Order = targetBox.Items.Count;
                        targetBox.Items.Add(item);
                    }

                    // 严格二选一互斥：若桌面层有此路径残留则移除
                    var dup = DesktopItems.FirstOrDefault(d => string.Equals(d.TargetPath, path, StringComparison.OrdinalIgnoreCase));
                    if (dup is not null) DesktopItems.Remove(dup);

                    ExtractIconAsync(item);
                    ScheduleSave();
                    return;
                }
            }

            // 未开启自动收纳或没有可用盒子时，作为桌面自由图标展示在桌面画布
            var (slotX, slotY) = Helpers.DesktopGridHelper.GetNextFreeSlot(DesktopItems);
            var freeItem = _parser.ParsePath(path);
            freeItem.X = slotX;
            freeItem.Y = slotY;
            freeItem.BoxId = Guid.Empty;
            freeItem.DisplayName = OrganizeDisplayName(path);
            DesktopItems.Add(freeItem);

            ExtractIconAsync(freeItem);
            ScheduleSave();
        }
        catch (Exception ex)
        {
            App.LogError(ex, "MainViewModel.HandleExternalFileCreated");
        }
    }

    /// <summary>
    /// 响应 Windows 内核通知：外部删除文件事件。
    /// 实时从桌面画布或抽屉盒子中同步移除，避免失效孤立图标。
    /// </summary>
    public void HandleExternalFileDeleted(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var settings = GetSettings();
            if (!settings.RealtimeSyncDesktop) return;

            bool changed = false;

            var desktopItem = DesktopItems.FirstOrDefault(d => string.Equals(d.TargetPath, path, StringComparison.OrdinalIgnoreCase));
            if (desktopItem is not null)
            {
                DesktopItems.Remove(desktopItem);
                changed = true;
            }

            foreach (var b in Boxes)
            {
                var boxItem = b.Items.FirstOrDefault(i => string.Equals(i.TargetPath, path, StringComparison.OrdinalIgnoreCase));
                if (boxItem is not null)
                {
                    b.Items.Remove(boxItem);
                    changed = true;
                }

                foreach (var t in b.Tabs)
                {
                    var tabItem = t.Items.FirstOrDefault(i => string.Equals(i.TargetPath, path, StringComparison.OrdinalIgnoreCase));
                    if (tabItem is not null)
                    {
                        t.Items.Remove(tabItem);
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                ScheduleSave();
            }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "MainViewModel.HandleExternalFileDeleted");
        }
    }

    /// <summary>
    /// 响应 Windows 内核通知：外部重命名事件。
    /// 实时就地更新文件路径与显示名，并刷新图标。
    /// </summary>
    public void HandleExternalFileRenamed(string oldPath, string newPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath)) return;
            var settings = GetSettings();
            if (!settings.RealtimeSyncDesktop) return;

            bool changed = false;
            var toExtract = new List<BoxItem>();

            var desktopItem = DesktopItems.FirstOrDefault(d => string.Equals(d.TargetPath, oldPath, StringComparison.OrdinalIgnoreCase));
            if (desktopItem is not null)
            {
                desktopItem.TargetPath = newPath;
                desktopItem.DisplayName = OrganizeDisplayName(newPath);
                toExtract.Add(desktopItem);
                changed = true;
            }

            foreach (var b in Boxes)
            {
                var boxItem = b.Items.FirstOrDefault(i => string.Equals(i.TargetPath, oldPath, StringComparison.OrdinalIgnoreCase));
                if (boxItem is not null)
                {
                    boxItem.TargetPath = newPath;
                    boxItem.DisplayName = OrganizeDisplayName(newPath);
                    toExtract.Add(boxItem);
                    changed = true;
                }

                foreach (var t in b.Tabs)
                {
                    var tabItem = t.Items.FirstOrDefault(i => string.Equals(i.TargetPath, oldPath, StringComparison.OrdinalIgnoreCase));
                    if (tabItem is not null)
                    {
                        tabItem.TargetPath = newPath;
                        tabItem.DisplayName = OrganizeDisplayName(newPath);
                        toExtract.Add(tabItem);
                        changed = true;
                    }
                }
            }

            if (toExtract.Count > 0)
            {
                ExtractIconsInBackground(toExtract);
            }

            if (changed)
            {
                ScheduleSave();
            }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "MainViewModel.HandleExternalFileRenamed");
        }
    }

    /// <summary>
    /// 将条目从盒子移出到桌面自由层。物理文件保持在桌面不变，仅更新视图与坐标。
    /// </summary>
    public bool MoveItemToDesktop(BoxItem item, double dropX, double dropY)
    {
        RemoveItemAnywhere(item);
        var (snapX, snapY) = Helpers.DesktopGridHelper.SnapToGrid(dropX, dropY, DesktopItems);
        item.X = snapX;
        item.Y = snapY;
        item.BoxId = Guid.Empty;
        DesktopItems.Add(item);
        ExtractIconAsync(item);
        ScheduleSave();
        return true;
    }

    public bool MoveItemToDesktop(Guid itemId, double dropX, double dropY)
    {
        var found = FindItemAndContainer(itemId);
        if (found is null) return false;
        return MoveItemToDesktop(found.Value.Item, dropX, dropY);
    }

    public void MoveItemsToDesktop(IEnumerable<Guid> itemIds, double dropX, double dropY)
    {
        double curX = dropX;
        double curY = dropY;
        foreach (var id in itemIds)
        {
            var found = FindItemAndContainer(id);
            if (found is not null)
            {
                MoveItemToDesktop(found.Value.Item, curX, curY);
                curY += Helpers.DesktopGridHelper.CellHeight;
            }
        }
    }

    /// <summary>
    /// 在桌面自由层上调整单个图标的位置。
    /// </summary>
    public void RepositionDesktopItem(BoxItem item, double dropX, double dropY)
    {
        var (snapX, snapY) = Helpers.DesktopGridHelper.SnapToGrid(dropX, dropY, DesktopItems.Where(i => i != item));
        item.X = snapX;
        item.Y = snapY;
        ScheduleSave();
    }

    /// <summary>
    /// 从外部拖入文件/URL 到桌面自由层。
    /// </summary>
    public void AddDesktopItem(string target, double dropX, double dropY)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        var existing = DesktopItems.FirstOrDefault(d => string.Equals(d.TargetPath, target, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            RepositionDesktopItem(existing, dropX, dropY);
            return;
        }

        var item = target.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? _parser.ParseUrl(target)
            : _parser.ParsePath(target);

        var (snapX, snapY) = Helpers.DesktopGridHelper.SnapToGrid(dropX, dropY, DesktopItems);
        item.X = snapX;
        item.Y = snapY;
        item.BoxId = Guid.Empty;
        DesktopItems.Add(item);
        ExtractIconAsync(item);
        ScheduleSave();
    }

    [RelayCommand]
    private void AddBox()
    {
        AddBoxSynced(new BoxViewModel(new Box
        {
            Name = $"盒子 {Boxes.Count + 1}",
            Order = Boxes.Count,
            AutoHideAtEdge = GetSettings().AutoHideAtEdge
        }));
        ScheduleSave();
    }

    [RelayCommand]
    private void RemoveBox(BoxViewModel? box)
    {
        if (box is null) return;
        foreach (var it in box.Items.Concat(box.Tabs.SelectMany(t => t.Items)).ToList())
        {
            MoveItemToDesktop(it, it.X, it.Y);
        }
        Boxes.Remove(box);
        ScheduleSave();
    }

    /// <summary>双击桌面空白处触发的显隐切换事件。</summary>
    public event EventHandler? DesktopVisibilityToggled;

    /// <summary>切换所有桌面盒子与未归类图标的可见性（双击桌面空白处）。</summary>
    [RelayCommand]
    public void ToggleDesktopVisibility()
    {
        DesktopVisibilityToggled?.Invoke(this, EventArgs.Empty);
    }

    public void AddItemToBox(BoxViewModel box, string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;

        // 若从桌面自由层拖入，从桌面自由层集合中移除（进入盒子，实现“二选一”）
        var existingDesktop = DesktopItems.FirstOrDefault(d => string.Equals(d.TargetPath, target, StringComparison.OrdinalIgnoreCase));
        if (existingDesktop is not null)
        {
            DesktopItems.Remove(existingDesktop);
        }

        var item = target.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? _parser.ParseUrl(target)
            : _parser.ParsePath(target);

        item.BoxId = box.Id;
        item.Order = box.DisplayItems.Count;   // 标签模式=当前标签,普通模式=Items
        box.DisplayItems.Add(item);
        ExtractIconAsync(item);   // 单个拖入:后台提取,不阻塞
        ScheduleSave();
    }

    /// <summary>跨盒子/跨标签或从桌面自由层移动单个条目。</summary>
    public bool MoveItemToBox(Guid itemId, BoxViewModel targetBox, BoxTab? targetTab)
    {
        var found = FindItemAndContainer(itemId);
        if (found is null) return false;
        var (item, sourceBox, sourceTab) = found.Value;

        var targetList = targetBox.IsTabbed
            ? (targetTab?.Items ?? targetBox.SelectedTab?.Items)
            : targetBox.Items;

        if (targetList is null) return false;

        // 同一盒子同一标签内无需移动
        if (sourceBox is not null && sourceBox.Id == targetBox.Id && Equals(sourceTab, targetTab ?? targetBox.SelectedTab))
            return false;

        // 去重：若目标已有该 TargetPath 的条目，则不重复添加，只需从源移除
        var duplicate = targetList.FirstOrDefault(x => string.Equals(x.TargetPath, item.TargetPath, StringComparison.OrdinalIgnoreCase));
        if (duplicate is not null)
        {
            RemoveItemAnywhere(item);
            ScheduleSave();
            return true;
        }

        // 从源容器中移除
        if (sourceBox is null)
        {
            DesktopItems.Remove(item);
        }
        else if (sourceTab is not null)
        {
            sourceTab.Items.Remove(item);
        }
        else
        {
            sourceBox.Items.Remove(item);
        }

        // 更新状态并加入目标
        item.BoxId = targetBox.Id;
        item.Order = targetList.Count;
        targetList.Add(item);

        ScheduleSave();
        return true;
    }

    /// <summary>跨盒子/跨标签批量移动多个条目。</summary>
    public void MoveItemsToBox(IEnumerable<Guid> itemIds, BoxViewModel targetBox, BoxTab? targetTab)
    {
        bool anyMoved = false;
        foreach (var id in itemIds)
        {
            if (MoveItemToBox(id, targetBox, targetTab))
                anyMoved = true;
        }
        if (anyMoved) ScheduleSave();
    }

    public (BoxItem Item, BoxViewModel? Box, BoxTab? Tab)? FindItemAndContainer(Guid itemId)
    {
        var inDesktop = DesktopItems.FirstOrDefault(i => i.Id == itemId);
        if (inDesktop is not null) return (inDesktop, null, null);

        foreach (var box in Boxes)
        {
            var inItems = box.Items.FirstOrDefault(i => i.Id == itemId);
            if (inItems is not null) return (inItems, box, null);

            foreach (var tab in box.Tabs)
            {
                var inTab = tab.Items.FirstOrDefault(i => i.Id == itemId);
                if (inTab is not null) return (inTab, box, tab);
            }
        }
        return null;
    }

    /// <summary>从任意盒子(含任意标签)或桌面自由层移除一个条目。</summary>
    public void RemoveItemAnywhere(BoxItem item)
    {
        if (DesktopItems.Remove(item))
        {
            ScheduleSave();
            return;
        }

        foreach (var box in Boxes)
        {
            if (box.Items.Remove(item)) { ScheduleSave(); return; }
            foreach (var t in box.Tabs)
                if (t.Items.Remove(item)) { ScheduleSave(); return; }
        }
    }

    /// <summary>清理目标已不存在的本地文件/文件夹引用(系统图标与网址保留)。返回移除数量。</summary>
    public int PruneMissingItems()
    {
        var missing = AllItems()
            .Where(IsMissingLocalTarget)
            .ToList();
        if (missing.Count == 0) return 0;

        foreach (var item in missing)
            RemoveItemAnywhere(item);
        return missing.Count;
    }

    /// <summary>判断条目是否为本地路径且目标当前不存在(已删/移走)。</summary>
    public static bool IsMissingLocalTarget(BoxItem item)
    {
        if (item.Type is ItemType.SystemIcon or ItemType.Url) return false;
        var path = item.TargetPath;
        if (string.IsNullOrWhiteSpace(path)) return true;
        if (path.StartsWith("::", StringComparison.Ordinal)) return false;
        if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            return !File.Exists(path) && !Directory.Exists(path);
        }
        catch
        {
            // 无法探测时保守保留,避免网络盘短暂离线被误删。
            return false;
        }
    }

    // ---- 选中态 + 批量操作(跨盒子):所有 BoxItem.IsSelected 汇总 ----

    /// <summary>遍历所有盒子(含标签)及桌面自由层的条目。选中操作/批量操作用。</summary>
    public IEnumerable<BoxItem> AllItems()
    {
        foreach (var box in Boxes)
        {
            foreach (var it in box.Items) yield return it;
            foreach (var t in box.Tabs)
                foreach (var it in t.Items) yield return it;
        }
        foreach (var it in DesktopItems) yield return it;
    }

    /// <summary>清除所有选中(点空白/单选新项时调用)。</summary>
    public void ClearSelection()
    {
        foreach (var it in AllItems())
            if (it.IsSelected) it.IsSelected = false;
    }

    /// <summary>处理单个磁贴点击的选中逻辑:普通点击=单选(清其它、选当前),Ctrl=切换(多选)。</summary>
    public void HandleTileClick(BoxItem clicked, bool ctrl)
    {
        if (ctrl)
        {
            clicked.IsSelected = !clicked.IsSelected;
            return;
        }
        // 普通点击:若已有多选,只保留当前;否则正常单选
        var selected = GetSelectedItems();
        if (selected.Count > 1 || (selected.Count == 1 && selected[0] != clicked))
        {
            ClearSelection();
            clicked.IsSelected = true;
        }
        else
        {
            // 当前是唯一选中或都没选:切换
            clicked.IsSelected = !clicked.IsSelected;
        }
    }

    /// <summary>获取所有选中的条目。</summary>
    public List<BoxItem> GetSelectedItems() => AllItems().Where(i => i.IsSelected).ToList();

    /// <summary>批量从盒子移除选中的条目，移入桌面自由层。</summary>
    public void RemoveSelected()
    {
        var selected = GetSelectedItems();
        if (selected.Count == 0) return;
        foreach (var it in selected)
        {
            RemoveItemAnywhere(it);
            var (slotX, slotY) = Helpers.DesktopGridHelper.GetNextFreeSlot(DesktopItems);
            it.X = slotX;
            it.Y = slotY;
            it.BoxId = Guid.Empty;
            DesktopItems.Add(it);
        }
        ScheduleSave();
    }

    /// <summary>移除盒子中 TargetPath 命中 paths 的所有条目(跨盒子、跨标签)。</summary>
    private void RemoveItemsByPath(HashSet<string> paths)
    {
        foreach (var box in Boxes)
        {
            RemoveMatching(box.Items, paths);
            foreach (var t in box.Tabs) RemoveMatching(t.Items, paths);
        }
    }

    private static void RemoveMatching(System.Collections.Generic.IList<BoxItem> items, HashSet<string> paths)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (paths.Contains(items[i].TargetPath))
                items.RemoveAt(i);
        }
    }

    // ---- 一键整理(增量):多独立盒子排布 / 单标签盒子模式 ----
    [RelayCommand]
    private void Organize()
    {
        var settings = _store.Load().Settings;
        if (settings.MultiBoxOrganize)
            OrganizeMultiBoxes();
        else
            OrganizeSingleTabbedBox();
    }

    private void OrganizeMultiBoxes()
    {
        var scanned = _organize.ScanAndCategorize();
        var existing = new HashSet<string>(
            Boxes.SelectMany(b => b.Items.Concat(b.Tabs.SelectMany(t => t.Items))).Select(i => i.TargetPath),
            StringComparer.OrdinalIgnoreCase);
        var newEntries = scanned.Where(s => !existing.Contains(s.Path)).ToList();

        Rect workArea;
        try
        {
            workArea = SystemParameters.WorkArea;
            if (workArea.Width <= 0 || workArea.Height <= 0)
                workArea = new Rect(0, 0, 1920, 1080);
        }
        catch
        {
            workArea = new Rect(0, 0, 1920, 1080);
        }

        const double BoxW = 280;
        const double MarginRight = 24;
        const double MarginTop = 24;
        const double GapY = 14;
        const double GapX = 16;

        double curX = Math.Max(20, workArea.Right - BoxW - MarginRight);
        double curY = workArea.Top + MarginTop;

        var existingOrganizeBoxes = Boxes.Where(b => b.Key?.StartsWith("box.organize.") == true).ToList();
        if (existingOrganizeBoxes.Count > 0)
        {
            var maxBottom = existingOrganizeBoxes.Max(b => b.Y + b.Height);
            if (maxBottom + 180 <= workArea.Bottom - 20)
            {
                curY = maxBottom + GapY;
                curX = existingOrganizeBoxes.First().X;
            }
        }

        var allItems = new List<BoxItem>();
        var touchedBoxes = new List<BoxViewModel>(existingOrganizeBoxes);

        var categoryGroups = new (string BoxKey, string LocKey, Func<string, bool> Matcher)[]
        {
            ("box.organize.apps",    "cat.apps",   c => c is "cat.apps" or "cat.shortcut"),
            ("box.organize.docs",    "cat.docs",   c => c is "cat.docs" or "cat.archive"),
            ("box.organize.folders", "cat.folder", c => c is "cat.folder"),
            ("box.organize.others",  "cat.other",  c => c is not ("cat.apps" or "cat.shortcut" or "cat.docs" or "cat.archive" or "cat.folder"))
        };

        foreach (var def in categoryGroups)
        {
            var matchingEntries = newEntries.Where(e => def.Matcher(e.Category)).ToList();
            var box = Boxes.FirstOrDefault(b => b.Key == def.BoxKey);

            if (box is null)
            {
                if (matchingEntries.Count == 0) continue;

                double h = Math.Clamp(180 + (matchingEntries.Count / 3) * 40, 200, 320);
                if (curY + h > workArea.Bottom - 20)
                {
                    curX = Math.Max(20, curX - BoxW - GapX);
                    curY = workArea.Top + MarginTop;
                }

                box = new BoxViewModel(new Box
                {
                    Key = def.BoxKey,
                    Name = _localizer[def.LocKey],
                    Width = BoxW,
                    Height = h,
                    X = curX,
                    Y = curY,
                    AutoHideAtEdge = GetSettings().AutoHideAtEdge
                });
                AddBoxSynced(box);
                curY += h + GapY;
            }

            if (!touchedBoxes.Contains(box)) touchedBoxes.Add(box);

            foreach (var it in matchingEntries.OrderBy(e => System.IO.Path.GetFileName(e.Path)))
            {
                var desktopItem = DesktopItems.FirstOrDefault(d => string.Equals(d.TargetPath, it.Path, StringComparison.OrdinalIgnoreCase));
                if (desktopItem is not null) DesktopItems.Remove(desktopItem);

                var item = _parser.ParsePath(it.Path);
                item.BoxId = box.Id;
                item.DisplayName = OrganizeDisplayName(it.Path);
                item.Order = box.Items.Count;
                box.Items.Add(item);
                allItems.Add(item);
            }
        }

        bool sysAdded = false;
        var sysBox = Boxes.FirstOrDefault(b => b.Key is "box.organize.sysicons" or "box.systemicons" or "box.sysicons");
        bool hasSysTab = Boxes.Any(b => b.Tabs.Any(t => t.Key == "tab.sysicons"));
        if (sysBox is null && !hasSysTab && touchedBoxes.Count > 0)
        {
            double h = 180;
            if (curY + h > workArea.Bottom - 20)
            {
                curX = Math.Max(20, curX - BoxW - GapX);
                curY = workArea.Top + MarginTop;
            }
            sysBox = new BoxViewModel(new Box
            {
                Key = "box.organize.sysicons",
                Name = _localizer["tab.sysicons"],
                Width = BoxW,
                Height = h,
                X = curX,
                Y = curY,
                AutoHideAtEdge = GetSettings().AutoHideAtEdge
            });
            AddBoxSynced(sysBox);
            touchedBoxes.Add(sysBox);

            foreach (var sDef in SystemIcons.Definitions)
            {
                var item = new BoxItem
                {
                    Type = ItemType.SystemIcon,
                    TargetPath = sDef.Clsid,
                    DisplayName = sDef.Name,
                    BoxId = sysBox.Id,
                    Order = sysBox.Items.Count
                };
                sysBox.Items.Add(item);
                allItems.Add(item);
            }
            sysAdded = true;
        }

        _organize.RecordBoxIds(touchedBoxes.Select(b => b.Id));

        // 方案 1 全托管模式：整理后清空已入盒的桌面自由层条目，彻底杜绝重复！
        var allBoxed = new HashSet<string>(
            Boxes.SelectMany(b => b.Items.Concat(b.Tabs.SelectMany(t => t.Items)))
                 .Select(i => i.TargetPath), StringComparer.OrdinalIgnoreCase);
        var duplicatesAfterOrganize = DesktopItems.Where(d => allBoxed.Contains(d.TargetPath)).ToList();
        foreach (var d in duplicatesAfterOrganize) DesktopItems.Remove(d);

        Save();
        Services.LogService.Info("Organize.MultiBox.Done",
            $"new={newEntries.Count} boxesTotal={Boxes.Count} organizeBoxes={touchedBoxes.Count}");

        if (allItems.Count > 0) ExtractIconsInBackground(allItems);

        string msg;
        if (newEntries.Count == 0)
        {
            msg = sysAdded ? _localizer["dialog.organize.empty.sysAdded"] : _localizer["dialog.organize.empty.done"];
        }
        else
        {
            msg = string.Format(_localizer["dialog.organize.multibox.done"],
                newEntries.Count,
                sysAdded ? _localizer["dialog.organize.sysIconsTag"] : "");
        }
        InputDialog.Inform(msg);
    }

    private void OrganizeSingleTabbedBox()
    {
        // 找整理盒子:manifest 指向 → 失效则回退找现有「桌面整理」标签盒子 → 都没有才新建。
        // 回退查找可防止 manifest 丢失/损坏时重复建盒子。
        Guid? knownId = _organize.GetOrganizeBoxId();
        var box = knownId.HasValue ? Boxes.FirstOrDefault(b => b.Id == knownId.Value) : null;
        box ??= Boxes.FirstOrDefault(b => b.Key == "box.organize");
        bool firstTime = box is null;

        if (box is null)
        {
            var workArea = SystemParameters.WorkArea;
            double defaultW = 360;
            double defaultH = Math.Min(620, workArea.Height - 60);
            double defaultX = Math.Max(20, workArea.Right - defaultW - 24);
            double defaultY = workArea.Top + 24;
            box = new BoxViewModel(new Box
            {
                Key = "box.organize",
                Name = _localizer["box.organize"],
                Width = defaultW,
                Height = defaultH,
                X = defaultX,
                Y = defaultY,
                AutoHideAtEdge = GetSettings().AutoHideAtEdge
            });
            AddBoxSynced(box);
        }

        box = ConsolidateMultiBoxesToSingleTabbedBox(box);
        if (box is null) return;
        _organize.RecordBoxIds(new[] { box.Id });   // 始终刷新,确保 manifest 指向当前整理盒子

        // 去重:整理盒子历史可能存在同一文件的重复条目(旧版整理逻辑/多次手动拖入),
        // 导致移除一条后该文件仍"存在"于盒子另一标签,整理时无法重新收录("移除后只回来部分")。
        // 整理前按 TargetPath 跨标签去重,每个文件只保留首次出现的条目。
        DedupOrganizeBox(box);

        // 重新归类:分类规则变化(如新增 .py 归文档)后,历史条目可能停在错误的标签。
        // 按当前 Categorizer 规则把每个文件移到正确标签,避免"改了分类旧文件还留在其他标签"。
        ReclassifyOrganizeBox(box);

        // 增量:扫描 → 排除已在整理盒子里的 → 分类并入对应标签
        var scanned = _organize.ScanAndCategorize();
        var existing = new HashSet<string>(
            box.Tabs.SelectMany(t => t.Items).Select(i => i.TargetPath),
            StringComparer.OrdinalIgnoreCase);
        var newEntries = scanned.Where(s => !existing.Contains(s.Path)).ToList();

        var allItems = new List<BoxItem>();
        BoxTab? firstChangedTab = null;   // 第一个收到新文件的标签:整理后切到它,让用户立即看到结果
        foreach (var g in newEntries.GroupBy(e => MapCategoryToTabKey(e.Category)).OrderBy(g => CategoryOrder(g.Key)))
        {
            var tab = box.Tabs.FirstOrDefault(t => t.Key == g.Key) ?? NewTab(box, g.Key);
            firstChangedTab ??= tab;
            foreach (var it in g.OrderBy(e => System.IO.Path.GetFileName(e.Path)))
            {
                var desktopItem = DesktopItems.FirstOrDefault(d => string.Equals(d.TargetPath, it.Path, StringComparison.OrdinalIgnoreCase));
                if (desktopItem is not null) DesktopItems.Remove(desktopItem);

                var item = _parser.ParsePath(it.Path);
                item.BoxId = box.Id;
                item.DisplayName = OrganizeDisplayName(it.Path);
                item.Order = tab.Items.Count;
                tab.Items.Add(item);
                allItems.Add(item);
            }
        }

        // 系统图标标签(首次或缺失时补上,放最后)
        bool sysAdded = EnsureSystemIconsTab(box, allItems);

        // 保持标签顺序规整：常用软件、文档资料、我的文件夹、未归类、系统图标
        var desiredOrder = new[] { CategorizerService.Program, CategorizerService.Document, CategorizerService.FolderCat, CategorizerService.Other, "tab.sysicons" };
        var orderedTabs = box.Tabs.OrderBy(t => {
            int idx = Array.IndexOf(desiredOrder, t.Key);
            return idx >= 0 ? idx : 99;
        }).ToList();
        for (int i = 0; i < orderedTabs.Count; i++)
        {
            int oldIdx = box.Tabs.IndexOf(orderedTabs[i]);
            if (oldIdx != i && oldIdx >= 0) box.Tabs.Move(oldIdx, i);
        }

        // 切到第一个有新文件的标签;无新增时保持首个标签。避免新增文件在其它标签而用户以为"没回来"。
        box.SelectedTab = firstChangedTab ?? box.Tabs.FirstOrDefault();

        // 方案 1 全托管模式：整理后清空已入盒的桌面自由层条目，彻底杜绝重复！
        var allBoxedSingle = new HashSet<string>(
            Boxes.SelectMany(b => b.Items.Concat(b.Tabs.SelectMany(t => t.Items)))
                 .Select(i => i.TargetPath), StringComparer.OrdinalIgnoreCase);
        var duplicatesAfterSingle = DesktopItems.Where(d => allBoxedSingle.Contains(d.TargetPath)).ToList();
        foreach (var d in duplicatesAfterSingle) DesktopItems.Remove(d);

        Save();
        Services.LogService.Info("Organize.Done",
            $"new={newEntries.Count} boxes={Boxes.Count} organizeBox={box.Id} tabs={box.Tabs.Count}");
        if (allItems.Count > 0) ExtractIconsInBackground(allItems);

        string msg;
        if (newEntries.Count == 0)
        {
            msg = firstTime ? _localizer["dialog.organize.empty.first"]
                : (sysAdded ? _localizer["dialog.organize.empty.sysAdded"] : _localizer["dialog.organize.empty.done"]);
        }
        else
        {
            msg = string.Format(_localizer["dialog.organize.done"],
                newEntries.Count,
                sysAdded ? _localizer["dialog.organize.sysIconsTag"] : "");
        }
        InputDialog.Inform(msg);
    }

    /// <summary>
    /// 将历史分散的独立整理盒子（box.organize.*）合并收纳到单个多标签整理盒子中（360 风格）。
    /// </summary>
    public BoxViewModel? ConsolidateMultiBoxesToSingleTabbedBox(BoxViewModel? targetBox = null)
    {
        var multiBoxes = Boxes.Where(b => b.Key != null && b.Key.StartsWith("box.organize.")).ToList();
        if (multiBoxes.Count == 0 && targetBox is not null) return targetBox;
        if (multiBoxes.Count == 0 && !Boxes.Any(b => b.Key == "box.organize")) return null;

        var box = targetBox ?? Boxes.FirstOrDefault(b => b.Key == "box.organize");
        if (box is null)
        {
            var workArea = SystemParameters.WorkArea;
            double defaultW = 360;
            double defaultH = Math.Min(620, workArea.Height - 60);
            double defaultX = Math.Max(20, workArea.Right - defaultW - 24);
            double defaultY = workArea.Top + 24;
            box = new BoxViewModel(new Box
            {
                Key = "box.organize",
                Name = _localizer["box.organize"],
                Width = defaultW,
                Height = defaultH,
                X = defaultX,
                Y = defaultY,
                AutoHideAtEdge = GetSettings().AutoHideAtEdge
            });
            AddBoxSynced(box);
        }

        foreach (var mb in multiBoxes.Where(b => b.Id != box.Id).ToList())
        {
            string targetTabKey = mb.Key switch
            {
                "box.organize.apps" => CategorizerService.Program,
                "box.organize.docs" => CategorizerService.Document,
                "box.organize.folders" => CategorizerService.FolderCat,
                "box.organize.sysicons" => "tab.sysicons",
                _ => CategorizerService.Other
            };

            var tab = box.Tabs.FirstOrDefault(t => t.Key == targetTabKey) ?? NewTab(box, targetTabKey);
            foreach (var it in mb.Items.Concat(mb.Tabs.SelectMany(t => t.Items)))
            {
                if (!tab.Items.Any(existingItem => string.Equals(existingItem.TargetPath, it.TargetPath, StringComparison.OrdinalIgnoreCase)))
                {
                    it.BoxId = box.Id;
                    it.Order = tab.Items.Count;
                    tab.Items.Add(it);
                }
            }
            Boxes.Remove(mb);
        }

        var desiredOrder = new[] { CategorizerService.Program, CategorizerService.Document, CategorizerService.FolderCat, CategorizerService.Other, "tab.sysicons" };
        var orderedTabs = box.Tabs.OrderBy(t => {
            int idx = Array.IndexOf(desiredOrder, t.Key);
            return idx >= 0 ? idx : 99;
        }).ToList();
        for (int i = 0; i < orderedTabs.Count; i++)
        {
            int oldIdx = box.Tabs.IndexOf(orderedTabs[i]);
            if (oldIdx != i && oldIdx >= 0) box.Tabs.Move(oldIdx, i);
        }

        box.SelectedTab = box.Tabs.FirstOrDefault();
        return box;
    }

    /// <summary>新建分类标签并加入盒子。catKey 是分类稳定 key(cat.xxx);Name 用当前语言翻译作可读备份。</summary>
    private BoxTab NewTab(BoxViewModel box, string catKey)
    {
        var tab = new BoxTab { Key = catKey, Name = _localizer[catKey] };
        box.Tabs.Add(tab);
        return tab;
    }

    /// <summary>确保整理盒子有「系统图标」标签(此电脑/回收站/控制面板/网络)。已有(含独立系统图标盒子)则不动。</summary>
    private bool EnsureSystemIconsTab(BoxViewModel box, List<BoxItem> extracted)
    {
        if (box.Tabs.Any(t => t.Key == "tab.sysicons")
            || Boxes.Any(b => b.Key is "box.sysicons" or "box.organize.sysicons" or "box.systemicons"))
            return false;
        var tab = new BoxTab { Key = "tab.sysicons", Name = _localizer["tab.sysicons"] };
        foreach (var def in SystemIcons.Definitions)
        {
            var item = new BoxItem
            {
                Type = ItemType.SystemIcon,
                TargetPath = def.Clsid,
                DisplayName = def.Name,
                BoxId = box.Id,
                Order = tab.Items.Count
            };
            tab.Items.Add(item);
            extracted.Add(item);
        }
        box.Tabs.Add(tab);
        return true;
    }

    /// <summary>整理时的显示名:.lnk 去扩展名,其余用完整文件名(与旧版一致)。</summary>
    private static string OrganizeDisplayName(string path)
    {
        var n = System.IO.Path.GetFileName(path);
        return n.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            ? System.IO.Path.GetFileNameWithoutExtension(n) : n;
    }

    /// <summary>整理盒子按 TargetPath 跨标签去重:同一文件只保留首次出现的条目。
    /// 系统图标(以 :: 开头)按 TargetPath 也唯一化。修复历史重复条目导致"移除后整理只回来部分"。</summary>
    private static void DedupOrganizeBox(BoxViewModel box)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int removed = 0;
        foreach (var t in box.Tabs)
        {
            for (int i = t.Items.Count - 1; i >= 0; i--)
            {
                var path = t.Items[i].TargetPath;
                if (!seen.Add(path))
                {
                    t.Items.RemoveAt(i);
                    removed++;
                }
            }
        }
        if (removed > 0)
            App.LogError(new Exception($"DedupOrganizeBox removed {removed} duplicate item(s)"), "Organize.dedup");
    }

    /// <summary>按当前分类规则重新归类整理盒子的历史条目。
    /// 分类规则会演进(如新增 .py 归文档),旧条目按当时规则分到了某标签,改规则后不会自动迁移。
    /// 整理时检测"条目当前标签 != 当前分类结果",把不符的移到正确标签。系统图标不动(无扩展名分类)。</summary>
    private void ReclassifyOrganizeBox(BoxViewModel box)
    {
        var moves = new List<(BoxItem item, BoxTab from, string catKey)>();
        foreach (var t in box.Tabs)
        {
            foreach (var it in t.Items)
            {
                if (it.Type == ItemType.SystemIcon) continue;
                if (it.TargetPath.StartsWith("::", StringComparison.Ordinal)) continue;
                var rawCat = _categorizer.Categorize(it.TargetPath);
                var catKey = MapCategoryToTabKey(rawCat);
                if (!string.Equals(catKey, t.Key, StringComparison.Ordinal))
                    moves.Add((it, t, catKey));
            }
        }
        foreach (var (item, from, catKey) in moves)
        {
            from.Items.Remove(item);
            var to = box.Tabs.FirstOrDefault(t => t.Key == catKey) ?? NewTab(box, catKey);
            item.Order = to.Items.Count;
            to.Items.Add(item);
        }
        if (moves.Count > 0)
            App.LogError(new Exception($"ReclassifyOrganizeBox moved {moves.Count} item(s)"), "Organize.reclassify");
    }

    private static string MapCategoryToTabKey(string category)
    {
        if (category is CategorizerService.Program or CategorizerService.Shortcut)
            return CategorizerService.Program; // 常用软件
        if (category is CategorizerService.Document or CategorizerService.Archive)
            return CategorizerService.Document; // 文档资料
        if (category is CategorizerService.FolderCat)
            return CategorizerService.FolderCat; // 我的文件夹
        return CategorizerService.Other; // 未归类
    }

    private static int CategoryOrder(string c)
    {
        int i = Array.IndexOf(CategoryOrderArr, c);
        return i < 0 ? 99 : i;
    }

    // ---- 系统图标盒子(回收站/此电脑/控制面板)----
    [RelayCommand]
    private void AddSystemIconsBox()
    {
        if (Boxes.Any(b => b.Key is "box.sysicons" or "box.organize.sysicons" or "box.systemicons"))
        {
            InputDialog.Inform(_localizer["dialog.sysIcons.exists"]);
            return;
        }

        // 整理盒子里已有「系统图标」标签时不再另建独立盒子，直接切到该标签，避免桌面上出现两份系统图标。
        var hostBox = Boxes.FirstOrDefault(b => b.Tabs.Any(t => t.Key == "tab.sysicons"));
        if (hostBox is not null)
        {
            hostBox.SelectedTab = hostBox.Tabs.First(t => t.Key == "tab.sysicons");
            if (hostBox.IsCollapsed) hostBox.ToggleCollapse();
            ScheduleSave();
            var hostTitle = !string.IsNullOrEmpty(hostBox.Key) ? _localizer[hostBox.Key] : hostBox.Name;
            InputDialog.Inform(string.Format(_localizer["dialog.sysIcons.existsInTab"], hostTitle));
            return;
        }

        var box = new BoxViewModel(new Box
        {
            Key = "box.sysicons",
            Name = _localizer["box.sysicons"],
            Width = 240,
            Height = 200,
            AutoHideAtEdge = GetSettings().AutoHideAtEdge
        });
        var items = new List<BoxItem>();
        foreach (var def in SystemIcons.Definitions)
        {
            var item = new BoxItem
            {
                Type = ItemType.SystemIcon,
                TargetPath = def.Clsid,
                DisplayName = def.Name,
                BoxId = box.Id,
                Order = box.Items.Count
            };
            box.Items.Add(item);
            items.Add(item);
        }

        PlaceBoxAtNextSlot(box);
        AddBoxSynced(box);

        // 同时顺带修复其他盒子中缓存路径可能已失效的系统图标，避免跨盒子状态不一致
        foreach (var existingSys in CollectSystemIconItems())
        {
            if (!items.Contains(existingSys) &&
                (string.IsNullOrEmpty(existingSys.IconCachePath) || !File.Exists(existingSys.IconCachePath)))
            {
                items.Add(existingSys);
            }
        }

        Save();
        ExtractIconsInBackground(items);
    }

    private void PlaceBoxAtNextSlot(BoxViewModel box)
    {
        int idx = Boxes.Count;
        int cols = Math.Max(1, (int)((ScreenWidth - 40) / 260));
        box.X = 40 + (idx % cols) * 260;
        box.Y = 40 + (idx / cols) * 340;
    }

    // ---- 标签盒子:手动合并 / 拆分 ----

    /// <summary>普通盒子转标签盒子:现有条目移入首个标签。</summary>
    [RelayCommand]
    private void ConvertToTabbed(BoxViewModel? box)
    {
        if (box is null || box.IsTabbed) return;
        var tab = new BoxTab { Name = string.IsNullOrWhiteSpace(box.Name) ? "标签 1" : box.Name };
        foreach (var it in box.Items.ToList())
        {
            it.BoxId = box.Id;
            tab.Items.Add(it);
        }
        box.Items.Clear();
        box.Tabs.Add(tab);
        box.SelectedTab = tab;
        ScheduleSave();
    }

    /// <summary>把 other 合并进 target 作为新标签(普通盒子或标签盒子均可)。</summary>
    public void MergeIn(BoxViewModel target, BoxViewModel other)
    {
        if (target.Id == other.Id) return;

        if (other.IsTabbed)
        {
            foreach (var t in other.Tabs.ToList())
            {
                var nt = new BoxTab { Name = t.Name };
                foreach (var it in t.Items.ToList()) { it.BoxId = target.Id; nt.Items.Add(it); }
                target.Tabs.Add(nt);
            }
        }
        else
        {
            var nt = new BoxTab { Name = string.IsNullOrWhiteSpace(other.Name) ? "标签" : other.Name };
            foreach (var it in other.Items.ToList()) { it.BoxId = target.Id; nt.Items.Add(it); }
            target.Tabs.Add(nt);
        }

        target.SelectedTab = target.Tabs.LastOrDefault();
        Boxes.Remove(other);
        ScheduleSave();
    }

    /// <summary>标签盒子拆分为独立盒子:每个标签变成一个盒子,位置略有错开。</summary>
    [RelayCommand]
    private void SplitBox(BoxViewModel? box)
    {
        if (box is null || !box.IsTabbed) return;
        if (!InputDialog.Confirm(string.Format(_localizer["dialog.split.confirm"], box.Header, box.Tabs.Count)))
            return;

        int index = Boxes.IndexOf(box);
        double baseX = box.X, baseY = box.Y;
        var created = new List<BoxViewModel>();
        int i = 0;
        foreach (var tab in box.Tabs.ToList())
        {
            var nb = new BoxViewModel(new Box
            {
                Name = tab.Name,
                X = baseX + (i % 4) * 30,
                Y = baseY + (i / 4) * 30,
                Width = box.Width,
                Height = box.Height,
                AutoHideAtEdge = box.AutoHideAtEdge
            });
            foreach (var it in tab.Items.ToList()) { it.BoxId = nb.Id; nb.Items.Add(it); }
            created.Add(nb);
            i++;
        }

        Boxes.Remove(box);
        for (int j = 0; j < created.Count; j++)
        {
            created[j].SyncViewMode(GlobalViewMode);
            Boxes.Insert(index + j, created[j]);
        }
        ScheduleSave();
    }

    // ---- 桌面图标显隐(纯视觉,不动文件)----
    /// <summary>当前桌面图标是否可见(可观察:按钮颜色据此变化)。</summary>
    [ObservableProperty] private bool _desktopIconsVisible = true;

    [RelayCommand]
    private void ToggleDesktopIcons()
    {
        var visible = !DesktopIconsVisible;
        _desktopIcons.SetVisible(visible);
        DesktopIconsVisible = visible;
    }

    /// <summary>启动后读取真实状态,刷新按钮颜色。</summary>
    public void RefreshDesktopIconsState() => DesktopIconsVisible = _desktopIcons.AreIconsVisible;

    /// <summary>后台批量提取图标,逐个回到 UI 线程更新(BoxItem.IconCachePath 可观察,磁贴自动刷新)。</summary>
    private void ExtractIconsInBackground(List<BoxItem> items)
    {
        Task.Run(() =>
        {
            foreach (var it in items)
            {
                try
                {
                    var icon = _icon.Extract(it.TargetPath);
                    var disp = Application.Current?.Dispatcher;
                    if (disp is null || disp.HasShutdownStarted) continue;
                    disp.BeginInvoke(new Action(() => it.IconCachePath = icon));
                }
                catch { /* 程序退出中或其他异常,忽略 */ }
            }
        });
    }

    private void ExtractIconAsync(BoxItem item) => ExtractIconsInBackground(new List<BoxItem> { item });

    /// <summary>当某个磁贴发现其缓存图标文件缺失时，异步自愈重建图标并持久化。</summary>
    public void HealMissingIcon(BoxItem item)
    {
        if (_disposed || item.Type == ItemType.Url || string.IsNullOrWhiteSpace(item.TargetPath))
            return;
        Task.Run(() =>
        {
            try
            {
                var icon = _icon.Extract(item.TargetPath);
                if (string.IsNullOrEmpty(icon)) return;
                var disp = Application.Current?.Dispatcher;
                if (disp is null || disp.HasShutdownStarted) return;
                disp.BeginInvoke(new Action(() =>
                {
                    if (!string.Equals(item.IconCachePath, icon, StringComparison.OrdinalIgnoreCase))
                    {
                        item.IconCachePath = icon;
                        ScheduleSave();
                    }
                    else
                    {
                        // 路径相同但文件刚恢复创建时，强制触发一次通知刷新图像
                        item.IconCachePath = null;
                        item.IconCachePath = icon;
                    }
                }));
            }
            catch { }
        });
    }

    /// <summary>在执行系统右键菜单命令(如清空回收站、删除文件)后主动延时刷新系统图标状态。</summary>
    public void ScheduleDelayedSystemIconRefresh()
    {
        if (_disposed) return;
        RefreshSystemIcons();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(700).ConfigureAwait(false);
                if (!_disposed) RefreshSystemIcons();
            }
            catch { }
        });
    }

    /// <summary>收到 shell 变化通知(回收站清空/还原、系统图标列表更新等)后,
    /// 重新提取所有系统图标(回收站空/满、此电脑盘符等状态会变)。forceRefresh=true 强制删旧缓存。</summary>
    private void RefreshSystemIcons()
    {
        if (_disposed) return;
        var sysItems = CollectSystemIconItems();
        if (sysItems.Count == 0) return;

        lock (_systemIconRefreshGate)
        {
            if (_systemIconRefreshRunning)
            {
                _pendingSystemIconRefreshItems = sysItems;
                return;
            }

            _systemIconRefreshRunning = true;
        }

        Task.Run(() => RefreshSystemIconsLoop(sysItems));
    }

    private List<BoxItem> CollectSystemIconItems()
    {
        return AllItems()
            .Where(it => it.Type == ItemType.SystemIcon || it.TargetPath.StartsWith("::", StringComparison.Ordinal))
            .ToList();
    }

    private void RefreshSystemIconsLoop(List<BoxItem> initialItems)
    {
        var currentItems = initialItems;
        while (true)
        {
            RefreshSystemIconSnapshot(currentItems);

            lock (_systemIconRefreshGate)
            {
                if (_pendingSystemIconRefreshItems is null)
                {
                    _systemIconRefreshRunning = false;
                    return;
                }

                currentItems = _pendingSystemIconRefreshItems;
                _pendingSystemIconRefreshItems = null;
            }
        }
    }

    private void RefreshSystemIconSnapshot(List<BoxItem> sysItems)
    {
        var targets = sysItems
            .GroupBy(i => i.TargetPath, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { TargetPath = g.Key, Items = g.ToList() })
            .ToList();

        foreach (var target in targets)
        {
            try
            {
                var icon = _icon.Extract(target.TargetPath, forceRefresh: true);
                var disp = Application.Current?.Dispatcher;
                if (disp is null || disp.HasShutdownStarted) continue;
                var affected = target.Items;
                disp.BeginInvoke(new Action(() =>
                {
                    bool changed = false;
                    foreach (var it in affected)
                    {
                        if (!string.Equals(it.IconCachePath, icon, StringComparison.OrdinalIgnoreCase))
                        {
                            it.IconCachePath = icon;
                            changed = true;
                        }
                    }
                    if (changed) ScheduleSave();
                }));
            }
            catch (Exception ex) { App.LogError(ex, "RefreshSystemIcons.Extract"); }
        }
    }

    /// <summary>为详细信息视图惰性填充每个条目的大小/修改时间(后台线程,逐个回 UI 更新)。</summary>
    public void EnsureDetailFields(BoxViewModel box)
    {
        // 收集所有条目:标签模式要覆盖每个标签(不只当前选中标签)——否则切到其它标签时,
        // 那些标签的 ModifiedText 仍是 null,详细信息视图里就不显示修改时间(“有的标签有,有的没有”)。
        var source = box.IsTabbed ? box.Tabs.SelectMany(t => t.Items) : box.Items;
        var items = source.Where(i => i.ModifiedText is null).ToList();
        if (items.Count == 0) return;
        Task.Run(() =>
        {
            foreach (var it in items)
            {
                string? size = null, mod = null;
                try
                {
                    // 系统图标/网址等没有文件实体,显示占位
                    if (it.Type == ItemType.SystemIcon || it.TargetPath.StartsWith("::") ||
                        it.Type == ItemType.Url || it.TargetPath.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        size = "—"; mod = "—";
                    }
                    else if (Directory.Exists(it.TargetPath))
                    {
                        size = "—"; // 文件夹不显示大小
                        mod = new DirectoryInfo(it.TargetPath).LastWriteTime.ToString("yyyy-MM-dd HH:mm");
                    }
                    else if (File.Exists(it.TargetPath))
                    {
                        var fi = new FileInfo(it.TargetPath);
                        size = FormatSize(fi.Length);
                        mod = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
                    }
                }
                catch { }

                var disp = Application.Current?.Dispatcher;
                if (disp is null || disp.HasShutdownStarted) continue;
                var s = size; var m = mod;
                disp.BeginInvoke(new Action(() => { it.SizeText = s; it.ModifiedText = m; }));
            }
        });
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GB"
    };

    // ---- 持久化 ----
    public void ScheduleSave()
    {
        if (_disposed) return;
        var timer = new Timer(_ =>
        {
            try
            {
                if (_disposed) return;
                var disp = Application.Current?.Dispatcher;
                if (disp is null)
                {
                    try { Save(); }
                    catch (Exception ex) { ReportPersistenceFailure(ex); }
                    return;
                }
                if (disp.HasShutdownStarted) return;
                disp.BeginInvoke(new Action(() =>
                {
                    try { Save(); }
                    catch (Exception ex) { ReportPersistenceFailure(ex); }
                }));
            }
            catch (Exception ex) { ReportPersistenceFailure(ex); }
        }, null, 300, Timeout.Infinite);
        Interlocked.Exchange(ref _debounce, timer)?.Dispose();
        if (_disposed && ReferenceEquals(
                Interlocked.CompareExchange(ref _debounce, null, timer), timer))
        {
            timer.Dispose();
        }
    }

    public void Save() => TrySave();

    public bool TrySave()
    {
        if (_disposed) return false;
        var disp = Application.Current?.Dispatcher;
        if (disp is not null && !disp.CheckAccess())
        {
            if (disp.HasShutdownStarted) return false;
            try
            {
                return disp.Invoke(TrySave);
            }
            catch (Exception ex) { ReportPersistenceFailure(ex); }
            return false;
        }

        try
        {
            var existing = _store.Load();
            var cfg = new AppConfig { Settings = existing.Settings };
            cfg.Settings.GlobalViewMode = GlobalViewMode;
            int order = 0;
            // 快照:避免后台线程枚举时集合被 UI 线程修改
            foreach (var b in Boxes.ToList())
            {
                var m = b.ToModel();
                m.Order = order++;
                cfg.Boxes.Add(m);
            }
            cfg.DesktopItems = DesktopItems.ToList();
            _store.Save(cfg);
            return true;
        }
        catch (Exception ex)
        {
            ReportPersistenceFailure(ex);
            return false;
        }
    }

    private void ReportPersistenceFailure(Exception exception)
    {
        try
        {
            Services.LogService.Error(exception, "MainViewModel.Save",
                $"boxes={Boxes.Count} path={Services.LogService.Truncate(_store?.ToString(), 120)}");
        }
        catch { }
        App.LogError(exception, "MainViewModel.Save");
        PersistenceFailed?.Invoke(this, exception);
    }

    /// <summary>语言切换后:刷新所有盒子与标签的 Header(显示名),让程序生成的项按新语言显示。</summary>
    private void RefreshAllHeaders()
    {
        foreach (var b in Boxes)
        {
            b.RefreshHeader();
            foreach (var t in b.Tabs) t.RefreshHeader();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Exchange(ref _debounce, null)?.Dispose();
        _localizer.LanguageChanged -= OnLanguageChanged;
        _shellChange.SystemIconChanged -= OnSystemIconChanged;
        if (_desktopWatcher is not null)
        {
            _desktopWatcher.FileCreated -= HandleExternalFileCreated;
            _desktopWatcher.FileDeleted -= HandleExternalFileDeleted;
            _desktopWatcher.FileRenamed -= HandleExternalFileRenamed;
            _desktopWatcher.Stop();
        }
        GC.SuppressFinalize(this);
    }
}
