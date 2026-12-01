namespace DesktopBox.Models;

public class AppSettings
{
    public bool AutoStart { get; set; }
    public bool FollowSystemTheme { get; set; } = true;
    public string Theme { get; set; } = "Dark";
    /// <summary>界面语言:"auto"(跟随系统)/ "zh-CN" / "en-US"。默认跟随系统。</summary>
    public string Language { get; set; } = "auto";
    /// <summary>全局视图模式(所有盒子/标签共享)。默认大图标。</summary>
    public ViewMode GlobalViewMode { get; set; } = ViewMode.Large;

    /// <summary>一键整理风格：true 为多独立盒子，false 为单盒子多标签模式（360桌面经典）。默认 false。</summary>
    public bool MultiBoxOrganize { get; set; } = false;

    /// <summary>双击桌面空白处隐藏/显示所有盒子。默认 true。</summary>
    public bool DoubleClickDesktopToggle { get; set; } = true;

    /// <summary>新下载/新建文件是否自动分类收纳入抽屉对应标签。默认 true。</summary>
    public bool AutoRouteNewFiles { get; set; } = true;

    /// <summary>外部删除或重命名桌面文件时是否实时同步抽屉条目。默认 true。</summary>
    public bool RealtimeSyncDesktop { get; set; } = true;

    /// <summary>盒子贴近屏幕边缘时是否自动隐藏（也可在单个盒子标题栏图钉/右键菜单单独开关）。默认 true。</summary>
    public bool AutoHideAtEdge { get; set; } = true;
}
