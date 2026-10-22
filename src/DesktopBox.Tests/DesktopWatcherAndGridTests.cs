using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DesktopBox.Helpers;
using DesktopBox.Models;
using DesktopBox.Services;
using DesktopBox.ViewModels;
using FluentAssertions;
using Moq;
using Xunit;

namespace DesktopBox.Tests;

public class DesktopWatcherAndGridTests : IDisposable
{
    private readonly Mock<IPersistenceService> _store = new();
    private readonly Mock<IOrganizeService> _organize = new();
    private readonly Mock<ILocalizerService> _localizer = new();
    private readonly Mock<IDesktopIconsService> _desktopIcons = new();
    private readonly Mock<ICategorizerService> _categorizer = new();
    private readonly List<string> _tempFiles = new();

    public DesktopWatcherAndGridTests()
    {
        _localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => k);
    }

    private string CreateTempFile(string ext = ".docx")
    {
        var path = Path.Combine(Path.GetTempPath(), $"dwatcher_test_{Guid.NewGuid():N}{ext}");
        File.WriteAllText(path, "test content");
        _tempFiles.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var f in _tempFiles)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
    }

    private MainViewModel CreateVm(AppSettings settings)
    {
        var config = new AppConfig { Settings = settings };
        _store.Setup(s => s.Load()).Returns(config);

        return new MainViewModel(
            _store.Object,
            new DropParserService(),
            new Mock<IIconExtractorService>().Object,
            _organize.Object,
            _categorizer.Object,
            _desktopIcons.Object,
            _localizer.Object,
            new Mock<IShellChangeNotifierService>().Object
        );
    }

    [Fact]
    public void HandleExternalFileCreated_WhenAutoRouteEnabled_SingleBox_RoutesToMatchingTab()
    {
        var settings = new AppSettings { AutoRouteNewFiles = true, MultiBoxOrganize = false };
        var vm = CreateVm(settings);

        var organizeBox = new BoxViewModel(new Box { Key = "box.organize", Name = "桌面整理" });
        organizeBox.Tabs.Add(new BoxTab { Key = "cat.docs", Name = "文档资料" });
        vm.Boxes.Add(organizeBox);

        var filePath = CreateTempFile(".docx");
        _categorizer.Setup(c => c.Categorize(filePath)).Returns(CategorizerService.Document);

        vm.HandleExternalFileCreated(filePath);

        var docTab = organizeBox.Tabs.First(t => t.Key == "cat.docs");
        docTab.Items.Should().ContainSingle(i => i.TargetPath == filePath);
        vm.DesktopItems.Should().NotContain(i => i.TargetPath == filePath);
    }

    [Fact]
    public void HandleExternalFileCreated_WhenAutoRouteEnabled_MultiBox_RoutesToCategoryBox()
    {
        var settings = new AppSettings { AutoRouteNewFiles = true, MultiBoxOrganize = true };
        var vm = CreateVm(settings);

        var appsBox = new BoxViewModel(new Box { Key = "box.organize.apps", Name = "常用软件" });
        vm.Boxes.Add(appsBox);

        var filePath = CreateTempFile(".exe");
        _categorizer.Setup(c => c.Categorize(filePath)).Returns(CategorizerService.Program);

        vm.HandleExternalFileCreated(filePath);

        appsBox.Items.Should().ContainSingle(i => i.TargetPath == filePath);
        vm.DesktopItems.Should().NotContain(i => i.TargetPath == filePath);
    }

    [Fact]
    public void HandleExternalFileCreated_WhenAutoRouteDisabled_AddsToDesktopItems()
    {
        var settings = new AppSettings { AutoRouteNewFiles = false };
        var vm = CreateVm(settings);

        var filePath = CreateTempFile(".txt");
        vm.HandleExternalFileCreated(filePath);

        vm.DesktopItems.Should().ContainSingle(i => i.TargetPath == filePath);
        var item = vm.DesktopItems.First(i => i.TargetPath == filePath);
        item.X.Should().BeGreaterOrEqualTo(DesktopGridHelper.MarginX);
        item.Y.Should().BeGreaterOrEqualTo(DesktopGridHelper.MarginY);
    }

    [Fact]
    public void HandleExternalFileDeleted_WhenRealtimeSyncEnabled_RemovesFromDesktopAndBoxes()
    {
        var settings = new AppSettings { RealtimeSyncDesktop = true };
        var vm = CreateVm(settings);

        var pathA = @"C:\Desktop\fileA.txt";
        var pathB = @"C:\Desktop\fileB.docx";

        vm.DesktopItems.Add(new BoxItem { TargetPath = pathA, DisplayName = "fileA" });

        var box = new BoxViewModel(new Box { Key = "box.organize" });
        var tab = new BoxTab { Key = "cat.docs" };
        tab.Items.Add(new BoxItem { TargetPath = pathB, DisplayName = "fileB" });
        box.Tabs.Add(tab);
        vm.Boxes.Add(box);

        vm.HandleExternalFileDeleted(pathA);
        vm.HandleExternalFileDeleted(pathB);

        vm.DesktopItems.Should().BeEmpty();
        tab.Items.Should().BeEmpty();
    }

    [Fact]
    public void HandleExternalFileDeleted_WhenRealtimeSyncDisabled_KeepsItems()
    {
        var settings = new AppSettings { RealtimeSyncDesktop = false };
        var vm = CreateVm(settings);

        var pathA = @"C:\Desktop\fileA.txt";
        vm.DesktopItems.Add(new BoxItem { TargetPath = pathA, DisplayName = "fileA" });

        vm.HandleExternalFileDeleted(pathA);

        vm.DesktopItems.Should().ContainSingle(i => i.TargetPath == pathA);
    }

    [Fact]
    public void HandleExternalFileRenamed_WhenRealtimeSyncEnabled_UpdatesTargetPathAndDisplayName()
    {
        var settings = new AppSettings { RealtimeSyncDesktop = true };
        var vm = CreateVm(settings);

        var oldPath = @"C:\Desktop\old_name.docx";
        var newPath = @"C:\Desktop\new_name.docx";

        var item = new BoxItem { TargetPath = oldPath, DisplayName = "old_name.docx" };
        vm.DesktopItems.Add(item);

        vm.HandleExternalFileRenamed(oldPath, newPath);

        item.TargetPath.Should().Be(newPath);
        item.DisplayName.Should().Be("new_name.docx");
    }

    [Fact]
    public void AlignDesktopItemsToGrid_SnapsItemsToNonCollidingGridCells()
    {
        var settings = new AppSettings();
        var vm = CreateVm(settings);

        // Place 3 items with irregular overlapping / off-grid coordinates
        var item1 = new BoxItem { TargetPath = @"C:\1.txt", X = 83, Y = 101 };
        var item2 = new BoxItem { TargetPath = @"C:\2.txt", X = 84, Y = 102 }; // collides with item1's cell
        var item3 = new BoxItem { TargetPath = @"C:\3.txt", X = 250, Y = 320 };

        vm.DesktopItems.Add(item1);
        vm.DesktopItems.Add(item2);
        vm.DesktopItems.Add(item3);

        vm.AlignDesktopItemsToGrid();

        // Coordinates should all be exact multiples of cell width / height + margin
        foreach (var item in vm.DesktopItems)
        {
            var col = Math.Round((item.X - DesktopGridHelper.MarginX) / DesktopGridHelper.CellWidth);
            var row = Math.Round((item.Y - DesktopGridHelper.MarginY) / DesktopGridHelper.CellHeight);

            item.X.Should().Be(DesktopGridHelper.MarginX + col * DesktopGridHelper.CellWidth);
            item.Y.Should().Be(DesktopGridHelper.MarginY + row * DesktopGridHelper.CellHeight);
        }

        // None of the items should share identical coordinates
        var positions = vm.DesktopItems.Select(i => (i.X, i.Y)).ToList();
        positions.Distinct().Should().HaveCount(3);
    }

    [Fact]
    public void SettingsViewModel_TogglingAutoRouteAndRealtimeSync_SavesConfig()
    {
        _store.Setup(s => s.Load()).Returns(() => new AppConfig
        {
            Settings = new AppSettings
            {
                AutoRouteNewFiles = true,
                RealtimeSyncDesktop = true
            }
        });

        var vm = new SettingsViewModel(
            new Mock<IStartupService>().Object,
            new Mock<IThemeService>().Object,
            _store.Object,
            _localizer.Object
        );

        vm.AutoRouteNewFiles.Should().BeTrue();
        vm.RealtimeSyncDesktop.Should().BeTrue();

        vm.AutoRouteNewFiles = false;
        _store.Verify(s => s.Save(It.Is<AppConfig>(c => !c.Settings.AutoRouteNewFiles)), Times.Once);

        vm.RealtimeSyncDesktop = false;
        _store.Verify(s => s.Save(It.Is<AppConfig>(c => !c.Settings.RealtimeSyncDesktop)), Times.Once);
    }
}
