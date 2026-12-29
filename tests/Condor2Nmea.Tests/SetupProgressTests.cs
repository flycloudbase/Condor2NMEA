using Condor2Nmea.Core.Setup;

namespace Condor2Nmea.Tests;

public class SetupProgressTests
{
    [Fact]
    public void AssistantStartsAtTheFirstOpenStep()
    {
        Assert.Equal(1, new SetupProgress(false, false, false, false, false).FirstOpenStep());
        Assert.Equal(3, new SetupProgress(true, true, false, false, false).FirstOpenStep());
        Assert.Equal(5, new SetupProgress(true, true, true, true, true).FirstOpenStep());
    }

    [Fact]
    public void NextSkipsStepsThatAreAlreadyDone()
    {
        var p = new SetupProgress(true, false, true, false, false);
        Assert.Equal(2, p.NextStep(1));
        Assert.Equal(4, p.NextStep(2));
        Assert.Equal(5, new SetupProgress(true, true, true, true, true).NextStep(4));
        Assert.Equal(5, p.NextStep(5));
    }

    [Fact]
    public void SetupIsCompleteWithoutCondorRunning() =>
        Assert.True(SetupProgress.IsComplete(true, true, true, deviceEverConnected: true));

    [Fact]
    public void SetupIsNotCompleteBeforeTheFirstConnection() =>
        Assert.False(SetupProgress.IsComplete(true, true, true, deviceEverConnected: false));

    [Fact]
    public void XPlaneSkipsDriverPortAndCondorOutputs()
    {
        Assert.Equal(SetupProgress.FirstXPlaneStep, SetupProgress.ForXPlane(false, false).FirstOpenStep());
        Assert.Equal(5, SetupProgress.ForXPlane(true, false).FirstOpenStep());
    }

    [Theory]
    [InlineData(45, "seit 45 s")]
    [InlineData(200, "seit 3 min")]
    [InlineData(7300, "seit 2 h")]
    public void WaitingTimesAreShort(int seconds, string text) =>
        Assert.Equal(text, StatusTexts.Since(TimeSpan.FromSeconds(seconds)));
}
