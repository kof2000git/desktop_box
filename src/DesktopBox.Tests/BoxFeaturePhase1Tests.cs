using System;
using System.IO;
using System.Linq;
using DesktopBox.Models;
using DesktopBox.Services;
using DesktopBox.ViewModels;
using FluentAssertions;
using Moq;
using Xunit;

namespace DesktopBox.Tests;

public class BoxFeaturePhase1Tests
{
    [Fact]
    public void ToggleCollapse_WhenCollapsed_SetsHeightToCollapsedDipHeightAndRemembersRestoreHeight()
    {
        var box = new Box
        {
            Name = "测试盒子",
            Height = 280,
            IsCollapsed = false
        };
        var vm = new BoxViewModel(box);

        vm.Height.Should().Be(280);
        vm.IsCollapsed.Should().BeFalse();

        // 执行折叠
        vm.ToggleCollapse();

        vm.IsCollapsed.Should().BeTrue();
        vm.Height.Should().Be(BoxViewModel.CollapsedDipHeight);
        vm.RestoreHeight.Should().Be(280);

        // 再次执行展开
        vm.ToggleCollapse();

        vm.IsCollapsed.Should().BeFalse();
        vm.Height.Should().Be(280);
    }

    [Theory]
    [InlineData(1.0, 46)]
    [InlineData(1.25, 58)]
    [InlineData(1.5, 69)]
    [InlineData(2.0, 92)]
    public void ToggleCollapse_ScalesHeightByDpi_AndRestoresOriginalHeight(double dpiScaleY, double expectedPx)
    {
        var vm = new BoxViewModel(new Box { Name = "高分屏折叠测试", Height = 320 });

        vm.ToggleCollapse(dpiScaleY);

        vm.IsCollapsed.Should().BeTrue();
        vm.Height.Should().Be(expectedPx);
        vm.RestoreHeight.Should().Be(320);

        vm.ToggleCollapse(dpiScaleY);

        vm.IsCollapsed.Should().BeFalse();
        vm.Height.Should().Be(320);
    }

