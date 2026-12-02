using DesktopBox.Controls;
using FluentAssertions;

namespace DesktopBox.Tests;

public class DesktopDoubleClickHandlerTests
{
    [Fact]
    public void DesktopDoubleClickHandler_InstantiatesAndDisposesSafely()
    {
        var action = () =>
        {
            using var handler = new DesktopDoubleClickHandler();
            handler.Disable();
            handler.Enable();
        };

        action.Should().NotThrow();
    }

    [Theory]
    [InlineData("SysListView32", true)]
    [InlineData("SHELLDLL_DefView", true)]
    [InlineData("WorkerW", true)]
    [InlineData("Progman", true)]
    [InlineData("Notepad", false)]
    [InlineData(null, false)]
    public void IsDesktopBackgroundClass_IdentifiesDesktopClassesOnly(string? className, bool expected)
    {
        DesktopDoubleClickHandler.IsDesktopBackgroundClass(className).Should().Be(expected);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(12, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(null, false)]
    public void ShouldTreatAccessibleHitAsIcon_ReturnsTrueOnlyForPositiveChildIds(object? childId, bool expected)
    {
        DesktopDoubleClickHandler.ShouldTreatAccessibleHitAsIcon(childId).Should().Be(expected);
    }
}
