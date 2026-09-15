using PDM10.App.Services;
using Xunit;

namespace PDM10.App.Tests;

public class HardwareReconciliationTests
{
    [Theory]
    [InlineData(0, 0, 0, true)]     // Heating/0/0 - 정상
    [InlineData(1, 0, 0, false)]    // Operating Type만 틀림(Cooling)
    [InlineData(0, 5, 0, false)]    // Stop MV만 틀림
    [InlineData(0, 0, 50, false)]   // Manual Reset만 틀림
    public void SafeConfigOk_ChecksAllThreeFields(int opType, int stopMv, int manualReset, bool expected)
    {
        Assert.Equal(expected, HardwareCommunicationServiceTestHooks.SafeConfigOk((opType, stopMv, manualReset)));
    }

    [Fact]
    public void SafeConfigOk_NullIsNotOk()
    {
        Assert.False(HardwareCommunicationServiceTestHooks.SafeConfigOk(null));
    }

    [Fact]
    public void ShouldRaiseAlarm_FalseBeforeThreshold()
    {
        var since = new DateTime(2026, 1, 1, 0, 0, 0);
        var now = since.AddSeconds(29);
        Assert.False(HardwareCommunicationServiceTestHooks.ShouldRaiseAlarm(since, now, alarmRaised: false, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void ShouldRaiseAlarm_TrueAfterThreshold()
    {
        var since = new DateTime(2026, 1, 1, 0, 0, 0);
        var now = since.AddSeconds(31);
        Assert.True(HardwareCommunicationServiceTestHooks.ShouldRaiseAlarm(since, now, alarmRaised: false, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void ShouldRaiseAlarm_FalseIfAlreadyRaised()
    {
        var since = new DateTime(2026, 1, 1, 0, 0, 0);
        var now = since.AddSeconds(60);
        Assert.False(HardwareCommunicationServiceTestHooks.ShouldRaiseAlarm(since, now, alarmRaised: true, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void ShouldRaiseAlarm_FalseIfSinceIsNull()
    {
        Assert.False(HardwareCommunicationServiceTestHooks.ShouldRaiseAlarm(null, DateTime.Now, alarmRaised: false, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task WaitUntilAppliedAsync_ReturnsOnceConditionBecomesTrue()
    {
        int calls = 0;
        bool IsApplied() => ++calls >= 3;
        await HardwareCommunicationService.Instance.WaitUntilAppliedAsync(IsApplied, CancellationToken.None);
        Assert.True(calls >= 3);
    }

    [Fact]
    public async Task WaitUntilAppliedAsync_ThrowsWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => HardwareCommunicationService.Instance.WaitUntilAppliedAsync(() => false, cts.Token));
    }
}

internal static class HardwareCommunicationServiceTestHooks
{
    public static bool SafeConfigOk((int OperatingType, int StopMv, int ManualReset)? c) =>
        PDM10.App.Services.HardwareCommunicationService.SafeConfigOk(c);

    public static bool ShouldRaiseAlarm(DateTime? since, DateTime now, bool alarmRaised, TimeSpan threshold) =>
        PDM10.App.Services.HardwareCommunicationService.ShouldRaiseAlarm(since, now, alarmRaised, threshold);
}
