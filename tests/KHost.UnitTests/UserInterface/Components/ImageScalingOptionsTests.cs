using Bunit;
using KHost.UserInterface.Components;

namespace KHost.UnitTests.UserInterface.Components;

public class ImageScalingOptionsTests : BunitContext
{
    [Fact]
    public void Default_RendersTheFourScalingOptionsAndNoBlank()
    {
        var cut = Render<ImageScalingOptions>();

        var options = cut.FindAll("option");

        Assert.Equal(4, options.Count);
        Assert.DoesNotContain(options, o => o.GetAttribute("value") == "");
    }
}
