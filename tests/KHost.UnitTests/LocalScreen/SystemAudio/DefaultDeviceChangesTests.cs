using KHost.LocalScreen.SystemAudio;

namespace KHost.UnitTests.LocalScreen.SystemAudio;

/// <summary>Windows tells of a new default output device once per role it takes (Settings sets the
/// console and multimedia roles together), so the capture must move only once per new device.</summary>
public class DefaultDeviceChangesTests
{
    private const bool Output = true, Microphone = false;
    private const bool MediaRole = false, CallsRole = true;

    private readonly DefaultDeviceChanges _changes = new();

    [Fact]
    public void ANewDefaultOutput_IsANewDevice()
        => Assert.True(_changes.IsNew(Output, MediaRole, "usb"));

    [Fact]
    public void TheSameDeviceTakingAnotherRole_IsNotNewAgain()
    {
        _changes.IsNew(Output, MediaRole, "realtek");

        Assert.False(_changes.IsNew(Output, MediaRole, "realtek"));
        Assert.False(_changes.IsNew(Output, CallsRole, "realtek"));
    }

    [Fact]
    public void SwitchingAwayAndBack_IsNewEachTime()
    {
        Assert.True(_changes.IsNew(Output, MediaRole, "realtek"));
        Assert.True(_changes.IsNew(Output, MediaRole, "usb"));
        Assert.True(_changes.IsNew(Output, MediaRole, "realtek"));
    }

    [Fact]
    public void AMicrophoneChange_IsNotAnOutputChange()
        => Assert.False(_changes.IsNew(Microphone, MediaRole, "mic"));

    [Fact]
    public void OnlyTheCommunicationsDeviceChanging_IsNotTheDefaultOutput()
        => Assert.False(_changes.IsNew(Output, CallsRole, "headset"));

    [Fact]
    public void NoOutputLeft_ThenOneComingBack_IsNew()
    {
        _changes.IsNew(Output, MediaRole, "usb");

        Assert.True(_changes.IsNew(Output, MediaRole, null));
        Assert.True(_changes.IsNew(Output, MediaRole, "usb"));
    }
}
