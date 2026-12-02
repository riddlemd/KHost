using KHost.Domain.Services;

namespace KHost.UnitTests.Domain.Services;

public class SafeFileNamesTests
{
    [Theory]
    [InlineData("AC/DC: Live", "AC_DC_ Live")]
    [InlineData("a\\b*c?d\"e<f>g|h", "a_b_c_d_e_f_g_h")]
    [InlineData("tab\there", "tab_here")]
    [InlineData("  Plain name. ", "  Plain name. ")]
    public void ReplaceUnsafeCharacters_ReplacesWhatAnySystemRefuses_AndNothingElse(string text, string expected)
        => Assert.Equal(expected, SafeFileNames.ReplaceUnsafeCharacters(text, '_'));
}
