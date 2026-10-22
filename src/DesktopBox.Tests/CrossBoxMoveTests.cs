using System.IO;
using DesktopBox.Controls;
using DesktopBox.Models;
using DesktopBox.Services;
using DesktopBox.ViewModels;
using FluentAssertions;
using Moq;

namespace DesktopBox.Tests;

public class CrossBoxMoveTests
{
    private readonly MainViewModel _mainVm;
    private readonly Mock<IPersistenceService> _store = new();

    public CrossBoxMoveTests()
    {
        _store.Setup(s => s.Load()).Returns(new AppConfig { Settings = new AppSettings() });
        _mainVm = new MainViewModel(
            _store.Object,
            new DropParserService(),
            new Mock<IIconExtractorService>().Object,
            new Mock<IOrganizeService>().Object,
            new Mock<ICategorizerService>().Object,
            new Mock<IDesktopIconsService>().Object,
            new Mock<ILocalizerService>().Object,
            new Mock<IShellChangeNotifierService>().Object
        );
    }

    [Fact]
    public void MoveItemToBox_BetweenNormalBoxes_TransfersItemCorrectly()
    {
        var boxA = new BoxViewModel(new Box { Name = "Box A" });
        var boxB = new BoxViewModel(new Box { Name = "Box B" });
        _mainVm.Boxes.Add(boxA);
        _mainVm.Boxes.Add(boxB);

        var item = new BoxItem { DisplayName = "test.txt", TargetPath = @"C:\test.txt", BoxId = boxA.Id };
        boxA.Items.Add(item);

        boxA.Items.Should().Contain(item);
        boxB.Items.Should().BeEmpty();

        var moved = _mainVm.MoveItemToBox(item.Id, boxB, null);

        moved.Should().BeTrue();
        boxA.Items.Should().BeEmpty();
        boxB.Items.Should().ContainSingle().Which.Should().Be(item);
        item.BoxId.Should().Be(boxB.Id);
    }

    [Fact]
    public void MoveItemToBox_BetweenTabs_TransfersItemCorrectly()
    {
        var box = new BoxViewModel(new Box { Name = "Tabbed Box" });
        var tab1 = new BoxTab { Name = "Tab 1" };
        var tab2 = new BoxTab { Name = "Tab 2" };
        box.Tabs.Add(tab1);
        box.Tabs.Add(tab2);
        box.SelectedTab = tab1;
        _mainVm.Boxes.Add(box);

        var item = new BoxItem { DisplayName = "doc.pdf", TargetPath = @"C:\doc.pdf", BoxId = box.Id };
        tab1.Items.Add(item);

        var moved = _mainVm.MoveItemToBox(item.Id, box, tab2);

        moved.Should().BeTrue();
        tab1.Items.Should().BeEmpty();
        tab2.Items.Should().ContainSingle().Which.Should().Be(item);
    }

    [Fact]
    public void MoveItemToBox_DuplicateInTarget_RemovesFromSourceWithoutDuplicating()
    {
        var boxA = new BoxViewModel(new Box { Name = "Box A" });
        var boxB = new BoxViewModel(new Box { Name = "Box B" });
        _mainVm.Boxes.Add(boxA);
        _mainVm.Boxes.Add(boxB);

        var item1 = new BoxItem { DisplayName = "a.txt", TargetPath = @"C:\a.txt", BoxId = boxA.Id };
        var item2 = new BoxItem { DisplayName = "a.txt", TargetPath = @"C:\a.txt", BoxId = boxB.Id };
        boxA.Items.Add(item1);
        boxB.Items.Add(item2);

        var moved = _mainVm.MoveItemToBox(item1.Id, boxB, null);

        moved.Should().BeTrue();
        boxA.Items.Should().BeEmpty();
        boxB.Items.Should().ContainSingle().Which.Should().Be(item2);
    }

    [Fact]
    public void CreateFileDropData_WithMultipleItems_IncludesAllItemIds()
    {
        var item1 = new BoxItem { DisplayName = "1.txt", TargetPath = @"C:\1.txt" };
        var item2 = new BoxItem { DisplayName = "2.txt", TargetPath = @"C:\2.txt" };

        var data = ItemDragDrop.CreateFileDropData(item1, new[] { item1, item2 });

        data.GetData(ItemDragDrop.DragSourceItemFormat).Should().Be(item1.Id);
        var list = data.GetData(ItemDragDrop.DragSourceItemListFormat) as Guid[];
        list.Should().NotBeNull();
        list.Should().BeEquivalentTo(new[] { item1.Id, item2.Id });
    }
}
