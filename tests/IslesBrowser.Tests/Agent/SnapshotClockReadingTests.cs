using IslesBrowser.Core.Agent;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// 验证审批等待期间的时间变化只有在正常倒数时才会被忽略。
/// </summary>
public sealed class SnapshotClockReadingTests
{
    /// <summary>
    /// 验证减少量与实际经过时间相符才算倒数；预约改期、时间变大都不算。
    /// </summary>
    /// <param name="before">批准时的读数（秒）。</param>
    /// <param name="after">重新观测到的读数（秒）。</param>
    /// <param name="resolution">显示精度（秒）。</param>
    /// <param name="elapsedSeconds">实际经过的秒数。</param>
    /// <param name="expected">是否视为未变化或正常倒数。</param>
    [Theory]
    [InlineData(899, 879, 1, 20, true)]
    [InlineData(840, 840, 1, 600, true)]
    [InlineData(840, 780, 1, 8, false)]
    [InlineData(840, 900, 1, 60, false)]
    [InlineData(300, 240, 60, 10, true)]
    [InlineData(1800, 900, 60, 10, false)]
    [InlineData(180, 240, 60, 60, false)]
    public void IsUnchangedOrCountedDownTo_AcceptsOnlyRealCountdown(int before, int after, int resolution, int elapsedSeconds, bool expected)
    {
        var reading = new SnapshotClockReading(before, resolution);

        Assert.Equal(expected, reading.IsUnchangedOrCountedDownTo(new SnapshotClockReading(after, resolution), TimeSpan.FromSeconds(elapsedSeconds)));
    }
}
