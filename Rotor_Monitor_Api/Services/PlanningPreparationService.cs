using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Services;

public sealed class PlanningPreparationService(
    RotorMonitorDbContext db,
    IHttpClientFactory clients,
    TimeProvider clock,
    IOptions<PlanningOptions> options,
    ILogger<PlanningPreparationService> logger)
{
    public async Task<bool> DiscoverAsync(PlanningScheduleSource source, CancellationToken token)
    {
        var before = await db.PlanningSchedules.AsNoTracking()
            .Where(x => x.SourceScheduleId == source.SourceScheduleId || x.WorkOrderNumber == source.WorkOrderNumber)
            .Select(x => new { x.SourceUpdatedAt, x.PreparationStatus }).SingleOrDefaultAsync(token);
        var schedule = await UpsertDiscoveryAsync(source, token);
        if (schedule is null) return false;
        return schedule.SourceUpdatedAt == source.SourceUpdatedAt &&
            (before is null || before.SourceUpdatedAt != source.SourceUpdatedAt || before.PreparationStatus != schedule.PreparationStatus);
    }

    public async Task<bool> PrepareAsync(long scheduleId, StoredMesSession session, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var claimed = await db.PlanningSchedules.Where(x => x.Id == scheduleId &&
                (x.PreparationStatus == "WAITING_TARGET" || x.PreparationStatus == "DISCOVERED" || x.PreparationStatus == "RETRY_PENDING" ||
                 x.PreparationStatus == "AUTH_REQUIRED" || x.PreparationStatus == "PARTS_READY" ||
                 (x.PreparationStatus == "PREPARING" && x.NextRetryAt <= now)) &&
                (x.NextRetryAt == null || x.NextRetryAt <= now))
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.PreparationStatus, "PREPARING")
                .SetProperty(x => x.LastError, (string?)null)
                .SetProperty(x => x.NextRetryAt, now.AddMinutes(10))
                .SetProperty(x => x.AttemptCount, x => x.AttemptCount + 1), token);
        if (claimed == 0) return false;
        var source = await db.PlanningSchedules.AsNoTracking().Where(x => x.Id == scheduleId)
            .Select(x => new PlanningScheduleSource(x.SourceScheduleId, x.ScheduleNo,
                x.WorkOrderNumber, x.Model, x.TargetQtySnapshot,
                x.LineCode, x.RouteCode, x.DpsStartDate, x.MesStartDate, x.SourceUpdatedAt)).SingleAsync(token);
        try
        {
            var detail = await LoadWorkOrderDetailAsync(source.WorkOrderNumber, source.Model, session.AccessToken!, token);
            if (string.IsNullOrWhiteSpace(source.RouteCode))
            {
                await SaveWorkNotOpenedAsync(scheduleId, source, detail, token);
                return true;
            }
            if (detail.TargetQty <= 0)
                throw new PlanningApiException($"WO detail for {source.WorkOrderNumber} has no positive targetQty.");
            await SavePreparedAsync(scheduleId, source, detail, token);
            return true;
        }
        catch (MesArchiveException exception)
        {
            await SetFailureAsync(scheduleId, "AUTH_REQUIRED", exception.Message, CancellationToken.None);
            throw;
        }
        catch (PlanningApiException exception)
        {
            logger.LogInformation("Planning preparation deferred for WO {WorkOrder}: {Reason}",
                source.WorkOrderNumber, exception.Message);
            await SetFailureAsync(scheduleId, "RETRY_PENDING", exception.Message, CancellationToken.None);
            return false;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException ||
            exception is OperationCanceledException && !token.IsCancellationRequested)
        {
            await SetFailureAsync(scheduleId, "RETRY_PENDING", "Could not prepare work-order details.", CancellationToken.None);
            return false;
        }
    }

    public async Task<bool> UpsertAndPrepareAsync(
        PlanningScheduleSource source, StoredMesSession session, CancellationToken token)
    {
        var schedule = await UpsertDiscoveryAsync(source, token);
        if (schedule is null) return false;
        // A previous page/run can arrive after a newer planning snapshot. Never prepare
        // (or overwrite WO metadata) from that stale snapshot.
        if (schedule.SourceUpdatedAt > source.SourceUpdatedAt) return false;
        if (schedule.SourceUpdatedAt == source.SourceUpdatedAt && schedule.PreparationStatus == "READY" &&
            schedule.PartTargetsReady) return false;

        await SetPreparingAsync(schedule.Id, token);
        try
        {
            var detail = await LoadWorkOrderDetailAsync(source.WorkOrderNumber, source.Model, session.AccessToken!, token);
            if (string.IsNullOrWhiteSpace(source.RouteCode))
            {
                await SaveWorkNotOpenedAsync(schedule.Id, source, detail, token);
                return true;
            }
            if (detail.TargetQty <= 0)
                throw new PlanningApiException($"WO detail for {source.WorkOrderNumber} has no positive targetQty.");
            await SavePreparedAsync(schedule.Id, source, detail, token);
            return true;
        }
        catch (MesArchiveException exception)
        {
            await SetFailureAsync(schedule.Id, "AUTH_REQUIRED", exception.Message, CancellationToken.None);
            throw;
        }
        catch (PlanningApiException exception)
        {
            logger.LogInformation("Planning preparation deferred for WO {WorkOrder}: {Reason}",
                source.WorkOrderNumber, exception.Message);
            await SetFailureAsync(schedule.Id, "RETRY_PENDING", exception.Message, token);
            return false;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException && !token.IsCancellationRequested)
        {
            await SetFailureAsync(schedule.Id, "RETRY_PENDING", "Could not prepare work-order details.", token);
            return false;
        }
    }

    private async Task<PlanningSchedule?> UpsertDiscoveryAsync(PlanningScheduleSource source, CancellationToken token)
    {
        // Discovery is an upsert boundary. Bulk worker updates do not refresh EF's
        // tracked instances, so always decide revisions from committed database state.
        db.ChangeTracker.Clear();
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await ProductionConcurrency.LockWorkOrderAsync(db, source.WorkOrderNumber, token);
        var receipt = await db.PlanningScheduleReceipts.AsNoTracking().FirstOrDefaultAsync(
            x => x.SourceScheduleId == source.SourceScheduleId || x.WorkOrderNumber == source.WorkOrderNumber, token);
        if (receipt is not null)
        {
            var hasProduction = await db.ProductionResultEvents.AsNoTracking().AnyAsync(
                x => x.WorkOrderRecord!.WorkOrderNumber == source.WorkOrderNumber, token);
            if (receipt.Outcome == PlanningScheduleReceiptOutcomes.Consumed || hasProduction ||
                !IsNewPlanningRevision(source, receipt))
            {
                if (hasProduction && receipt.Outcome != PlanningScheduleReceiptOutcomes.Consumed)
                    await db.PlanningScheduleReceipts.Where(x => x.SourceScheduleId == receipt.SourceScheduleId)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(x => x.Outcome, PlanningScheduleReceiptOutcomes.Consumed)
                            .SetProperty(x => x.ClosedAt, now)
                            .SetProperty(x => x.PurgeAfter, now.AddDays(options.Value.ReceiptRetentionDays)), token);
                await transaction.CommitAsync(token);
                return null;
            }
            await db.PlanningScheduleReceipts.Where(x => x.SourceScheduleId == receipt.SourceScheduleId)
                .ExecuteDeleteAsync(token);
        }
        var order = await db.WorkOrders.SingleOrDefaultAsync(x => x.WorkOrderNumber == source.WorkOrderNumber, token);
        var schedule = await db.PlanningSchedules.SingleOrDefaultAsync(
            x => x.SourceScheduleId == source.SourceScheduleId, token);
        schedule ??= await db.PlanningSchedules.SingleOrDefaultAsync(
            x => x.WorkOrderNumber == source.WorkOrderNumber, token);
        if (schedule is null)
        {
            schedule = new PlanningSchedule { PreparationStatus = "DISCOVERED" };
            db.PlanningSchedules.Add(schedule);
        }
        else if (schedule.SourceType == "PLANNING" && IsLater(schedule.SourceUpdatedAt, source.SourceUpdatedAt))
        {
            await transaction.CommitAsync(token);
            return schedule;
        }
        var reactivatesExpired = schedule.PreparationStatus == "EXPIRED_UNUSED" &&
            IsNewPlanningRevision(source, schedule);
        var missingPartNames = order is not null && schedule.PreparationStatus == "READY" &&
            await db.Database.SqlQuery<int>($"""
                SELECT count(*)::integer AS "Value" FROM work_order_part_targets t
                WHERE t.work_order_id={order.Id} AND NOT EXISTS
                    (SELECT 1 FROM part_catalogs c WHERE c.part_no=t.part_no)
                """).SingleAsync(token) > 0;
        schedule.SourceScheduleId = source.SourceScheduleId;
        schedule.ScheduleNo = source.ScheduleNo;
        schedule.SourceType = "PLANNING";
        schedule.WorkOrderNumber = source.WorkOrderNumber;
        schedule.Model = source.Model;
        // GET /schedules is discovery metadata only. TargetQtySnapshot is populated
        // from GET /workorder/{workOrder}/detail during preparation.
        schedule.WorkOrderRefId = order?.Id;
        var routeOpened = schedule.PreparationStatus == "WORK_NOT_OPENED" &&
            !string.IsNullOrWhiteSpace(source.RouteCode);
        schedule.LineCode = source.LineCode;
        schedule.RouteCode = source.RouteCode;
        schedule.DpsStartDate = source.DpsStartDate;
        schedule.MesStartDate = source.MesStartDate;
        schedule.SourceUpdatedAt = source.SourceUpdatedAt;
        schedule.LastSyncedAt = now;
        if (reactivatesExpired)
        {
            schedule.PreparationStatus = "DISCOVERED";
            schedule.ExpiredAt = null;
            schedule.PreparedAt = null;
            schedule.NextRetryAt = null;
            schedule.LastError = null;
            schedule.AttemptCount = 0;
        }
        if (schedule.PreparationStatus == "OVERDUE_WAITING" && source.DpsStartDate > now)
            schedule.PreparationStatus = "READY";
        if (routeOpened || schedule.PreparationStatus is "WAITING_TARGET" or "PARTS_READY" ||
            missingPartNames && schedule.PreparationStatus == "READY")
        {
            schedule.PreparationStatus = "DISCOVERED";
            schedule.PreparedAt = null;
            schedule.LastError = null;
        }
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return schedule;
    }

    private static bool IsNewPlanningRevision(PlanningScheduleSource source, PlanningScheduleReceipt receipt) =>
        IsLater(source.SourceUpdatedAt, receipt.SourceUpdatedAt) &&
        !PlanningRevisionFingerprint.Create(source).AsSpan().SequenceEqual(receipt.RevisionFingerprint);

    private static bool IsNewPlanningRevision(PlanningScheduleSource source, PlanningSchedule schedule) =>
        IsLater(source.SourceUpdatedAt, schedule.SourceUpdatedAt) &&
        !PlanningRevisionFingerprint.Create(source).AsSpan()
            .SequenceEqual(PlanningRevisionFingerprint.Create(schedule));

    private static bool IsLater(DateTimeOffset left, DateTimeOffset right) =>
        DatabaseTicks(left) > DatabaseTicks(right);

    private static long DatabaseTicks(DateTimeOffset value) => value.UtcTicks / 10;

    private sealed record PreparedPart(int PlanQty, string PartName);
    private sealed record WorkOrderPreparation(int TargetQty, string Model, Dictionary<string, PreparedPart> Parts);

    private async Task<WorkOrderPreparation> LoadWorkOrderDetailAsync(
        string workOrder, string fallbackModel, string accessToken, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"workorder/{Uri.EscapeDataString(workOrder)}/detail");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await clients.CreateClient("MesData").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            throw new MesArchiveException("WO detail rejected the current login token.", StatusCodes.Status401Unauthorized);
        if (!response.IsSuccessStatusCode)
            throw new PlanningApiException($"WO detail returned HTTP {(int)response.StatusCode} for {workOrder}.");
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data)) root = data;
        if (root.ValueKind != JsonValueKind.Object)
            throw new PlanningApiException($"WO detail for {workOrder} has an invalid response body.");
        var targetQty = root.TryGetProperty("targetQty", out var targetValue) &&
            TryPlanQty(targetValue, out var parsedTargetQty) ? parsedTargetQty : 0;
        var model = root.TryGetProperty("modelName", out var modelValue) && modelValue.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(modelValue.GetString()) ? modelValue.GetString()!.Trim() : fallbackModel;
        if (!root.TryGetProperty("items", out var items) ||
            items.ValueKind != JsonValueKind.Array)
            throw new PlanningApiException($"WO detail for {workOrder} has no items array.");
        var groups = items.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object &&
                x.TryGetProperty("itemName", out var itemName) && itemName.ValueKind == JsonValueKind.String &&
                itemName.GetString()!.Contains("ROTOR", StringComparison.OrdinalIgnoreCase) &&
                x.TryGetProperty("partNo", out var part) && part.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(part.GetString()))
            .GroupBy(x => PartTargetProgress.Normalize(x.GetProperty("partNo").GetString()!)).ToArray();
        if (groups.Length == 0) throw new PlanningApiException($"WO detail for {workOrder} has no item whose itemName contains ROTOR.");
        var result = new Dictionary<string, PreparedPart>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var quantities = group.Select(x => x.TryGetProperty("planQty", out var value) &&
                TryPlanQty(value, out var qty) ? qty : -1).Distinct().ToArray();
            if (quantities.Length != 1 || quantities[0] < 0)
                throw new PlanningApiException($"WO {workOrder} has no single valid planQty for Part No {group.Key}.");
            var names = group.Select(x => x.GetProperty("itemName").GetString()!.Trim())
                .Where(x => x.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (names.Length == 0)
                throw new PlanningApiException($"WO {workOrder} has no itemName for Part No {group.Key}.");
            result[group.Key] = new PreparedPart(quantities[0], names[0]);
        }
        return new WorkOrderPreparation(targetQty, model, result);
    }

    private async Task SaveWorkNotOpenedAsync(long scheduleId, PlanningScheduleSource source,
        WorkOrderPreparation detail, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await ProductionConcurrency.LockWorkOrderAsync(db, source.WorkOrderNumber, token);
        var schedule = await db.PlanningSchedules.SingleAsync(x => x.Id == scheduleId, token);
        if (schedule.SourceUpdatedAt != source.SourceUpdatedAt) return;
        schedule.Model = detail.Model;
        schedule.TargetQtySnapshot = detail.TargetQty;
        foreach (var part in detail.Parts)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO part_catalogs(part_no,part_name,source,updated_at)
                VALUES ({part.Key},{part.Value.PartName},{"WO_DETAIL"},{now})
                ON CONFLICT(part_no) DO UPDATE SET part_name=EXCLUDED.part_name,
                    source=EXCLUDED.source,updated_at=EXCLUDED.updated_at
                """, token);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO planning_schedule_part_targets(planning_schedule_id,part_no,plan_qty,resolved_at)
                VALUES ({schedule.Id},{part.Key},{part.Value.PlanQty},{now})
                ON CONFLICT(planning_schedule_id,part_no) DO UPDATE SET
                    plan_qty=EXCLUDED.plan_qty,resolved_at=EXCLUDED.resolved_at
                """, token);
        }
        schedule.PartTargetsReady = detail.Parts.Count > 0;
        schedule.ReadyForProduction = false;
        schedule.ReadyForMesDelivery = false;
        schedule.PreparationStatus = "WORK_NOT_OPENED";
        schedule.LastError = "Planning routeCode is empty; this work order has not been opened for production yet.";
        schedule.PreparedAt = now;
        schedule.NextRetryAt = null;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private async Task SavePreparedAsync(long scheduleId, PlanningScheduleSource source,
        WorkOrderPreparation detail, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await ProductionConcurrency.LockWorkOrderAsync(db, source.WorkOrderNumber, token);
        var schedule = await db.PlanningSchedules.SingleAsync(x => x.Id == scheduleId, token);
        if (schedule.SourceUpdatedAt != source.SourceUpdatedAt) return;
        var order = await db.WorkOrders.SingleOrDefaultAsync(x => x.WorkOrderNumber == source.WorkOrderNumber, token);
        if (order is null)
        {
            order = new WorkOrder { WorkOrderNumber = source.WorkOrderNumber, Model = detail.Model,
                TargetQty = detail.TargetQty, Status = "ACTIVE", CreatedAt = now, UpdatedAt = now };
            db.WorkOrders.Add(order);
            await db.SaveChangesAsync(token);
        }
        else if (!await db.ProductionResultEvents.AsNoTracking().AnyAsync(x => x.WorkOrderRefId == order.Id, token))
        {
            order.Model = detail.Model;
            order.TargetQty = detail.TargetQty;
            order.UpdatedAt = now;
        }
        schedule.WorkOrderRefId = order.Id;
        schedule.Model = detail.Model;
        schedule.TargetQtySnapshot = detail.TargetQty;
        foreach (var part in detail.Parts)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO part_catalogs(part_no,part_name,source,updated_at)
                VALUES ({part.Key},{part.Value.PartName},{"WO_DETAIL"},{now})
                ON CONFLICT(part_no) DO UPDATE SET part_name=EXCLUDED.part_name,
                    source=EXCLUDED.source,updated_at=EXCLUDED.updated_at
                """, token);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO planning_schedule_part_targets(planning_schedule_id,part_no,plan_qty,resolved_at)
                VALUES ({schedule.Id},{part.Key},{part.Value.PlanQty},{now})
                ON CONFLICT(planning_schedule_id,part_no) DO UPDATE SET
                    plan_qty=EXCLUDED.plan_qty,resolved_at=EXCLUDED.resolved_at
                """, token);
        }
        foreach (var part in detail.Parts)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO work_order_part_targets(work_order_id,part_no,plan_qty,first_result_at,resolved_at,lookup_status)
                VALUES ({schedule.WorkOrderRefId},{part.Key},{part.Value.PlanQty},{now},{now},{(short)PartTargetLookupStatus.Ready})
                ON CONFLICT(work_order_id,part_no) DO UPDATE SET plan_qty=EXCLUDED.plan_qty,
                    resolved_at=EXCLUDED.resolved_at,lookup_status=EXCLUDED.lookup_status,
                    last_lookup_error=NULL,next_retry_at=NULL
                """, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO work_order_part_catalogs(work_order_id,loaded_at,part_count)
            VALUES ({order.Id},{now},{detail.Parts.Count})
            ON CONFLICT(work_order_id) DO UPDATE SET loaded_at=EXCLUDED.loaded_at,part_count=EXCLUDED.part_count
            """, token);
        var profiles = await db.ModelProfiles.AsNoTracking().Include(x => x.Routes)
            .Where(x => x.ModelName == order.Model && x.Status == "CONFIRMED")
            .ToListAsync(token);
        var profileFound = profiles.Count != 0;
        var routeReady = profiles.SelectMany(x => x.Routes).Any(x => x.IsActive && x.StationName != null &&
            x.SectionName != null && (x.LineName == null || x.LineName == source.LineCode));
        schedule.PartTargetsReady = true;
        schedule.ModelProfileFound = profileFound;
        schedule.ProfileRouteReady = routeReady;
        schedule.ReadyForProduction = true;
        schedule.ReadyForMesDelivery = routeReady;
        schedule.PreparationStatus = "READY";
        schedule.LastError = routeReady ? null : profileFound
            ? "Part targets are ready; MES route will be discovered from the first production result."
            : "Part targets are ready; no confirmed model profile exists yet.";
        schedule.PreparedAt = now;
        schedule.NextRetryAt = null;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private Task SetPreparingAsync(long id, CancellationToken token) => db.PlanningSchedules.Where(x => x.Id == id)
        .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.PreparationStatus, "PREPARING")
            .SetProperty(x => x.LastError, (string?)null)
            .SetProperty(x => x.AttemptCount, x => x.AttemptCount + 1), token);

    internal Task SetFailureAsync(long id, string status, string error, CancellationToken token)
    {
        var message = error.Length <= 2000 ? error : error.Substring(0, 2000);
        var retryAt = clock.GetUtcNow().AddMinutes(options.Value.RetryMinutes);
        return db.PlanningSchedules.Where(x => x.Id == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.PreparationStatus, status)
            .SetProperty(x => x.LastError, message)
            .SetProperty(x => x.NextRetryAt, retryAt), token);
    }

    private static bool TryPlanQty(JsonElement value, out int qty)
    {
        qty = 0;
        if (!decimal.TryParse(value.ToString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var number) || number < 0 ||
            number > int.MaxValue || decimal.Truncate(number) != number) return false;
        qty = (int)number;
        return true;
    }
}
