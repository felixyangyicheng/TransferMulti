using System.Diagnostics;

namespace TransferMulti.wasm.Services;

/// <summary>
/// WASM 内存监控服务 - 实时追踪内存使用率、GC 频率和性能瓶颈。
/// 使用 System.Threading.Timer 轮询 GC 统计（net11 无 GC.GetGeneration*Count API）。
/// </summary>
public sealed class MemoryMonitorService
{
    private readonly System.Threading.Timer _gcTimer;

    public event Action? OnMemoryThresholdExceeded;
    public event Action<string>? OnGcFired;

    public MemoryMonitorService()
    {
        _gcTimer = new System.Threading.Timer(Callback, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Start()
    {
        _gcTimer.Change(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(50));
    }

    private void Callback(object? state)
    {
        // 检测内存泄漏迹象：Gen2 堆持续增长且 Gen2 回收次数偏高
        var info = GC.GetGCMemoryInfo();
        var gen2Size = info.GenerationInfo.Length > 2 ? info.GenerationInfo[2].SizeAfterBytes : 0L;
        var gen1Size = info.GenerationInfo.Length > 1 ? info.GenerationInfo[1].SizeAfterBytes : 0L;
        var gen0Size = info.GenerationInfo.Length > 0 ? info.GenerationInfo[0].SizeAfterBytes : 0L;
        var gen2Collections = GC.CollectionCount(2);

        if (gen2Size > 5_000_000 || gen2Collections > 3)
        {
            OnMemoryThresholdExceeded?.Invoke();
        }

        // 输出 GC 统计（每 10 次 Gen2 回收一次）
        if (gen2Collections > 0 && gen2Collections % 10 == 0)
        {
            var elapsed = _start.Elapsed.TotalSeconds;
            OnGcFired?.Invoke($"GC: {gen2Collections}, G2={gen2Size:N0}, G1={gen1Size:N0}, G0={gen0Size:N0} (t={elapsed:F1}s)\n");
        }
    }

    private readonly Stopwatch _start = Stopwatch.StartNew();

    public void Stop()
    {
        _gcTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }
}
