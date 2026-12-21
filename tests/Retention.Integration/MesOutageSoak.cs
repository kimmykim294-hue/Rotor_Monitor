using RotorMonitor.Api.MES.Services;

using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Options;


// No network or PostgreSQL connection. Exercise the production HTTP handler with
// active-time deadlines, including automatic recovery after an extended outage.
internal static class MesOutageSoak
{
    private sealed class Origin : HttpMessageHandler
    {
        internal int Calls;
        internal bool Offline = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(Offline ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
        }
    }

    internal static async Task RunAsync()
    {
        var traffic = new MesTraffic(Options.Create(new JobControlOptions()), TimeProvider.System);
        using var origin = new Origin();
        using var client = new HttpClient(new MesTrafficHandler(traffic) { InnerHandler = origin });
        var active = TimeSpan.Zero;
        var previous = DateTimeOffset.UtcNow;
        var gaps = 0;
        var outageGaps = 0;
        double gapSeconds = 0;
        var next = TimeSpan.Zero;
        var attempts = 0;
        var recovered = false;
        var successes = 0;
        var pauseCount = 0;
        var path = Path.Combine(AppContext.BaseDirectory, $"outage-{Environment.ProcessId}-{DateTime.UtcNow:yyyyMMddHHmmss}.jsonl");
        void Record(string stage) => File.AppendAllText(path, JsonSerializer.Serialize(new
        {
            stage, at = DateTimeOffset.UtcNow, activeSeconds = active.TotalSeconds, gaps, gapSeconds, attempts,
            origin.Calls, pauseCount, successes, heap = GC.GetTotalMemory(false),
            workingSet = Environment.WorkingSet, circuit = traffic.Snapshot()
        }) + Environment.NewLine);
        using var tick = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            do
            {
                if (File.Exists(path + ".stop")) { Record("STOPPED"); return; }
                var now = DateTimeOffset.UtcNow;
                var delta = (now - previous).TotalSeconds;
                previous = now;
                if (delta is < 0 or > 3)
                {
                    gaps++;
                    if (origin.Offline) outageGaps++;
                    gapSeconds = delta;
                    Record("RESUMED");
                    gapSeconds = 0;
                    next = active;
                }
                else active += TimeSpan.FromSeconds(Math.Min(delta, 1));
                origin.Offline = active < TimeSpan.FromHours(2);
                attempts++;
                try
                {
                    using var response = await client.GetAsync("http://fixture.invalid/health");
                    if (response.IsSuccessStatusCode != !origin.Offline) throw new InvalidOperationException("Unexpected transport result");
                    if (response.IsSuccessStatusCode)
                    {
                        successes++;
                        if (!recovered)
                        {
                            if (traffic.Paused || origin.Calls > 245 + outageGaps || pauseCount < 1 || attempts < 7100)
                                throw new InvalidOperationException("Inadequate coverage or excess traffic");
                            recovered = true;
                            Record("RECOVERED");
                        }
                    }
                }
                catch (MesPausedException) { pauseCount++; }
                if (!recovered && active > TimeSpan.FromMinutes(121))
                    throw new InvalidOperationException("Recovery deadline exceeded");
                if (active >= next)
                {
                    Record(origin.Offline ? "OUTAGE" : "MONITORING");
                    next = active.Add(TimeSpan.FromMinutes(1));
                }
                if (active >= TimeSpan.FromHours(72))
                {
                    if (!recovered || successes < 245000) throw new InvalidOperationException("Insufficient live samples");
                    Record("PASS");
                    return;
                }
            } while (await tick.WaitForNextTickAsync());
        }
        catch { Record("FAILED"); throw; }
    }
}
