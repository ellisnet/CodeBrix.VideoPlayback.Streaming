using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Support;

/// <summary>Waits for something another thread does.</summary>
internal static class Wait
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    public static async Task Until(Func<bool> condition, string what)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > Limit) throw new TimeoutException($"Waited in vain for: {what}.");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }
}
