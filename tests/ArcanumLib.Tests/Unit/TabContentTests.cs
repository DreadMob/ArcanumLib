using ArcanumLib.Gui.Controls;
using Xunit;

namespace ArcanumLib.Tests.Unit;

public class TabContentTests
{
    [Theory]
    [InlineData(391.5, 312.5, 0, 392, 312)]
    [InlineData(391.5, 312.5, 0.9, 392, 312)]
    [InlineData(391.5, 312.5, 501.2, 392, -189)]
    public void Cached_Text_Stays_On_Whole_Pixels_After_Scrolling(double x, double y, double scroll, float left, float top)
        => Assert.Equal((left, top), GuiElementCustomTabContent.PixelOrigin(x, y, scroll));
}
