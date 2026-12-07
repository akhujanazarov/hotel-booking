using System.Diagnostics;

namespace HotelBooking.Api;

public static class Retry
{
    public const int BaseMs = 100;
    public const int CeilingMs = 3200;

    // Full jitter spreads callers that failed at the same instant. The clock includes the work of
    // each attempt, not just sleeping, so no retry survives its caller's deadline.
    public static T WithBackoff<T>(Func<T> operation, int deadlineMs, Func<int, int>? wait = null,
        Action<int>? sleep = null, Func<long>? now = null)
    {
        var random = new Random();
        wait ??= ceiling => random.Next(ceiling + 1);
        sleep ??= Thread.Sleep;
        var clock = Stopwatch.StartNew();
        now ??= () => clock.ElapsedMilliseconds;
        var start = now();
        var ceiling = BaseMs;
        while (true)
        {
            try
            {
                return operation();
            }
            catch
            {
                var pause = wait(ceiling);
                if (pause < 0 || pause > ceiling)
                    throw new ArgumentOutOfRangeException(nameof(wait));
                if (now() - start + pause > deadlineMs)
                    throw;
                sleep(pause);
                ceiling = Math.Min(ceiling * 2, CeilingMs);
            }
        }
    }
}
