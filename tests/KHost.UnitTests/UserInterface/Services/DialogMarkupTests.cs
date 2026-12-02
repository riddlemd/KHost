using KHost.UserInterface.Services;

namespace KHost.UnitTests.UserInterface.Services;

public class DialogMarkupTests
{
    [Fact]
    public void Emphasis_ATitleWithMarkup_KeepsItAsText()
        => Assert.Equal("<span class=\"kh-emphasis\">Song &lt;Live&gt; &amp; more</span>", DialogMarkup.Emphasis("Song <Live> & more"));
}
