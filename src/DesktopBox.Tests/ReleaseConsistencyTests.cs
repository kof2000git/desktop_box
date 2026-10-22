using FluentAssertions;
using System.IO;
using System.Linq;

namespace DesktopBox.Tests;

public class ReleaseConsistencyTests
{
    [Fact]
    public void InstallerVersion_ComesFromPublishedExecutable()
    {
        var installerPath = FindRepositoryFile("DesktopBox.iss");
        var source = File.ReadAllText(installerPath);

        source.Should().Contain("GetFileVersion");
        source.Should().Contain("{#MyAppVersion}");
        source.Should().NotContain("AppVersion=1.7.0");
        source.Should().NotContain("AppVerName=DesktopBox 1.7.0");
        source.Should().Contain("publish\\DesktopBox.ShellMenu.exe");
        source.Should().Contain("[InstallDelete]");
        source.Should().Contain("Name: \"{app}\\DesktopBox.ShellMenu.dll\"");
    }

    [Fact]
    public void ReleaseScript_PackagesShellMenuHelperExecutable()
    {
        var source = ReadRepositoryFile("release.ps1");

        source.Should().Contain("publish/DesktopBox.ShellMenu.exe");
        source.Should().NotContain("publish/DesktopBox.ShellMenu.dll");
    }

    [Fact]
    public void ContinuousIntegration_BuildsPortableAndInstallerArtifacts()
    {
        var source = ReadRepositoryFile(".github", "workflows", "build.yml");

        source.Should().Contain("publish/DesktopBox.ShellMenu.exe");
        source.Should().Contain("DesktopBox.iss");
        source.Should().Contain("release/DesktopBoxSetup.exe");
        source.Should().NotContain("publish/DesktopBox.ShellMenu.dll");
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("使用说明.md")]
    public void Documentation_DescribesCurrentShellAndDesktopBehavior(string fileName)
    {
        var source = ReadRepositoryFile(fileName);

        source.Should().Contain("DesktopBox.ShellMenu.exe");
        source.Should().NotContain("DesktopBox.ShellMenu.dll");
        source.Should().Contain("失效引用会保留");
        source.Should().Contain("多显示器");
        source.Should().NotContain("仅主显示器");
    }

    [Fact]
    public void Localization_AllDynamicResourceAndKeys_ExistInBothDictionaries()
    {
        var zhPath = FindRepositoryFile("src", "DesktopBox", "Resources", "Strings.zh-CN.xaml");
        var enPath = FindRepositoryFile("src", "DesktopBox", "Resources", "Strings.en-US.xaml");

        var zhText = File.ReadAllText(zhPath);
        var enText = File.ReadAllText(enPath);

        var zhKeys = System.Text.RegularExpressions.Regex.Matches(zhText, @"x:Key=""([^""]+)""")
            .Select(m => m.Groups[1].Value).ToHashSet();
        var enKeys = System.Text.RegularExpressions.Regex.Matches(enText, @"x:Key=""([^""]+)""")
            .Select(m => m.Groups[1].Value).ToHashSet();

        var srcDir = Path.GetDirectoryName(Path.GetDirectoryName(zhPath))!;
        var usedKeys = new HashSet<string>();

        foreach (var file in Directory.EnumerateFiles(srcDir, "*.*", SearchOption.AllDirectories))
        {
            if (file.Contains("bin") || file.Contains("obj")) continue;
            if (!file.EndsWith(".xaml") && !file.EndsWith(".cs")) continue;

            var content = File.ReadAllText(file);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(content, @"DynamicResource\s+([a-zA-Z0-9_\.\-]+)"))
            {
                usedKeys.Add(m.Groups[1].Value);
            }
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(content, @"localizer\[""([^""]+)""\]"))
            {
                usedKeys.Add(m.Groups[1].Value);
            }
        }

        var missingInZh = usedKeys.Where(k => !zhKeys.Contains(k)).ToList();
        var missingInEn = usedKeys.Where(k => !enKeys.Contains(k)).ToList();

        missingInZh.Should().BeEmpty("all referenced localization keys must exist in Strings.zh-CN.xaml");
        missingInEn.Should().BeEmpty("all referenced localization keys must exist in Strings.en-US.xaml");
    }

    private static string ReadRepositoryFile(params string[] parts) =>
        File.ReadAllText(FindRepositoryFile(parts));

    private static string FindRepositoryFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }

        throw new FileNotFoundException(string.Join(Path.DirectorySeparatorChar, parts));
    }
}
