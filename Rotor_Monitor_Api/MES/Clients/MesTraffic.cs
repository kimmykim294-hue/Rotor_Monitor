using System.Diagnostics;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.MES.Services;

// Shared by all MES data clients in this API process. Never replay a request.
public sealed class MesTraffic(IOptions<JobControlOptions> options, TimeProvider clock)
{
    private readonly object gate = new();
    private int failures;
    private long generation;
    private bool probing;
    private DateTimeOffset? retryAt, lastAt;
    private double? lastMs;

    public bool Paused
    {
        get { lock (gate) return probing || retryAt > clock.GetUtcNow(); }
    }

    public record Status(string State, int Failures, DateTimeOffset? RetryAt, DateTimeOffset? LastAt, double? LastMs);
    public Status Snapshot()
    {
        lock (gate)
        {
            var state = probing ? "PROBING" : retryAt.HasValue ? "PAUSED" :
                failures > 0 ? "DEGRADED" : lastAt.HasValue ? "CONNECTED" : "IDLE";
            return new(state, failures, retryAt, lastAt, lastMs);
        }
    }

    internal long Enter()
    {
        lock (gate)
        {
            if (probing || retryAt > clock.GetUtcNow()) throw new MesPausedException();
            probing = retryAt.HasValue;
            return generation;
        }
    }

    internal void Complete(long ticket, bool failed, double elapsedMs)
    {
        lock (gate)
        {
            if (ticket != generation) return;
            lastAt = clock.GetUtcNow();
            lastMs = Math.Round(elapsedMs, 1);
            probing = false;
            if (!failed)
            {
                failures = 0;
                retryAt = null;
            }
            else if (++failures >= options.Value.MesFailureThreshold)
            {
                generation++;
                retryAt = lastAt.Value.AddSeconds(options.Value.MesPauseSeconds);
            }
        }
    }
}

public sealed class MesPausedException() : HttpRequestException("MES calls are temporarily paused. No request was sent.");

public sealed class MesTrafficHandler(MesTraffic traffic) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ticket = traffic.Enter();
        var start = Stopwatch.GetTimestamp();
        var failed = true;
        try
        {
            var response = await base.SendAsync(request, token);
            // Business rejections (including Full / Line Lock) prove connectivity.
            failed = (int)response.StatusCode is 408 or 429 or >= 500;
            return response;
        }
        finally
        {
            traffic.Complete(ticket, failed, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }
}
