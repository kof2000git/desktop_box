using System;
using System.Collections.Generic;
using System.Linq;
using DesktopBox.Models;

namespace DesktopBox.Helpers;

/// <summary>
/// 桌面自由图标网格对齐辅助类。
/// 模仿 Windows 原生桌面和 360 桌面整理，按列优先自顶向下排列网格。
/// </summary>
public static class DesktopGridHelper
{
    public const double CellWidth = 80;
    public const double CellHeight = 96;
    public const double MarginX = 20;
    public const double MarginY = 20;

    /// <summary>
    /// 将自由坐标对齐到最近的桌面网格槽位。若该槽位已被占用，自动向下或向右寻找最近空槽位。
    /// </summary>
    public static (double X, double Y) SnapToGrid(double rawX, double rawY, IEnumerable<BoxItem>? existingItems = null)
    {
        int col = Math.Max(0, (int)Math.Round((rawX - MarginX) / CellWidth));
        int row = Math.Max(0, (int)Math.Round((rawY - MarginY) / CellHeight));
        double targetX = MarginX + col * CellWidth;
        double targetY = MarginY + row * CellHeight;

        if (existingItems is null) return (targetX, targetY);

        var occupied = new HashSet<(int Col, int Row)>(
            existingItems.Select(i => (
                (int)Math.Round((i.X - MarginX) / CellWidth),
                (int)Math.Round((i.Y - MarginY) / CellHeight)
            ))
        );

        if (!occupied.Contains((col, row)))
            return (targetX, targetY);

        int maxRowsPerCol = 10;
        try
        {
            if (System.Windows.SystemParameters.PrimaryScreenHeight > 0)
                maxRowsPerCol = Math.Max(5, (int)(System.Windows.SystemParameters.PrimaryScreenHeight / CellHeight) - 1);
        }
        catch { }

        for (int c = col; c < col + 40; c++)
        {
            int startR = (c == col) ? row : 0;
            for (int r = startR; r < maxRowsPerCol; r++)
            {
                if (!occupied.Contains((c, r)))
                {
                    return (MarginX + c * CellWidth, MarginY + r * CellHeight);
                }
            }
        }

        return (targetX, targetY);
    }

    /// <summary>
    /// 获取下一个空闲的网格槽位（默认从左上角首列开始向下排）。
    /// </summary>
    public static (double X, double Y) GetNextFreeSlot(IEnumerable<BoxItem> existingItems)
    {
        return SnapToGrid(MarginX, MarginY, existingItems);
    }
}
