namespace DesktopBox.Models;

/// <summary>盒子内部条目的多维排序方式。</summary>
public enum SortDimension
{
    Name,           // 按名称 (A-Z 自然排序)
    DateModified,   // 按最后修改时间 (最新优先)
    Size,           // 按文件大小 (从大到小)
    Type            // 按文件类型 (文件夹优先，随后按扩展名分类)
}

/// <summary>收纳盒在屏幕边缘的贴边停靠状态。</summary>
public enum BoxEdgeDock
{
    None,
    Left,
    Right,
    Top
}