    [Fact]
    public void SettingsViewModel_TogglingAutoHideAtEdge_UpdatesConfigAndLiveBoxes()
    {
        var cfg = new AppConfig();
        cfg.Boxes.Add(new Box { Name = "Box1", AutoHideAtEdge = true });
        cfg.Boxes.Add(new Box { Name = "Box2", AutoHideAtEdge = true });

        var store = new Mock<IPersistenceService>();
        store.Setup(s => s.Load()).Returns(cfg);

        var parser = new Mock<IDropParserService>();
        var icon = new Mock<IIconExtractorService>();
        var organize = new Mock<IOrganizeService>();
        organize.Setup(o => o.ScanAndCategorize()).Returns(new System.Collections.Generic.List<(string Path, string Category)>());
        var categorizer = new Mock<ICategorizerService>();
        var desktopIcons = new Mock<IDesktopIconsService>();
        var localizer = new Mock<ILocalizerService>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string k) => k);
        var shellChange = new Mock<IShellChangeNotifierService>();
        var startup = new Mock<IStartupService>();
        var theme = new Mock<IThemeService>();

        using var mainVm = new MainViewModel(
            store.Object, parser.Object, icon.Object, organize.Object,
            categorizer.Object, desktopIcons.Object, localizer.Object, shellChange.Object);
        mainVm.LoadCommand.Execute(null);

        var settingsVm = new SettingsViewModel(startup.Object, theme.Object, store.Object, localizer.Object, mainVm);
        settingsVm.AutoHideAtEdge.Should().BeTrue();

        // 全局切换为“贴边不隐藏”
        settingsVm.AutoHideAtEdge = false;

        cfg.Settings.AutoHideAtEdge.Should().BeFalse();
        mainVm.Boxes.Should().OnlyContain(b => !b.AutoHideAtEdge);
        store.Verify(s => s.Save(cfg), Times.Once);

        // 单个盒子仍可独立切换为“贴边自动隐藏”
        mainVm.Boxes[0].AutoHideAtEdge = true;
        mainVm.Boxes[0].AutoHideAtEdge.Should().BeTrue();
        mainVm.Boxes[1].AutoHideAtEdge.Should().BeFalse();
    }

    [Fact]
    public void ToModel_WhenCollapsed_PersistsRestoreHeight()
    {
        var box = new Box
        {
            Name = "折叠保存测试",
            Height = 320,
            IsCollapsed = false
        };
        var vm = new BoxViewModel(box);
        vm.ToggleCollapse();

        var model = vm.ToModel();
        model.IsCollapsed.Should().BeTrue();
        model.RestoreHeight.Should().Be(320);
        model.Height.Should().Be(320); // 保存为展开高度，确保下次加载不会丢失原始高度
    }

    [Fact]
    public void ToModel_WhenHiddenAtRightEdge_PreservesOpenCoordinate()
    {
        var box = new Box
        {
            Name = "贴边测试",
            X = 1600,
            Width = 320,
            Height = 400
        };
        var vm = new BoxViewModel(box)
        {
            EdgeDock = BoxEdgeDock.Right,
            DockedScreenEdge = 1920,
            IsDockedHidden = true,
            X = 1914 // 隐藏位置 (1920 - 6)
        };

        var model = vm.ToModel();
        // 应该保存展开时的 X 坐标 (1920 - 320 = 1600)，而不是屏幕外的 1914
        model.X.Should().Be(1600);
    }

    [Fact]
    public void SortItems_ByName_SortsDisplayItemsAlphabetically()
    {
        var box = new Box { Name = "排序测试" };
        var vm = new BoxViewModel(box);
        vm.Items.Add(new BoxItem { DisplayName = "Zebra.txt" });
        vm.Items.Add(new BoxItem { DisplayName = "Apple.docx" });
        vm.Items.Add(new BoxItem { DisplayName = "Banana.xlsx" });

        vm.SortItems(SortDimension.Name);

        vm.DisplayItems.Select(i => i.DisplayName)
            .Should().ContainInOrder("Apple.docx", "Banana.xlsx", "Zebra.txt");
        vm.DisplayItems[0].Order.Should().Be(0);
        vm.DisplayItems[1].Order.Should().Be(1);
        vm.DisplayItems[2].Order.Should().Be(2);
    }

    [Fact]
    public void SortItems_ByType_PutsFoldersFirstThenByExtension()
    {
        var box = new Box { Name = "类型排序测试" };
        var vm = new BoxViewModel(box);
        vm.Items.Add(new BoxItem { DisplayName = "document.docx", TargetPath = "C:\\test\\document.docx", Type = ItemType.File });
        vm.Items.Add(new BoxItem { DisplayName = "MyFolder", TargetPath = "C:\\test\\MyFolder", Type = ItemType.Folder });
        vm.Items.Add(new BoxItem { DisplayName = "archive.zip", TargetPath = "C:\\test\\archive.zip", Type = ItemType.File });

        vm.SortItems(SortDimension.Type);

        vm.DisplayItems[0].Type.Should().Be(ItemType.Folder);
        vm.DisplayItems[0].DisplayName.Should().Be("MyFolder");
        // docx comes before zip
        vm.DisplayItems[1].DisplayName.Should().Be("document.docx");
        vm.DisplayItems[2].DisplayName.Should().Be("archive.zip");
    }

    [Fact]
    public void SortItems_InTabbedMode_SortsCurrentlySelectedTab()
    {
        var box = new Box { Name = "多标签排序测试" };
        var tab1 = new BoxTab { Name = "Tab 1" };
        tab1.Items.Add(new BoxItem { DisplayName = "Charlie.pdf" });
        tab1.Items.Add(new BoxItem { DisplayName = "Alpha.pdf" });
        box.Tabs.Add(tab1);

        var tab2 = new BoxTab { Name = "Tab 2" };
        tab2.Items.Add(new BoxItem { DisplayName = "Delta.pdf" });
        box.Tabs.Add(tab2);

        var vm = new BoxViewModel(box);
        vm.SelectedTab = vm.Tabs[0];

        vm.SortItems(SortDimension.Name);

        vm.SelectedTab.Items[0].DisplayName.Should().Be("Alpha.pdf");
        vm.SelectedTab.Items[1].DisplayName.Should().Be("Charlie.pdf");
        // Tab 2 remains unchanged
        vm.Tabs[1].Items[0].DisplayName.Should().Be("Delta.pdf");
    }
}
