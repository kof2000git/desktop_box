using DesktopBox.Native;
using DesktopBox.Services;
using FluentAssertions;
using System.IO;
using System.Linq;
using System.Threading;

namespace DesktopBox.Tests;

public class ShellChangeNotifierTests
{
    [Fact]
    public void GlobalFileCreate_DoesNotRefreshSystemIcons()
    {
        ShellChangeNotifierService.ShouldRefreshSystemIcons(
                ShellNotificationScope.GlobalSystem,
                Shell32.SHCNE_CREATE)
            .Should().BeFalse();
    }

    [Fact]
    public void GlobalAssociationChange_RefreshesSystemIcons()
    {
        ShellChangeNotifierService.ShouldRefreshSystemIcons(
                ShellNotificationScope.GlobalSystem,
                Shell32.SHCNE_ASSOCCHANGED)
            .Should().BeTrue();
    }

    [Fact]
    public void RecycleBinContentChange_RefreshesSystemIcons()
    {
        ShellChangeNotifierService.ShouldRefreshSystemIcons(
                ShellNotificationScope.RecycleBin,
                Shell32.SHCNE_CREATE)
            .Should().BeTrue();
    }

    [Fact]
    public void ChangeNotifyRegister_UsesPointerToSingleEntry()
    {
        var parameter = typeof(Shell32)
            .GetMethod(nameof(Shell32.SHChangeNotifyRegister))!
            .GetParameters()
            .Last();

        parameter.ParameterType.Should().Be(typeof(Shell32.SHChangeNotifyEntry).MakeByRefType());
    }

    [Fact]
    public void Dispose_CancelsPendingNotificationDelivery()
    {
        var service = new ShellChangeNotifierService();
        var calls = 0;
        service.SystemIconChanged += (_, _) => Interlocked.Increment(ref calls);
        service.OnShellNotify(IntPtr.Zero, IntPtr.Zero);

        service.Dispose();
        Thread.Sleep(500);

        Volatile.Read(ref calls).Should().Be(0);
    }

    [Fact]
    public void DisposalContract_WaitsForTimerAndDropsShutdownDispatcherCallbacks()
    {
        var source = ReadRepositoryFile("src", "DesktopBox", "Services", "ShellChangeNotifierService.cs");

        source.Should().Contain("Dispose(waitHandle)");
        source.Should().Contain("if (_disposed) return;");
        source.Should().Contain("if (disp.HasShutdownStarted || disp.HasShutdownFinished) return;");
    }

    [Fact]
    public void IconExtractor_RecycleBinEmptyAndFull_ResolveDistinctValidResources()
    {
        var emptyRes = IconExtractorService.ResolveRecycleBinIconResource(isEmpty: true);
        var fullRes = IconExtractorService.ResolveRecycleBinIconResource(isEmpty: false);

        File.Exists(emptyRes.IconFile).Should().BeTrue();
        File.Exists(fullRes.IconFile).Should().BeTrue();
        emptyRes.Should().NotBe(fullRes, "empty and full Recycle Bin states must map to distinct icon resources");
    }

    [Fact]
    public void IconExtractor_TryParseIconLocation_HandlesEnvironmentVariablesAndQuotes()
    {
        IconExtractorService.TryParseIconLocation("\"%SystemRoot%\\System32\\imageres.dll\",-55", out var file, out var index)
            .Should().BeTrue();
        file.Should().EndWithEquivalentOf("imageres.dll");
        file.Should().NotContain("\"");
        index.Should().Be(-55);
    }

    [Fact]
    public void IconExtractor_SystemIconForceRefreshThenNormalExtract_PreservesExistingCacheFile()
    {
        var extractor = new IconExtractorService();
        const string thisPcClsid = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        const string recycleBinClsid = "::{645FF040-5081-101B-9F08-00AA002F954E}";

        var refreshedThisPc = extractor.Extract(thisPcClsid, forceRefresh: true);
        var refreshedRecycle = extractor.Extract(recycleBinClsid, forceRefresh: true);

        refreshedThisPc.Should().NotBeNullOrEmpty();
        refreshedRecycle.Should().NotBeNullOrEmpty();
        File.Exists(refreshedThisPc!).Should().BeTrue();
        File.Exists(refreshedRecycle!).Should().BeTrue();

        // 模拟右键“添加系统图标盒子”触发普通 Extract(forceRefresh: false)：
        // 绝不能删除前一个盒子正在引用的系统图标缓存文件！
        var secondThisPc = extractor.Extract(thisPcClsid, forceRefresh: false);
        var secondRecycle = extractor.Extract(recycleBinClsid, forceRefresh: false);

        File.Exists(refreshedThisPc!).Should().BeTrue("adding a second system icons box must not delete existing box's cached icon file");
        File.Exists(refreshedRecycle!).Should().BeTrue("Recycle Bin cached icon file must remain intact across boxes");
        File.Exists(secondThisPc!).Should().BeTrue();
        File.Exists(secondRecycle!).Should().BeTrue();
    }

    private static string ReadRepositoryFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = dir.Parent;
        }

        throw new FileNotFoundException(string.Join(Path.DirectorySeparatorChar, parts));
    }
}
