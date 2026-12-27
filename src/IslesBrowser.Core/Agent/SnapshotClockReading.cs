namespace IslesBrowser.Core.Agent;

/// <summary>
/// 描述快照文字中的一处时间读数（如「14:59」「30 秒」「5 分钟」），用于分辨审批等待期间它是在倒数，还是换成了另一个时间。
/// </summary>
/// <param name="Seconds">读数折算成的秒数；两段式的「14:59」按「分:秒」折算。</param>
/// <param name="ResolutionSeconds">显示精度（秒）：显示到秒为 1，只显示到分钟为 60。</param>
public sealed record SnapshotClockReading(int Seconds, int ResolutionSeconds)
{
    private const double ToleranceSeconds = 3d;

    /// <summary>
    /// 判断后来的读数是否没有变化，或恰好随实际经过的时间倒数。
    /// 减少量与经过时间对不上（如预约时间由「14:00」改为「13:00」）或读数变大时，都不算倒数。
    /// </summary>
    /// <param name="later">后来采集到的同一处读数。</param>
    /// <param name="elapsed">两次采集之间实际经过的时间。</param>
    /// <returns>未变化或正常倒数时返回 <see langword="true"/>。</returns>
    public bool IsUnchangedOrCountedDownTo(SnapshotClockReading later, TimeSpan elapsed)
    {
        ArgumentNullException.ThrowIfNull(later);
        var drop = Seconds - later.Seconds;
        if (drop == 0)
        {
            return true;
        }

        var tolerance = ToleranceSeconds + Math.Max(ResolutionSeconds, later.ResolutionSeconds) - 1;
        return drop > 0 && Math.Abs(drop - elapsed.TotalSeconds) <= tolerance;
    }
}
