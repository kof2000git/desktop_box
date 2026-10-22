using System.IO;
using DesktopBox.Models;
using DesktopBox.Services;
using DesktopBox.ViewModels;
using FluentAssertions;
using Moq;

namespace DesktopBox.Tests;

public class MultiBoxOrganizeTests
{
    private readonly Mock<IPersistenceService> _store = new();
    private readonly Mock<IOrganizeService> _organize = new();
    private readonly Mock<ILocalizerService> _localizer = new();
    private readonly Mock<IDesktopIconsService> _desktopIcons = new();

    public MultiBoxOrganizeTests()
    {
        _localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => k);
    }

    private MainViewModel CreateVm(AppSettings settings, List<(string Path, string Category)> scanned)
    {
        _store.Setup(s => s.Load()).Returns(new AppConfig { Settings = settings });
        _organize.Setup(o => o.ScanAndCategorize()).Returns(scanned);

        return new MainViewModel(
            _store.Object,
            new DropParserService(),
            new Mock<IIconExtractorService>().Object,
            _organize.Object,
            new Mock<ICategorizerService>().Object,
            _desktopIcons.Object,
            _localizer.Object,
            new Mock<IShellChangeNotifierService>().Object
        );
    }

    [Fact]
    public void Organize_WhenMultiBoxEnabled_CreatesSeparateBoxesPerCategory()
    {
        var settings = new AppSettings { MultiBoxOrganize = true };
        var scanned = new List<(string Path, string Category)>
        {
            (@"C:\app.exe", "cat.apps"),
            (@"C:\doc.pdf", "cat.docs"),
            (@"C:\WorkFolder", "cat.folder")
        };

        var vm = CreateVm(settings, scanned);
        vm.OrganizeCommand.Execute(null);

        vm.Boxes.Should().Contain(b => b.Key == "box.organize.apps");
        vm.Boxes.Should().Contain(b => b.Key == "box.organize.docs");
        vm.Boxes.Should().Contain(b => b.Key == "box.organize.folders");

        var appsBox = vm.Boxes.First(b => b.Key == "box.organize.apps");
        appsBox.Items.Should().ContainSingle(i => i.TargetPath == @"C:\app.exe");

        var docsBox = vm.Boxes.First(b => b.Key == "box.organize.docs");
        docsBox.Items.Should().ContainSingle(i => i.TargetPath == @"C:\doc.pdf");

        var foldersBox = vm.Boxes.First(b => b.Key == "box.organize.folders");
        foldersBox.Items.Should().ContainSingle(i => i.TargetPath == @"C:\WorkFolder");
    }

    [Fact]
    public void Organize_WhenCalledAgain_IncrementallyAddsWithoutCreatingDuplicateBoxes()
    {
        var settings = new AppSettings { MultiBoxOrganize = true };
        var scanned1 = new List<(string Path, string Category)>
        {
            (@"C:\app1.exe", "cat.apps")
        };

        var vm = CreateVm(settings, scanned1);
        vm.OrganizeCommand.Execute(null);

        vm.Boxes.Count(b => b.Key == "box.organize.apps").Should().Be(1);

        // 第二次扫描出现新增文件
        var scanned2 = new List<(string Path, string Category)>
        {
            (@"C:\app1.exe", "cat.apps"),
            (@"C:\app2.exe", "cat.apps")
        };
        _organize.Setup(o => o.ScanAndCategorize()).Returns(scanned2);

        vm.OrganizeCommand.Execute(null);

        // 盒子不重复创建
        vm.Boxes.Count(b => b.Key == "box.organize.apps").Should().Be(1);
        var appsBox = vm.Boxes.First(b => b.Key == "box.organize.apps");
        appsBox.Items.Should().HaveCount(2);
        appsBox.Items.Should().Contain(i => i.TargetPath == @"C:\app2.exe");
    }

    [Fact]
    public void Organize_WhenMultiBoxDisabled_CreatesSingleTabbedBox()
    {
        var settings = new AppSettings { MultiBoxOrganize = false };
        var scanned = new List<(string Path, string Category)>
        {
            (@"C:\app.exe", "cat.apps"),
            (@"C:\doc.pdf", "cat.docs")
        };

        var vm = CreateVm(settings, scanned);
        vm.OrganizeCommand.Execute(null);

        vm.Boxes.Should().ContainSingle(b => b.Key == "box.organize");
        var box = vm.Boxes.First(b => b.Key == "box.organize");
        box.Tabs.Should().Contain(t => t.Key == "cat.apps");
        box.Tabs.Should().Contain(t => t.Key == "cat.docs");
    }

    [Fact]
    public void ConsolidateMultiBoxesToSingleTabbedBox_MergesMultipleBoxesIntoSingleTabbedBox()
    {
        var settings = new AppSettings { MultiBoxOrganize = false };
        var appsBox = new Box
        {
            Key = "box.organize.apps",
            Name = "Apps",
            Items = new List<BoxItem>
            {
                new BoxItem { Id = Guid.NewGuid(), TargetPath = @"C:\app.exe", DisplayName = "app" }
            }
        };
        var docsBox = new Box
        {
            Key = "box.organize.docs",
            Name = "Docs",
            Items = new List<BoxItem>
            {
                new BoxItem { Id = Guid.NewGuid(), TargetPath = @"C:\doc.txt", DisplayName = "doc" }
            }
        };
        var config = new AppConfig
        {
            Settings = settings,
            Boxes = new List<Box> { appsBox, docsBox }
        };

        _store.Setup(s => s.Load()).Returns(config);
        var vm = new MainViewModel(
            _store.Object,
            new DropParserService(),
            new Mock<IIconExtractorService>().Object,
            _organize.Object,
            new Mock<ICategorizerService>().Object,
            _desktopIcons.Object,
            _localizer.Object,
            new Mock<IShellChangeNotifierService>().Object
        );
        vm.LoadCommand.Execute(null);

        vm.Boxes.Should().ContainSingle(b => b.Key == "box.organize");
        var box = vm.Boxes[0];
        box.IsTabbed.Should().BeTrue();
        box.Tabs.Should().Contain(t => t.Key == CategorizerService.Program);
        box.Tabs.Should().Contain(t => t.Key == CategorizerService.Document);
        box.Tabs.First(t => t.Key == CategorizerService.Program).Items.Should().ContainSingle(i => i.TargetPath == @"C:\app.exe");
        box.Tabs.First(t => t.Key == CategorizerService.Document).Items.Should().ContainSingle(i => i.TargetPath == @"C:\doc.txt");
    }
}
