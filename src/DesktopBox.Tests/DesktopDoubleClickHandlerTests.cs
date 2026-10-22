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
}
