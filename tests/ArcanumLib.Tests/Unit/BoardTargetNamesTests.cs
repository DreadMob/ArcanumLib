using System.Collections.Generic;
using ArcanumLib.Boards.Gui;
using Xunit;

namespace ArcanumLib.Tests.Unit;

public class BoardTargetNamesTests
{
    [Theory]
    [InlineData("  Stick  ", "Stick")]
    [InlineData("Letter   from\tthe  north", "Letter from the north")]
    [InlineData("<font color=\"#ff0\">Named</font> letter", "Named letter")]
    [InlineData("Fish &amp; chips", "Fish & chips")]
    [InlineData(null, "")]
    public void Normalize_StripsMarkupAndCollapsesWhitespace(string? input, string expected)
    {
        Assert.Equal(expected, BoardTargetNames.Normalize(input));
    }

    [Fact]
    public void SameName_IgnoresMarkupSpacingAndCase()
    {
        Assert.True(BoardTargetNames.SameName("<i>Named  letter</i> ", "named letter"));
        Assert.False(BoardTargetNames.SameName("Named letter", "Named letters"));
    }

    [Fact]
    public void Find_BuildsIndexOnce_AndMatchesNormalizedNames()
    {
        int builds = 0;
        var names = new BoardTargetNames(() =>
        {
            builds++;
            return new[]
            {
                new KeyValuePair<string, string>("Stick", "game:stick"),
                new KeyValuePair<string, string>("<b>Flint</b>", "game:flint"),
                new KeyValuePair<string, string>("stick", "othermod:stick")
            };
        });

        Assert.False(names.IsBuilt);
        Assert.Equal("game:stick", names.Find("  STICK "));
        Assert.Equal("game:flint", names.Find("flint"));
        Assert.Null(names.Find("rock"));
        Assert.Null(names.Find("   "));
        Assert.Equal(1, builds);
    }
}
