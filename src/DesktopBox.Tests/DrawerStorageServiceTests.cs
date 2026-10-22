using System;
using System.IO;
using DesktopBox.Helpers;
using DesktopBox.Models;
using DesktopBox.Services;
using DesktopBox.ViewModels;
using FluentAssertions;
using Moq;
using Xunit;

namespace DesktopBox.Tests;

public class DrawerStorageServiceTests : IDisposable
{
    private readonly string _tempDesktop;
    private readonly string _tempBoxStorage;

    public DrawerStorageServiceTests()
    {
        _tempDesktop = Path.Combine(Path.GetTempPath(), "DesktopBox_Test_Desktop_" + Guid.NewGuid().ToString("N"));
        _tempBoxStorage = Path.Combine(Path.GetTempPath(), "DesktopBox_Test_Storage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDesktop);
        Directory.CreateDirectory(_tempBoxStorage);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDesktop)) Directory.Delete(_tempDesktop, true); } catch { }
        try { if (Directory.Exists(_tempBoxStorage)) Directory.Delete(_tempBoxStorage, true); } catch { }
    }

    [Fact]
    public void IsDesktopPath_IdentifiesUserDesktop()
    {
        var userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        var testFile = Path.Combine(userDesktop, "sample.txt");

        DrawerStorageService.IsDesktopPath(testFile).Should().BeTrue();
        DrawerStorageService.IsDesktopPath(null).Should().BeFalse();
        DrawerStorageService.IsDesktopPath("").Should().BeFalse();
        DrawerStorageService.IsDesktopPath(@"C:\Windows\System32\notepad.exe").Should().BeFalse();
    }

    [Fact]
    public void GetUniquePath_AvoidsCollisions()
    {
        var dir = Path.Combine(_tempBoxStorage, "unique_test");
        Directory.CreateDirectory(dir);

        var first = DrawerStorageService.GetUniquePath(dir, "doc.txt");
        first.Should().Be(Path.Combine(dir, "doc.txt"));

        File.WriteAllText(first, "content1");

        var second = DrawerStorageService.GetUniquePath(dir, "doc.txt");
        second.Should().Be(Path.Combine(dir, "doc (1).txt"));

        File.WriteAllText(second, "content2");

        var third = DrawerStorageService.GetUniquePath(dir, "doc.txt");
        third.Should().Be(Path.Combine(dir, "doc (2).txt"));
    }

    [Fact]
    public void Option1_NeverMovesPhysicalFilesOnDisk()
    {
        var boxId = Guid.NewGuid();
        var tempFile = Path.Combine(_tempDesktop, "myfile.txt");
        File.WriteAllText(tempFile, "hello drawer");

        // 方案1：文件始终在桌面原位，绝不物理移动
        var resultPath = DrawerStorageService.MoveFileToDrawer(tempFile, boxId);

        resultPath.Should().Be(tempFile);
        File.Exists(tempFile).Should().BeTrue("source file must stay in its original desktop location");
    }

    [Fact]
    public void MainViewModel_MoveItemToDesktop_TransfersItemFromBoxToDesktopCanvas()
    {
        var storeMock = new Mock<IPersistenceService>();
        storeMock.Setup(s => s.Load()).Returns(new AppConfig { Settings = new AppSettings() });

        var vm = new MainViewModel(
            storeMock.Object,
            new DropParserService(),
            new Mock<IIconExtractorService>().Object,
            new Mock<IOrganizeService>().Object,
            new Mock<ICategorizerService>().Object,
            new Mock<IDesktopIconsService>().Object,
            new Mock<ILocalizerService>().Object,
            new Mock<IShellChangeNotifierService>().Object
        );

        var box = new BoxViewModel(new Box { Name = "Test Box" });
        vm.Boxes.Add(box);

        var item = new BoxItem
        {
            DisplayName = "myfile",
            TargetPath = @"F:\Desktop\myfile.txt",
            BoxId = box.Id
        };
        box.Items.Add(item);

        // 拖出到桌面坐标 (200, 300)
        vm.MoveItemToDesktop(item, 200, 300);

        box.Items.Should().BeEmpty();
        vm.DesktopItems.Should().ContainSingle();
        var deskItem = vm.DesktopItems[0];
        deskItem.DisplayName.Should().Be("myfile");
        deskItem.TargetPath.Should().Be(@"F:\Desktop\myfile.txt");
        deskItem.X.Should().BeGreaterThan(0);
        deskItem.Y.Should().BeGreaterThan(0);
    }

    [Fact]
    public void MainViewModel_MoveItemToBox_TransfersItemFromDesktopCanvasToBox()
    {
        var storeMock = new Mock<IPersistenceService>();
        storeMock.Setup(s => s.Load()).Returns(new AppConfig { Settings = new AppSettings() });

        var vm = new MainViewModel(
            storeMock.Object,
            new DropParserService(),
            new Mock<IIconExtractorService>().Object,
            new Mock<IOrganizeService>().Object,
            new Mock<ICategorizerService>().Object,
            new Mock<IDesktopIconsService>().Object,
            new Mock<ILocalizerService>().Object,
            new Mock<IShellChangeNotifierService>().Object
        );

        var box = new BoxViewModel(new Box { Name = "Apps Box" });
        vm.Boxes.Add(box);

        var deskItem = new BoxItem
        {
            DisplayName = "app.exe",
            TargetPath = @"F:\Desktop\app.exe",
            X = 20,
            Y = 20
        };
        vm.DesktopItems.Add(deskItem);

        // 从桌面拖入盒子
        vm.MoveItemToBox(deskItem.Id, box, null);

        vm.DesktopItems.Should().BeEmpty();
        box.Items.Should().ContainSingle();
        box.Items[0].DisplayName.Should().Be("app.exe");
        box.Items[0].TargetPath.Should().Be(@"F:\Desktop\app.exe");
    }

    [Fact]
    public void DesktopGridHelper_SnapsToGridAndCascadesWhenOccupied()
    {
        var existing = new List<BoxItem>
        {
            new BoxItem { X = 20, Y = 20 }
        };

        // 第一个槽位被占用，自动落到同列的下一个网格槽位
        var (x, y) = DesktopGridHelper.SnapToGrid(20, 20, existing);
        x.Should().Be(20);
        y.Should().Be(20 + DesktopGridHelper.CellHeight);
    }
}
