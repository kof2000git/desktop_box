using System.IO;
using System.Windows;
using DesktopBox.Controls;
using DesktopBox.Models;
using FluentAssertions;

namespace DesktopBox.Tests;

public class ItemDragDropTests
{
    [Fact]
    public void CanDragAsFile_AllowsExistingFilesAndFoldersOnly()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(dir.FullName, "a.txt");
            File.WriteAllText(file, "x");

            ItemDragDrop.CanDragAsFile(Item(ItemType.File, file)).Should().BeTrue();
            ItemDragDrop.CanDragAsFile(Item(ItemType.Folder, dir.FullName)).Should().BeTrue();
            ItemDragDrop.CanDragAsFile(Item(ItemType.File, Path.Combine(dir.FullName, "missing.txt"))).Should().BeFalse();
            ItemDragDrop.CanDragAsFile(Item(ItemType.Url, "https://example.com")).Should().BeFalse();
            ItemDragDrop.CanDragAsFile(Item(ItemType.SystemIcon, "::CLSID")).Should().BeFalse();
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void CreateFileDropData_UsesNativeFileDropPayload()
    {
        var item = Item(ItemType.File, @"C:\Temp\a.txt");
        var data = ItemDragDrop.CreateFileDropData(item);

        data.GetDataPresent(DataFormats.FileDrop).Should().BeTrue();
        data.GetData(DataFormats.FileDrop).Should().BeEquivalentTo(new[] { item.TargetPath });
        data.GetData(DataFormats.UnicodeText).Should().Be(item.TargetPath);
        data.GetData(ItemDragDrop.DragSourceItemFormat).Should().Be(item.Id);
    }

    [Theory]
    [InlineData(false, false, DragDropEffects.Copy, false, false, false)] // 拖到微信/QQ/浏览器发送文件(Copy)：绝不移出标签
    [InlineData(false, false, DragDropEffects.Copy, false, true, false)]  // 外部浮窗接收了 Copy 后自动关闭露出桌面：绝不移出标签
    [InlineData(false, false, DragDropEffects.Move, false, false, false)] // 拖到外部窗口接收 Move：不塞到桌面自由层
    [InlineData(false, false, DragDropEffects.None, false, false, false)] // 拖到不接收文件的外部窗口标题栏：绝不移出标签
    [InlineData(true, true, DragDropEffects.Copy, false, true, false)]    // 按 Esc 取消拖拽：不移动
    [InlineData(false, true, DragDropEffects.Copy, false, true, true)]    // 拖到桌面覆盖层 DesktopDropOverlay：移入桌面
    [InlineData(false, false, DragDropEffects.None, false, true, true)]   // 兜底直接落在原生桌面句柄且无外部接收者：移入桌面
    [InlineData(false, false, DragDropEffects.None, true, true, false)]   // 落在盒子自身矩形内：不移入桌面
    public void ShouldMoveDraggedItemToDesktop_DistinguishesExternalAppsFromDesktop(
        bool dragCancelled,
        bool overlayDroppedOnDesktop,
        DragDropEffects dragResult,
        bool droppedInsideBox,
        bool targetIsDesktopWindow,
        bool expectedMoveToDesktop)
    {
        ItemTile.ShouldMoveDraggedItemToDesktop(
                dragCancelled,
                overlayDroppedOnDesktop,
                dragResult,
                droppedInsideBox,
                targetIsDesktopWindow)
            .Should().Be(expectedMoveToDesktop);
    }

    private static BoxItem Item(ItemType type, string target) => new()
    {
        Type = type,
        TargetPath = target,
        DisplayName = Path.GetFileName(target)
    };
}
