using RotorMonitor.Api.Planning.Services;
using RotorMonitor.Api.Production.Services;
using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Validation;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed partial class DashboardQueryService
{
    public string? ValidateParameterTrend(ParameterTrendParameters parameters)
    {
        var error = ValidateRange(parameters);
        if (error is not null) return error;
        if (!TrendParameters.Contains(parameters.Parameter.Trim())) return "unsupported measurement parameter.";
        var bucket = parameters.Bucket.Trim().ToLowerInvariant();
        if (bucket is not ("hour" or "day")) return "bucket must be hour or day.";
        if (bucket == "hour" && parameters.From is { } from && parameters.To is { } to &&
            to - from > TimeSpan.FromDays(7))
            return "hour bucket range cannot exceed 7 days; use day bucket for longer periods.";
        return null;
    }

    public async Task<object> GetParameterTrendAsync(
        string machineId,
        ParameterTrendParameters parameters,
        CancellationToken cancellationToken)
    {
        var (from, to) = ResolveRange(parameters);
        var parameter = TrendParameters.Single(x => x.Equals(parameters.Parameter.Trim(), StringComparison.OrdinalIgnoreCase));
        var source = db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == ProductionProcesses.Normalize(parameters.ProcessType) && x.Disposition == "PRODUCTION" && x.Machine!.MachineId == machineId && x.ResultAt >= from && x.ResultAt <= to);
        IQueryable<ParameterTrendSample> samples = parameter switch
        {
            "P1_mass" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P1Mass }),
            "P1_Phase" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P1Phase }),
            "P2_mass" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P2Mass }),
            "P2_Phase" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P2Phase }),
            "ST_mass" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.StMass }),
            "ST_Phase" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.StPhase }),
            "RPM_Ref" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.RpmRef }),
            "RPM_Max" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.RpmMax }),
            "RPM_Min" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.RpmMin }),
            "Gav" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.Gav }),
            "Ang" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.Ang }),
            _ => throw new ArgumentOutOfRangeException(nameof(parameters))
        };
        samples = samples.Where(x => x.Value != null);
        var bucket = parameters.Bucket.Trim().ToLowerInvariant();
        var circular = parameter is "Ang" or "P1_Phase" or "P2_Phase" or "ST_Phase";
        const double radians = Math.PI / 180;
        var aggregates = await samples.GroupBy(x => new
        {
            Year = x.ResultAt.AddHours(_plantOffset.TotalHours).Year,
            Month = x.ResultAt.AddHours(_plantOffset.TotalHours).Month,
            Day = x.ResultAt.AddHours(_plantOffset.TotalHours).Day,
            Hour = bucket == "hour" ? x.ResultAt.AddHours(_plantOffset.TotalHours).Hour : 0
        })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Average = circular ? null : g.Average(x => x.Value),
                Sin = circular ? g.Average(x => Math.Sin((double)(x.Value!.Value % 360m) * radians)) : 0d,
                Cos = circular ? g.Average(x => Math.Cos((double)(x.Value!.Value % 360m) * radians)) : 0d,
                Minimum = g.Min(x => x.Value),
                Maximum = g.Max(x => x.Value),
                Samples = g.Count()
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Day).ThenBy(x => x.Hour)
            .ToListAsync(cancellationToken);
        var items = aggregates.Select(row => new
        {
            row.Year, row.Month, row.Day, row.Hour,
            Average = circular ? CircularMean(row.Sin, row.Cos) : row.Average,
            row.Minimum, row.Maximum, row.Samples
        }).ToArray();
        return new { parameter, bucket, circular, period = new { from, to }, items };
    }

    private static decimal? CircularMean(double sin, double cos)
    {
        // Opposing directions can cancel to within floating-point noise.
        if (sin * sin + cos * cos < 1e-24) return null;
        var degrees = Math.Atan2(sin, cos) * 180 / Math.PI;
        return Math.Round((decimal)degrees + 360m, 6) % 360m;
    }
}
