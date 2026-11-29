namespace Dongnipp.CLI;

/// <summary>
/// 串行限速器：请求间隔 + 随机抖动，失败按指数退避；同时统计成功/失败/重试次数。
/// </summary>
internal static class FetchPacer
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _last = DateTime.MinValue;
    private static readonly Random Rng = new();

    public static int IntervalMs { get; set; } = 900;
    public static int Retries { get; set; } = 5;
    public static int MaxBackoffMs { get; set; } = 60_000;

    public static int Success { get; private set; }
    public static int Failure { get; private set; }
    public static int Retried { get; private set; }

    public static void Configure(int intervalMs, int retries)
    {
        if (intervalMs > 0)
        {
            IntervalMs = intervalMs;
        }

        if (retries >= 0)
        {
            Retries = retries;
        }
    }

    public static void Reset()
    {
        Success = 0;
        Failure = 0;
        Retried = 0;
    }

    public static async Task<IDisposable> LockAsync()
    {
        await Gate.WaitAsync();
        return new Lease();
    }

    private sealed class Lease : IDisposable
    {
        public void Dispose() => Gate.Release();
    }

    /// <summary>必须在持有锁时调用：距上次请求不足间隔就补足，并加 ±25% 抖动。</summary>
    public static async Task ThrottleAsync()
    {
        if (_last == DateTime.MinValue)
        {
            _last = DateTime.Now;
            return;
        }

        int wait = IntervalMs + Rng.Next(-IntervalMs / 4, IntervalMs / 4 + 1);
        TimeSpan elapsed = DateTime.Now - _last;
        if (elapsed.TotalMilliseconds < wait)
        {
            await Task.Delay(wait - (int)elapsed.TotalMilliseconds);
        }

        _last = DateTime.Now;
    }

    public static async Task BackoffAsync(int attempt, string reason)
    {
        int delay = (int)Math.Min(MaxBackoffMs, 1000 * Math.Pow(2, Math.Min(attempt, 6)));
        delay += Rng.Next(0, 500);
        Retried += 1;
        Ui.Warn($"请求失败（{reason}），{delay / 1000.0:0.0} 秒后重试（第 {attempt + 1}/{Retries} 次）");
        await Task.Delay(delay);
    }

    public static void RecordSuccess() => Success += 1;

    public static void RecordFailure() => Failure += 1;

    public static string Progress(int total, int done) =>
        $"进度 {done}/{total}　成功 {Success}　失败 {Failure}　重试 {Retried}";
}
