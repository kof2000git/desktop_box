using System.IO;
using System.Windows;
using DesktopBox.Models;

namespace DesktopBox.Controls;

public static class ItemDragDrop
{
    public const string DragSourceItemFormat = "DesktopBox.ItemId";
    public const string DragSourceItemListFormat = "DesktopBox.ItemIds";
    public const string DragSourceBoxIdFormat = "DesktopBox.SourceBoxId";

    /// <summary>全局标记：当前是否有条目正在执行拖拽操作（防止贴边抽屉在拖动中途自动折叠）。</summary>
    public static bool IsDragging { get; set; }

    public static bool CanDragAsFile(BoxItem item) =>
        item.Type is not ItemType.Url and not ItemType.SystemIcon
        && !item.TargetPath.StartsWith("::", StringComparison.Ordinal)
        && (File.Exists(item.TargetPath) || Directory.Exists(item.TargetPath));

    public static DataObject CreateFileDropData(BoxItem item, IEnumerable<BoxItem>? additionalSelectedItems = null)
    {
        var data = new DataObject();
        var allItems = new List<BoxItem> { item };
        var seenIds = new HashSet<Guid> { item.Id };
        if (additionalSelectedItems is not null)
        {
            foreach (var extra in additionalSelectedItems)
            {
                if (seenIds.Add(extra.Id))
                    allItems.Add(extra);
            }
        }

        var validPaths = allItems
            .Select(i => i.TargetPath)
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        data.SetData(DataFormats.FileDrop, validPaths.Length > 0 ? validPaths : new[] { item.TargetPath });
        data.SetData(DataFormats.Text, item.TargetPath);
        data.SetData(DataFormats.UnicodeText, item.TargetPath);
        data.SetData(DragSourceItemFormat, item.Id);
        data.SetData(DragSourceBoxIdFormat, item.BoxId);
        data.SetData(DragSourceItemListFormat, allItems.Select(i => i.Id).ToArray());
        return data;
    }
}

