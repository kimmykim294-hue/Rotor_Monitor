using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Services;

public sealed record ModelProfileRouteInput(
    string GroupName, string? RouteCode, string? RouteName, int? StepSequence,
    string? PartNoCondition, string? PartNameCondition, bool IsActive = true,
    string? LineName = null, string? SectionName = null, string? StationName = null);
public sealed record SaveModelProfileRequest(
    string ModelName, string? ModelDescription, string ProcessType, string? SourceWorkOrder,
    IReadOnlyList<ModelProfileRouteInput> Routes);
public sealed record DiscoverModelProfileRequest(string WorkOrder, string? ProcessType = null);
public sealed record ImportExistingProfilesRequest(string? ModelName = null, string? ProcessType = null);
public sealed record UpdateMesGroupRequest(string? ProcessType, string Status, string? NewGroupName = null);
public sealed record ConfirmDiscoveredProfileRequest(string ModelName, string? ModelDescription,
    string ProcessType, string SourceWorkOrder, ModelProfileRouteInput Route, bool MapGroup);
public sealed record MesGroupCatalogItem(string GroupName, int WorkOrderCount, string? ProcessType,
    string Status, string? UpdatedBy, DateTimeOffset? UpdatedAt);
public sealed record ModelInventoryItem(string ModelName, string ProcessType, int WorkOrderCount,
    string SourceWorkOrder, string[] GroupNames, string MesStatus, string? MesError,
    long? ProfileId, string? ProfileStatus, DateTimeOffset LastUpdatedAt);
public sealed record ModelInventoryPage(ModelInventoryItem[] Items, int Page, int PageSize,
    int TotalItems, int TotalPages, bool HasPreviousPage, bool HasNextPage);

public sealed record MesTrialStation(string Line, string Section, string Group, string Station);

public sealed class ModelProfileService(
    RotorMonitorDbContext db, MesSessionStore sessions, IHttpClientFactory clients, TimeProvider timeProvider,
    IConfiguration configuration, IWebHostEnvironment environment)
{
    public Task<ModelProfile?> DetailAsync(long id, CancellationToken token) =>
        db.ModelProfiles.AsNoTracking().Include(x => x.Routes).SingleOrDefaultAsync(x => x.Id == id, token);

    public async Task<object> ListAsync(string? search, string? processType, string? sort,
        int page, int pageSize, CancellationToken token)
    {
        var query = db.ModelProfiles.AsNoTracking().Include(x => x.Routes).AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToUpper();
            query = query.Where(x => x.ModelName.ToUpper().Contains(term) ||
                (x.SourceWorkOrderFallback ?? x.SourceOrder!.WorkOrderNumber).ToUpper().Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(processType))
        {
            var process = ProductionProcesses.Normalize(processType);
            query = query.Where(x => x.ProcessType == process);
        }
        query = sort?.ToLowerInvariant() switch
        {
            "updated-asc" => query.OrderBy(x => x.UpdatedAt).ThenBy(x => x.ModelName),
            "model-asc" => query.OrderBy(x => x.ModelName),
            "model-desc" => query.OrderByDescending(x => x.ModelName),
            "process-asc" => query.OrderBy(x => x.ProcessType).ThenBy(x => x.ModelName),
            _ => query.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.ModelName)
        };
        var totalItems = await query.CountAsync(token);
        var totalPages = totalItems == 0 ? 0 : (int)Math.Ceiling(totalItems / (double)pageSize);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).Select(x => new { x.Id, x.ModelName, x.ModelDescription, x.ProcessType,
            SourceWorkOrder = x.SourceWorkOrderFallback ?? x.SourceOrder!.WorkOrderNumber,
            x.Status, IsActive = x.Status != "INACTIVE", x.UpdatedAt,
            groupNames = x.Routes.Select(r => r.GroupNameFallback ?? r.MesGroup!.GroupName).ToArray() }).ToListAsync(token);
        return new { items, page, pageSize, totalItems, totalPages,
            hasPreviousPage = page > 1, hasNextPage = page < totalPages };
    }

    public async Task<ModelInventoryPage> InventoryAsync(string? processType, string? sort,
        bool includeReviewed, int page, int pageSize, CancellationToken token)
    {
        var workOrders = await db.WorkOrders.AsNoTracking()
            .Where(x => x.Model != "")
            .Select(x => new { x.Id, x.WorkOrderNumber, x.Model, x.UpdatedAt })
            .ToListAsync(token);
        var ids = workOrders.Select(x => x.Id).ToArray();
        var groups = await db.WorkOrderGroups.AsNoTracking()
            .Where(x => ids.Contains(x.WorkOrderRefId))
            .Select(x => new { x.WorkOrderRefId, x.ProcessType, x.GroupName, x.MesSyncedAt, x.MesAttemptedAt, x.MesSyncError })
            .ToListAsync(token);
        var profiles = await db.ModelProfiles.AsNoTracking().ToListAsync(token);
        var catalog = await db.MesGroupCatalog.AsNoTracking().ToDictionaryAsync(x => x.GroupName, StringComparer.OrdinalIgnoreCase, token);
        var result = new List<ModelInventoryItem>();
        foreach (var modelGroup in workOrders.GroupBy(x => x.Model.Trim(), StringComparer.OrdinalIgnoreCase).OrderBy(x => x.Key))
        {
            var modelIds = modelGroup.Select(x => x.Id).ToHashSet();
            var modelGroups = groups.Where(x => modelIds.Contains(x.WorkOrderRefId)).ToArray();
            var processes = modelGroups.Select(x => x.ProcessType).Distinct(StringComparer.Ordinal).ToArray();
            if (processes.Length == 0) processes = [ProductionProcesses.ActiveBalance];
            foreach (var process in processes)
            {
                var rows = modelGroups.Where(x => x.ProcessType == process).ToArray();
                var successful = rows.Where(x => x.MesSyncedAt != null && x.MesSyncError == null &&
                    catalog.TryGetValue(x.GroupName, out var mapping) && mapping.Status == "ACTIVE" && mapping.ProcessType == process).ToArray();
                var successfulGroups = successful.Select(x => x.GroupName)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToArray();
                var profile = profiles.FirstOrDefault(x => x.ModelName.Equals(modelGroup.Key, StringComparison.OrdinalIgnoreCase) && x.ProcessType == process);
                var latestWo = modelGroup.OrderByDescending(x => x.UpdatedAt).First();
                var sourceWo = successful.Select(x => workOrders.First(w => w.Id == x.WorkOrderRefId))
                    .OrderByDescending(x => x.UpdatedAt).FirstOrDefault()?.WorkOrderNumber ?? latestWo.WorkOrderNumber;
                var attempted = rows.Any(x => x.MesAttemptedAt != null);
                var pending = rows.Length > 0 && successful.Length == 0;
                var error = rows.Where(x => x.MesSyncError != null).OrderByDescending(x => x.MesAttemptedAt)
                    .Select(x => x.MesSyncError).FirstOrDefault();
                var mesStatus = profile != null ? "PROFILE_EXISTS" : successfulGroups.Length == 1 ? "READY" : successfulGroups.Length > 1 || pending || attempted ? "NEEDS_REVIEW" : "NOT_CHECKED";
                if (!includeReviewed && mesStatus == "PROFILE_EXISTS") continue;
                if (!string.IsNullOrWhiteSpace(processType) && process != ProductionProcesses.Normalize(processType)) continue;
                result.Add(new ModelInventoryItem(modelGroup.Key, process, modelGroup.Count(), sourceWo,
                    successfulGroups, mesStatus, error, profile?.Id, profile?.Status, modelGroup.Max(x => x.UpdatedAt)));
            }
        }
        var ordered = (sort?.ToLowerInvariant() switch
        {
            "review-first" => result.OrderBy(x => x.MesStatus == "NEEDS_REVIEW" ? 0 :
                x.MesStatus == "NOT_CHECKED" ? 1 : x.MesStatus == "READY" ? 2 : 3)
                .ThenByDescending(x => x.LastUpdatedAt).ThenBy(x => x.ModelName),
            "wo-desc" => result.OrderByDescending(x => x.WorkOrderCount).ThenBy(x => x.ModelName),
            "wo-asc" => result.OrderBy(x => x.WorkOrderCount).ThenBy(x => x.ModelName),
            _ => result.OrderBy(x => x.ModelName)
        }).ToArray();
        var totalItems = ordered.Length;
        var totalPages = totalItems == 0 ? 0 : (int)Math.Ceiling(totalItems / (double)pageSize);
        var items = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        return new(items, page, pageSize, totalItems, totalPages, page > 1, page < totalPages);
    }

    public async Task<object> ImportExistingAsync(string? modelName, string? processType, string actor, CancellationToken token)
    {
        var inventory = await BuildImportCandidatesAsync(modelName, processType, token);
        var now = timeProvider.GetUtcNow();
        foreach (var candidate in inventory)
            db.ModelProfiles.Add(new ModelProfile
            {
                ModelName = candidate.ModelName, ProcessType = candidate.ProcessType, Status = "DRAFT",
                SourceType = "MES_HISTORY", SourceWorkOrder = candidate.SourceWorkOrder,
                CreatedBy = actor, CreatedAt = now, UpdatedAt = now,
                Routes = candidate.Groups.Select(group => new ModelProfileRoute { GroupName = group, IsActive = true }).ToList()
            });
        await db.SaveChangesAsync(token);
        return new { imported = inventory.Count, skipped = inventory.Count == 0 };
    }

    private async Task<List<ImportCandidate>> BuildImportCandidatesAsync(string? modelName, string? processType, CancellationToken token)
    {
        var query = db.WorkOrderGroups.AsNoTracking().Include(x => x.WorkOrderRecord)
            .Where(x => x.MesSyncedAt != null && x.MesSyncError == null && x.WorkOrderRecord.Model != "");
        if (!string.IsNullOrWhiteSpace(modelName))
        {
            var normalizedModel = modelName.Trim().ToUpper();
            query = query.Where(x => x.WorkOrderRecord.Model.ToUpper() == normalizedModel);
        }
        if (!string.IsNullOrWhiteSpace(processType))
        {
            var normalizedProcess = ProductionProcesses.Normalize(processType);
            query = query.Where(x => x.ProcessType == normalizedProcess);
        }
        var rows = await query.Select(x => new { x.WorkOrderRecord.Model, x.WorkOrderRecord.WorkOrderNumber,
            x.WorkOrderRecord.UpdatedAt, x.ProcessType, x.GroupName }).ToListAsync(token);
        var existing = await db.ModelProfiles.AsNoTracking().Select(x => new { x.ModelName, x.ProcessType }).ToListAsync(token);
        var catalog = await db.MesGroupCatalog.AsNoTracking().Where(x => x.Status == "ACTIVE" && x.ProcessType != null)
            .ToDictionaryAsync(x => x.GroupName, StringComparer.OrdinalIgnoreCase, token);
        return rows.Where(x => catalog.TryGetValue(x.GroupName, out var mapping) && mapping.ProcessType == x.ProcessType)
            .GroupBy(x => new { ModelName = x.Model.Trim(), x.ProcessType })
            .Where(group => !existing.Any(x => x.ModelName.Equals(group.Key.ModelName, StringComparison.OrdinalIgnoreCase) && x.ProcessType == group.Key.ProcessType))
            .Select(group => new ImportCandidate(group.Key.ModelName, group.Key.ProcessType,
                group.OrderByDescending(x => x.UpdatedAt).First().WorkOrderNumber,
                group.Select(x => x.GroupName.Trim().ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToArray()))
            .Where(x => x.Groups.Length == 1).ToList();
    }

    private sealed record ImportCandidate(string ModelName, string ProcessType, string SourceWorkOrder, string[] Groups);

    public async Task<object> GroupCatalogAsync(string? processType, string? sort,
        int page, int pageSize, CancellationToken token)
    {
        var query = db.MesGroupCatalog.AsNoTracking().Where(x => x.Status != "UNMAPPED");
        if (!string.IsNullOrWhiteSpace(processType))
        {
            var process = ProductionProcesses.Normalize(processType);
            query = query.Where(x => x.ProcessType == process);
        }
        var configured = await query.ToListAsync(token);
        var names = configured.Select(x => x.GroupName).ToArray();
        var counts = await db.WorkOrderGroups.AsNoTracking().Where(x => names.Contains(x.GroupName))
            .GroupBy(x => x.GroupName).Select(x => new { GroupName = x.Key, Count = x.Select(y => y.WorkOrderRefId).Distinct().Count() })
            .ToDictionaryAsync(x => x.GroupName, x => x.Count, StringComparer.OrdinalIgnoreCase, token);
        var result = configured.Select(x => new MesGroupCatalogItem(x.GroupName,
            counts.GetValueOrDefault(x.GroupName), x.ProcessType, x.Status, x.UpdatedBy, x.UpdatedAt));
        var ordered = (sort?.ToLowerInvariant() switch
        {
            "group-desc" => result.OrderByDescending(x => x.GroupName),
            "process-asc" => result.OrderBy(x => x.ProcessType).ThenBy(x => x.GroupName),
            "wo-desc" => result.OrderByDescending(x => x.WorkOrderCount).ThenBy(x => x.GroupName),
            "wo-asc" => result.OrderBy(x => x.WorkOrderCount).ThenBy(x => x.GroupName),
            _ => result.OrderBy(x => x.GroupName)
        }).ToArray();
        var totalItems = ordered.Length;
        var totalPages = totalItems == 0 ? 0 : (int)Math.Ceiling(totalItems / (double)pageSize);
        return new { items = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToArray(),
            page, pageSize, totalItems, totalPages, hasPreviousPage = page > 1, hasNextPage = page < totalPages };
    }

    public async Task<object> UpdateGroupCatalogAsync(string groupName, UpdateMesGroupRequest input, string actor, CancellationToken token)
    {
        groupName = groupName.Trim().ToUpperInvariant();
        if (groupName.Length == 0) throw new ModelProfileException("Group name is required.", 400);
        var newGroupName = string.IsNullOrWhiteSpace(input.NewGroupName)
            ? groupName : input.NewGroupName.Trim().ToUpperInvariant();
        var status = input.Status.Trim().ToUpperInvariant();
        if (status is not ("ACTIVE" or "IGNORED" or "UNMAPPED"))
            throw new ModelProfileException("Group status must be ACTIVE, IGNORED or UNMAPPED.", 400);
        var process = status == "ACTIVE" ? ProductionProcesses.Normalize(input.ProcessType) : null;
        if (status == "ACTIVE" && !ProductionProcesses.All.Contains(process!))
            throw new ModelProfileException("Select a valid process type for an active group.", 400);
        var entity = await db.MesGroupCatalog.SingleOrDefaultAsync(x => x.GroupName == groupName, token);
        var now = timeProvider.GetUtcNow();
        if (entity == null)
        {
            entity = new MesGroupCatalog { GroupName = groupName, CreatedAt = now };
            db.MesGroupCatalog.Add(entity);
        }
        if (!newGroupName.Equals(groupName, StringComparison.OrdinalIgnoreCase))
        {
            if (await db.MesGroupCatalog.AnyAsync(x => x.GroupName == newGroupName && x.Id != entity.Id, token))
                throw new ModelProfileException($"MES group '{newGroupName}' already exists in the catalog.", 409);
            entity.GroupName = newGroupName;
        }
        entity.ProcessType = process; entity.Status = status; entity.UpdatedBy = actor; entity.UpdatedAt = now;
        await db.SaveChangesAsync(token);
        return new { entity.GroupName, entity.ProcessType, entity.Status, entity.UpdatedBy, entity.UpdatedAt };
    }

    public async Task<ModelProfile> ConfirmDiscoveredAsync(ConfirmDiscoveredProfileRequest input, string actor, CancellationToken token)
    {
        var process = ProductionProcesses.Normalize(input.ProcessType);
        if (!ProductionProcesses.All.Contains(process)) throw new ModelProfileException("Unsupported process type.", 400);
        if (string.IsNullOrWhiteSpace(input.ModelName) || string.IsNullOrWhiteSpace(input.SourceWorkOrder) || string.IsNullOrWhiteSpace(input.Route.GroupName))
            throw new ModelProfileException("Model, source WO and MES group are required.", 400);
        var model = input.ModelName.Trim();
        var groupName = input.Route.GroupName.Trim().ToUpperInvariant();
        var now = timeProvider.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var mapping = await db.MesGroupCatalog.SingleOrDefaultAsync(x => x.GroupName == groupName, token);
        if (mapping == null)
        {
            if (!input.MapGroup) throw new ModelProfileException("Map this MES group before confirming the profile.", 409);
            mapping = new MesGroupCatalog { GroupName = groupName, CreatedAt = now };
            db.MesGroupCatalog.Add(mapping);
        }
        if (input.MapGroup)
        {
            mapping.ProcessType = process; mapping.Status = "ACTIVE"; mapping.UpdatedBy = actor; mapping.UpdatedAt = now;
        }
        else if (mapping.Status != "ACTIVE" || mapping.ProcessType != process)
            throw new ModelProfileException("The MES group mapping does not match this process.", 409);

        var profile = await db.ModelProfiles.Include(x => x.Routes)
            .SingleOrDefaultAsync(x => x.ModelName.ToUpper() == model.ToUpper() && x.ProcessType == process, token);
        if (profile?.IsActive == false) throw new ModelProfileException("This model profile is inactive. Edit or reactivate it before confirming.", 409);
        if (profile?.Status == "CONFIRMED" && profile.Routes.Count == 1 &&
            profile.Routes[0].GroupName.Equals(groupName, StringComparison.OrdinalIgnoreCase))
        { await db.SaveChangesAsync(token); await transaction.CommitAsync(token); return profile; }
        if (profile?.Status == "CONFIRMED")
            throw new ModelProfileException("This model and process already has a different confirmed MES group.", 409);
        if (profile == null)
        {
            profile = new ModelProfile
            {
                ModelName = model, ModelDescription = Clean(input.ModelDescription), ProcessType = process,
                SourceType = "MES_HISTORY", SourceWorkOrder = input.SourceWorkOrder.Trim(), CreatedBy = actor,
                CreatedAt = now
            };
            db.ModelProfiles.Add(profile);
        }
        else
        {
            if (profile.Routes.Any(x => x.StationName != null))
                throw new ModelProfileException("Use Part destinations to complete the existing profile.", 409);
            db.ModelProfileRoutes.RemoveRange(profile.Routes);
            profile.ModelDescription = Clean(input.ModelDescription);
            profile.SourceWorkOrder = input.SourceWorkOrder.Trim();
        }
        profile.Routes = BuildRoutes([input.Route with { GroupName = groupName, IsActive = true }]);
        profile.Status = "CONFIRMED"; profile.ConfirmedBy = actor; profile.ConfirmedAt = now; profile.UpdatedAt = now;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return profile;
    }

    public async Task<object> TrialResultsAsync(string workOrder, string? processType, CancellationToken token)
    {
        var query = db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder.Trim() && x.SerialNumber != "");
        if (!string.IsNullOrWhiteSpace(processType))
            query = query.Where(x => x.ProcessType == processType);
        return await query.OrderByDescending(x => x.Id).Take(100)
            .Select(x => new { x.Id, barcode = x.SerialNumber, x.ProcessType, x.Result, x.LineName, x.ResultAt, x.PartNo, x.PartName })
            .ToArrayAsync(token);
    }

    public async Task<object> ProfilePartsAsync(long id, string workOrder, CancellationToken token)
    {
        var profile = await db.ModelProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token)
            ?? throw new ModelProfileException("Profile not found.", 404);
        workOrder = workOrder.Trim();
        var order = await db.WorkOrders.AsNoTracking().SingleOrDefaultAsync(x => x.WorkOrderNumber == workOrder, token);
        if (order != null && !string.Equals(order.Model.Trim(), profile.ModelName.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new ModelProfileException($"WO {workOrder} belongs to model {order.Model}.", 422);
        var recorded = await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder && x.ProcessType == profile.ProcessType)
            .GroupBy(x => new { x.PartNo, x.PartName, x.LineName })
            .Select(g => new { id = g.Max(x => x.Id), g.Key.PartNo, g.Key.PartName, g.Key.LineName })
            .OrderBy(x => x.LineName).ThenBy(x => x.PartNo).ToListAsync(token);
        if (recorded.Count > 0) return recorded;
        if (order == null && workOrder != profile.SourceWorkOrder)
            throw new ModelProfileException("This WO has no local production records to verify its model.", 422);
        var session = await sessions.GetLatestActiveAsync(token)
            ?? throw new ModelProfileException("No local results. Connect to MES to read parts from the work order.", 409);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"workorder/{Uri.EscapeDataString(workOrder)}/detail");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await clients.CreateClient("MesData").SendAsync(request, token);
        if (!response.IsSuccessStatusCode)
            throw new ModelProfileException($"No local results. WO detail returned HTTP {(int)response.StatusCode}.", 502);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var parts = new HashSet<(string Number,string Name)>();
        void Collect(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Array)
                foreach (var child in node.EnumerateArray()) Collect(child);
            if (node.ValueKind != JsonValueKind.Object) return;
            if (Text(node,"partNo") is { Length: >0 } number && Text(node,"itemName") is { Length: >0 } name)
            {
                if (profile.ProcessType != ProductionProcesses.ActiveBalance || RotorPartRules.Classify(name) != RotorPartKind.Unknown)
                    parts.Add((number,name));
            }
            else foreach (var property in node.EnumerateObject()) Collect(property.Value);
        }
        Collect(doc.RootElement);
        return parts.OrderBy(p=>p.Number).Select(p=>new { partNo=p.Number, partName=p.Name, source="WO_DETAIL" }).ToArray();
    }

    public async Task<ModelProfile> SavePartStationAsync(long id, long resultId, MesTrialStation station, CancellationToken token)
    {
        var allowed = await LineStationsAsync(resultId, token);
        if (!allowed.Contains(station)) throw new ModelProfileException("Station is no longer available.", 409);
        var part = await db.ProductionResultEvents.AsNoTracking().Include(x => x.WorkOrderRecord)
            .SingleAsync(x => x.Id == resultId, token);
        part.PartName = await RotorPartLookup.EffectiveAsync(db, part, token);
        var kind = RotorPartRules.Classify(part.PartName);
        var twin = part.ProcessType == ProductionProcesses.ActiveBalance && kind is (RotorPartKind.Front or RotorPartKind.Rear);
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var profile = await db.ModelProfiles.FromSqlInterpolated($"SELECT * FROM model_profiles WHERE \"Id\"={id} FOR UPDATE")
            .SingleOrDefaultAsync(token) ?? throw new ModelProfileException("Profile not found.", 404);
        await db.Entry(profile).Collection(x => x.Routes).LoadAsync(token);
        if (!profile.IsActive || profile.ModelName != part.WorkOrderRecord!.Model || profile.ProcessType != part.ProcessType ||
            string.IsNullOrWhiteSpace(part.PartNo) || string.IsNullOrWhiteSpace(part.PartName))
            throw new ModelProfileException("Result does not match this active profile.", 409);
        if (twin)
        {
            var split = allowed.Any(x => x.Group is "ROTOR_BALANCE_F" or "ROTOR_BALANCE_R");
            var expected = split ? (kind == RotorPartKind.Front ? "ROTOR_BALANCE_F" : "ROTOR_BALANCE_R") : "ROTOR_BALANCE";
            if (split && station.Group != expected) throw new ModelProfileException($"Select {expected} for this part.", 409);
        }
        else if (!profile.Routes.Any(x => x.GroupName == station.Group))
            throw new ModelProfileException("Select the saved group for this profile.", 409);
        var route = profile.Routes.SingleOrDefault(x => x.LineName == station.Line && x.PartNoCondition == part.PartNo)
            ?? profile.Routes.FirstOrDefault(x => x.GroupName == station.Group && x.LineName == null && x.PartNoCondition == null);
        if (route == null)
        {
            route = new ModelProfileRoute();
            profile.Routes.Add(route);
        }
        route.GroupName = station.Group;
        route.LineName = station.Line;
        route.SectionName = station.Section;
        route.StationName = station.Station;
        route.PartNoCondition = part.PartNo;
        route.PartNameCondition = part.PartName;
        if (twin && profile.Routes.Where(x => x.IsActive && x.LineName == station.Line && x.BalanceType == "Twin")
            .Select(x => RotorPartRules.Classify(x.PartNameCondition)).Distinct().Count() < 2)
        {
            profile.Status = "INCOMPLETE";
            profile.ConfirmedAt = null;
            profile.ConfirmedBy = null;
        }
        profile.UpdatedAt = timeProvider.GetUtcNow();
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return profile;
    }

    public async Task<MesTrialStation[]> TrialStationsAsync(long id, CancellationToken token, bool configuring = false)
    {
        var available = await LineStationsAsync(id, token);
        var part = await db.ProductionResultEvents.AsNoTracking().Where(x => x.Id == id)
            .Include(x => x.WorkOrderRecord).SingleAsync(token);
        var side = RotorPartRules.Classify(await RotorPartLookup.EffectiveAsync(db, part, token));
        if (part.ProcessType == ProductionProcesses.ActiveBalance && side is (RotorPartKind.Front or RotorPartKind.Rear))
        {
            var split = available.Any(x => x.Group is "ROTOR_BALANCE_F" or "ROTOR_BALANCE_R");
            var group = split ? (side == RotorPartKind.Front ? "ROTOR_BALANCE_F" : "ROTOR_BALANCE_R") : "ROTOR_BALANCE";
            if (split) available = available.Where(x => x.Group == group).ToArray();
        }
        if (configuring) return available;
        var routes = await db.ModelProfileRoutes.AsNoTracking().Where(x => x.ModelProfile!.ModelName == part.WorkOrderRecord!.Model &&
            x.ModelProfile.ProcessType == part.ProcessType && x.ModelProfile.Status == "CONFIRMED" &&
            x.IsActive && x.LineName == part.LineName && x.PartNoCondition == part.PartNo && x.StationName != null)
            .Select(x => new MesTrialStation(x.LineName!, x.SectionName!,
                x.GroupNameFallback ?? x.MesGroup!.GroupName, x.StationName!)).ToArrayAsync(token);
        return routes.Length == 0 ? available : available.Intersect(routes).ToArray();
    }

    internal async Task<HashSet<string>> ActiveGroupsAsync(string process, CancellationToken token)
    {
        var groups = await db.MesGroupCatalog.AsNoTracking()
            .Where(x => x.Status == "ACTIVE" && x.ProcessType == process)
            .Select(x => x.GroupName).ToListAsync(token);
        return groups.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task<MesTrialStation[]> LineStationsAsync(long id, CancellationToken token)
    {
        var result = await db.ProductionResultEvents.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.LineName, x.ProcessType }).SingleOrDefaultAsync(token)
            ?? throw new ModelProfileException("Production result not found.", 404);
        if (string.IsNullOrWhiteSpace(result.LineName))
            throw new ModelProfileException("This production result has no line recorded.", 422);
        var session = await sessions.GetLatestActiveAsync(token)
            ?? throw new ModelProfileException("MES login is required to read line info.", 409);
        if (string.IsNullOrWhiteSpace(session.Details.EmployeeId))
            throw new ModelProfileException("The MES session has no employee number.", 422);
        var allowed = await ActiveGroupsAsync(result.ProcessType, token);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"mes/tdc/get-line-info?EmployeeNO={Uri.EscapeDataString(session.Details.EmployeeId)}&LineName={Uri.EscapeDataString(result.LineName)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        try
        {
            using var response = await clients.CreateClient("MesData").SendAsync(request, token);
            if (!response.IsSuccessStatusCode)
                throw new ModelProfileException($"MES line lookup failed (HTTP {(int)response.StatusCode}).", 502);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            var rows = document.RootElement;
            if (rows.ValueKind == JsonValueKind.Object && rows.TryGetProperty("data", out var data)) rows = data;
            if (rows.ValueKind != JsonValueKind.Array && FindLineInfoRows(document.RootElement) is { } lineInfo)
                rows = lineInfo;
            if (rows.ValueKind != JsonValueKind.Array)
                throw new ModelProfileException("MES returned invalid line info.", 502);
            return rows.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object)
                .Select(x => new MesTrialStation(Text(x, "LINE_NAME"), Text(x, "SECTION_NAME"),
                    Text(x, "GROUP_NAME"), Text(x, "STATION_NAME")))
                .Where(x => string.Equals(x.Line, result.LineName, StringComparison.OrdinalIgnoreCase) &&
                    allowed.Contains(x.Group) && x.Section.Length > 0 && x.Station.Length > 0)
                .Distinct().ToArray();
        }
        catch (HttpRequestException) { throw new ModelProfileException("Cannot connect to MES line info.", 502); }
        catch (JsonException) { throw new ModelProfileException("MES returned invalid line info.", 502); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new ModelProfileException("MES line lookup timed out.", 504); }
    }

    public async Task InitializeRotorHistoryAsync(VerifiedRotorHistory input, string actor, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.WorkOrder) || string.IsNullOrWhiteSpace(input.FrontPartNo) ||
            string.IsNullOrWhiteSpace(input.RearPartNo) || input.FrontPartNo == input.RearPartNo)
            throw new ModelProfileException("WO and distinct F/R part numbers are required.", 400);
        var wo = input.WorkOrder.Trim();
        var session = await sessions.GetLatestActiveAsync(token)
            ?? throw new ModelProfileException("MES login required.", 409);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"workorder/{Uri.EscapeDataString(wo)}/detail");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await clients.CreateClient("MesData").SendAsync(request, token);
        if (!response.IsSuccessStatusCode) throw new ModelProfileException($"WO detail returned HTTP {(int)response.StatusCode}.", 502);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var header = document.RootElement;
        if (header.ValueKind == JsonValueKind.Object && header.TryGetProperty("data", out var data)) header = data;
        if (header.ValueKind != JsonValueKind.Object || Int(header, "planQty") is not int total || total <= 0)
            throw new ModelProfileException("Needs review: WO header planQty could not be verified.", 422);
        var parts = header.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Array)
            .SelectMany(x => x.Value.EnumerateArray()).Where(x => x.ValueKind == JsonValueKind.Object).ToArray();
        int PartPlan(string part, RotorPartKind side)
        {
            var matches = parts.Where(x => Text(x, "partNo") == part && RotorPartRules.Classify(Text(x, "itemName")) == side).ToArray();
            if (matches.Length != 1 || Int(matches[0], "planQty") is not int qty || qty <= 0)
                throw new ModelProfileException($"Needs review: could not verify planQty for {part}.", 422);
            return qty;
        }
        await new RotorQuotaService(db).InitializeAsync(input with { WorkOrder = wo }, total,
            PartPlan(input.FrontPartNo, RotorPartKind.Front), PartPlan(input.RearPartNo, RotorPartKind.Rear), actor, token);
    }

    internal async Task<RotorMonitor.Api.Contracts.MesTestDataRow[]> ReadTestHistoryAsync(
        string workOrder, DateTimeOffset start, CancellationToken token)
    {
        var session = await sessions.GetLatestActiveAsync(token)
            ?? throw new ModelProfileException("Connect to MES to read delivery history.", 503);

        string PlantTime(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd HH:mm:ss",
            System.Globalization.CultureInfo.InvariantCulture);
        using var request = new HttpRequestMessage(HttpMethod.Post, "mes/get-test-data")
        {
            Content = JsonContent.Create(new { moList = new[] { workOrder }, finalFlag = false,
                from = PlantTime(start.AddDays(-1)), to = PlantTime(timeProvider.GetUtcNow()), session = session.LoginResponse })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        const string endpoint = "MES /mes/get-test-data";
        try
        {
            using var response = await clients.CreateClient("MesData").SendAsync(request, token);
            var status = $"{endpoint} HTTP {(int)response.StatusCode}";
            JsonDocument document;
            try { document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token); }
            catch (JsonException) { throw new ModelProfileException($"{status}: empty or invalid JSON response.", 502); }
            using var json = document;
            var root = json.RootElement;
            if (!response.IsSuccessStatusCode || root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True ||
                !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new ModelProfileException($"{status}: {HistoryError(root)}", 502);
            RotorMonitor.Api.Contracts.MesTestDataRow[] rows;
            try { rows = data.Deserialize<RotorMonitor.Api.Contracts.MesTestDataRow[]>()!; }
            catch (JsonException) { throw new ModelProfileException($"{status}: invalid history row format.", 502); }
            if (rows.Any(row => row == null || string.IsNullOrWhiteSpace(row.WorkOrder)))
                throw new ModelProfileException($"{status}: history contains a missing MO_NUMBER.", 502);
            return rows.Where(row => string.Equals(row.WorkOrder?.Trim(), workOrder, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new ModelProfileException($"{endpoint} timed out.", 504);
        }
        catch (HttpRequestException ex)
        {
            throw new ModelProfileException($"{endpoint}: {ex.HttpRequestError}.", 502);
        }
    }

    private static string HistoryError(JsonElement root)
    {
        // Do not expose raw responses, headers, session data or stack traces.
        if (root.ValueKind == JsonValueKind.Object)
            foreach (var key in new[] { "error", "message", "description", "detail", "title" })
            {
                if (!root.TryGetProperty(key, out var field)) continue;
                if (field.ValueKind == JsonValueKind.Object) return HistoryError(field);
                if (field.ValueKind != JsonValueKind.String) continue;
                var message = field.GetString()?.Trim();
                if (string.IsNullOrWhiteSpace(message)) continue;
                if (System.Text.RegularExpressions.Regex.IsMatch(message,
                    @"(?i)bearer|password|secret|cookie|session|token|authorization|api[_-]?key|eyJ|[A-Za-z0-9_+=/-]{40,}|[<>\r\n]"))
                    return "Sensitive error details withheld.";
                return message[..Math.Min(message.Length, 240)];
            }
        return "History request failed or response data is missing.";
    }

    private sealed record RotorCatalogPart(string? PartNo, string? PartName);

    public sealed record RotorHistory(string? frontPart, string? rearPart, HashSet<string> front,
        HashSet<string> rear, HashSet<string> unresolved, Dictionary<string,string> reasons)
    {
        public string? Blocker()
        {
            var conflicts = unresolved.Where(code => reasons[code] == "conflicting F/R evidence").ToArray();
            return conflicts.Length == 0 ? null :
                $"Shared Twin history contains conflicting F/R evidence. MES /mes/get-test-data: {conflicts.Length} conflicts. " +
                string.Join("; ", conflicts.Take(5));
        }
    }

    public async Task<RotorHistory> ReadRotorHistoryAsync(string workOrder, CancellationToken token)
    {
        var wo = await db.WorkOrders.AsNoTracking().SingleOrDefaultAsync(x => x.WorkOrderNumber == workOrder, token)
            ?? throw new ModelProfileException("WO was not found.", 404);
        var rows = await ReadTestHistoryAsync(workOrder, wo.FirstResultAt ?? wo.CreatedAt, token);
        return await AnalyzeRotorHistoryAsync(wo, rows, token);
    }

    internal async Task<RotorHistory> AnalyzeRotorHistoryAsync(WorkOrder wo,
        RotorMonitor.Api.Contracts.MesTestDataRow[] rows, CancellationToken token)
    {
        var results = await db.ProductionResultEvents.AsNoTracking().Where(x => x.WorkOrderRefId == wo.Id &&
            x.ProcessType == ProductionProcesses.ActiveBalance).Select(x => new { x.SerialNumber, x.PartName, x.PartNo }).Distinct().ToListAsync(token);
        // A part number can identify an older barcode when its local result was purged.
        var catalog = await RotorPartLookup.LoadAsync(db, wo.Id, token);
        string? Resolve(string? number, string? fallback) =>
            catalog.TryGetValue(number?.Trim() ?? "", out var name) ? name : fallback;
        var byPart = results.Select(x => new RotorCatalogPart(x.PartNo, Resolve(x.PartNo, x.PartName)))
            .Concat(catalog.Select(x => new RotorCatalogPart(x.Key, x.Value))).Where(x => !string.IsNullOrWhiteSpace(x.PartNo))
            .ToLookup(x => x.PartNo!.Trim(), x => RotorPartRules.Classify(x.PartName), StringComparer.OrdinalIgnoreCase);
        var byBarcode = results.ToLookup(x => x.SerialNumber.Trim(), StringComparer.OrdinalIgnoreCase);
        var front = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rear = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unresolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var balanceGroups = await ActiveGroupsAsync(ProductionProcesses.ActiveBalance, token);
        // Retired balance groups can still consume historical quota. Never use this set for routing.
        balanceGroups.UnionWith(["ROTOR_BALANCE", "ROTOR_BALANCE_F", "ROTOR_BALANCE_R", "BALANCING"]);
        var reasons = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var evidenceByBarcode = new Dictionary<string, HashSet<RotorPartKind>>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows.Where(x => balanceGroups.Contains(x.GroupName?.Trim() ?? "")))
        {
            var code = row.SerialNumber?.Trim();
            if (string.IsNullOrWhiteSpace(code)) throw new ModelProfileException("Needs review: MES history contains a missing barcode.", 422);
            var side = row.GroupName!.Trim().ToUpperInvariant() switch
            {
                "ROTOR_BALANCE_F" => RotorPartKind.Front,
                "ROTOR_BALANCE_R" => RotorPartKind.Rear,
                _ => RotorPartKind.Unknown
            };
            var local = byBarcode[code].SelectMany(x => byPart[x.PartNo?.Trim() ?? ""]
                .Append(RotorPartRules.Classify(Resolve(x.PartNo, x.PartName))));
            var evidence = local.Append(side).Concat(byPart[row.PartNo?.Trim() ?? ""])
                .Where(x => x is RotorPartKind.Front or RotorPartKind.Rear).Distinct().ToArray();
            if (!evidenceByBarcode.TryGetValue(code, out var sides)) evidenceByBarcode[code] = sides = [];
            sides.UnionWith(evidence);
        }
        foreach (var (code, sides) in evidenceByBarcode)
        {
            var side = sides.Count == 1 ? sides.Single() : RotorPartKind.Unknown;
            if (side == RotorPartKind.Front) front.Add(code);
            else if (side == RotorPartKind.Rear) rear.Add(code);
            else
            {
                unresolved.Add(code);
                reasons[code] = sides.Count > 1 ? "conflicting F/R evidence" :
                    byBarcode.Contains(code) ? "local part and MES part cannot identify F/R" :
                    "no local barcode match or usable MES part";
            }
        }
        unresolved.UnionWith(front.Intersect(rear, StringComparer.OrdinalIgnoreCase).ToArray());
        front.ExceptWith(unresolved);
        rear.ExceptWith(unresolved);
        string? Part(RotorPartKind side)
        {
            var parts = results.Where(x => RotorPartRules.Classify(Resolve(x.PartNo, x.PartName)) == side).Select(x => x.PartNo)
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
            return parts.Length == 1 ? parts[0] : null;
        }
        return new(Part(RotorPartKind.Front), Part(RotorPartKind.Rear), front, rear, unresolved, reasons);
    }

    public sealed record DeliveryResponse(int? Status, string Body, bool CanRetry);

    private static bool IsLineModelLock(string body)
    {
        // Some MES gateways wrap the message in JSON and escape the separator.
        try
        {
            using var json = JsonDocument.Parse(body);
            body = json.RootElement.ToString();
            if (json.RootElement.ValueKind == JsonValueKind.Object)
                body = string.Join(" ", json.RootElement.EnumerateObject().Select(field => field.Value.ToString()));
        }
        catch (JsonException) { }
        return body.Contains("LINE AND MODEL LOCKED", StringComparison.OrdinalIgnoreCase)
            && body.Contains("Rule of group accumulative failure triggered", StringComparison.OrdinalIgnoreCase);
    }

    public static string DeliveryState(DeliveryResponse reply)
    {
        if (reply.Status != null && IsLineModelLock(reply.Body)) return "WAITING_MES_UNLOCK";
        if (reply.CanRetry || IsWorkOrderFull(reply.Body) ||
            reply.Body.Contains("Target Reached (Full)", StringComparison.OrdinalIgnoreCase) ||
            reply.Body.Contains("Work Order Full", StringComparison.OrdinalIgnoreCase)) return "MES_FULL";
        if (reply.Status != null && reply.Body.Contains("MO IS NOT INLINE OR CLOSED", StringComparison.OrdinalIgnoreCase))
            return "WAITING_MES_UNLOCK";
        if (reply.Status != 200) return "UNVERIFIED";
        try
        {
            using var json = JsonDocument.Parse(reply.Body);
            if (json.RootElement.ValueKind == JsonValueKind.Object && Text(json.RootElement,"result") == "OK" &&
                Text(json.RootElement,"description") is "OK" or "N/A") return "SENT";
        }
        catch (JsonException) { }
        return "UNVERIFIED";
    }

    public async Task<object> SendManualAsync(long id, MesTrialStation[] stations, CancellationToken token)
    {
        var result = await db.ProductionResultEvents.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { Wo = x.WorkOrderRecord!.WorkOrderNumber, x.ProcessType }).SingleOrDefaultAsync(token)
            ?? throw new ModelProfileException("Production result not found.", 404);
        var key = $"mes-delivery:{result.Wo}:{result.ProcessType}";
        await db.Database.OpenConnectionAsync(token);
        var locked = false;
        try
        {
            locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock(hashtextextended({key},0)) AS \"Value\"").SingleAsync(token);
            if (!locked) throw new ModelProfileException("This WO is being processed. Wait for the current delivery to finish.", 409);
            await WorkOrderDeliveryPlanService.EnsureManualSendAllowedAsync(db, id, token);
            var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_delivery SET state=mes_delivery_state_code('SENDING'),detail=NULL,attempts=attempts+1,updated_at=now()
                WHERE result_id={id} AND result<>{ProductionResultValueConverter.ToCode("NG")} AND state IN (mes_delivery_state_code('QUEUED'),mes_delivery_state_code('WO_FULL'),mes_delivery_state_code('NEEDS_REVIEW'),mes_delivery_state_code('WAITING_PROFILE'))
                """, token);
            if (claimed != 1) throw new ModelProfileException("This result cannot be sent in its current delivery state.", 409);
            WorkOrderDeliveryPlanService.Outcome outcome;
            try { outcome = await new WorkOrderDeliveryPlanService(db, this).ProcessAsync(id, false, token, stations); }
            catch (ModelProfileException ex)
            {
                var pending = await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM mes_wo_attempt WHERE result_id={id} AND state IN (mes_attempt_state_code('VERIFYING'),mes_attempt_state_code('ACCEPTED'))) AS \"Value\"").SingleAsync(CancellationToken.None);
                outcome = new(pending ? "VERIFYING_GROUP" : "NEEDS_REVIEW", ex.Message);
            }
            catch (Exception) { outcome = new("UNVERIFIED", "Delivery was interrupted. Verify the recorded attempt before retrying."); }
            if (!outcome.Persisted) await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_delivery SET state=mes_delivery_state_code({outcome.State}),detail={outcome.Detail},
                    destination=COALESCE({outcome.Destination}::jsonb,destination),updated_at=now() WHERE result_id={id}
                """, CancellationToken.None);
            var reply = await db.Database.SqlQuery<ManualAttemptReply>($"""
                SELECT http_status AS "Status",response AS "Body" FROM mes_wo_attempt
                WHERE result_id={id} ORDER BY id DESC LIMIT 1
                """).SingleOrDefaultAsync(token);
            return new { status = reply?.Status, body = reply?.Body ?? outcome.Detail,
                state = outcome.State, detail = outcome.Detail, canRetry = outcome.State == "WO_FULL" };
        }
        finally
        {
            if (locked) await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock(hashtextextended({key},0))", CancellationToken.None);
            await db.Database.CloseConnectionAsync();
        }
    }

    private sealed record ManualAttemptReply(int? Status, string? Body);

    internal const string MissingRecommendationPrefix = "MES returned no recommendation for part ";
    internal const string UnusableRecommendationPrefix = "MES did not return one usable requiredQty for part ";

    public async Task<object> PartTargetsAsync(string wo, IReadOnlyCollection<string> partNos, CancellationToken token,
        AuthenticationHeaderValue? authorization = null)
    {
        if (authorization is null)
        {
            var session = await sessions.GetLatestActiveAsync(token)
                ?? throw new ModelProfileException("Sign in to load part targets.", 409);
            authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        }
        wo = wo.Trim();
        var parts = partNos.Select(part => part.Trim()).Where(part => part.Length > 0).Distinct(StringComparer.Ordinal);
        using var client = clients.CreateClient("MesData");
        var targets = new Dictionary<string, int>();
        var missing = new List<string>();
        foreach (var part in parts)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"workorder/workorders/recommend/{Uri.EscapeDataString(part)}");
            request.Headers.Authorization = authorization;
            using var response = await client.SendAsync(request, token);
            if (!response.IsSuccessStatusCode)
                throw new ModelProfileException($"Work order recommendations returned HTTP {(int)response.StatusCode} for part {part}.", 502);

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new ModelProfileException($"Work order recommendations did not return an array for part {part}.", 502);
            var quantities = document.RootElement.EnumerateArray()
                .Where(row => row.ValueKind == JsonValueKind.Object &&
                    string.Equals(Text(row, "workOrderNo").Trim(), wo, StringComparison.OrdinalIgnoreCase))
                .Select(row => Int(row, "requiredQty"))
                .Distinct().ToArray();
            if (quantities.Length == 1 && quantities[0] is int quantity && quantity >= 0)
                targets.Add(part, quantity);
            else if (quantities.Length == 0)
                missing.Add($"{MissingRecommendationPrefix}{part} on WO {wo}.");
            else
                missing.Add($"{UnusableRecommendationPrefix}{part} on WO {wo}.");
        }
        if (targets.Count == 0 && missing.Count > 0)
            throw new ModelProfileException(string.Join(" ", missing), 422)
            { RecommendationTargetUnavailable = true };
        return targets;
    }

    public async Task<DeliveryResponse> SendTrialAsync(long id, MesTrialStation[] stations, CancellationToken token,
        bool tryNextGroup = false, bool automaticPlan = false)
    {
        var result = await db.ProductionResultEvents.AsNoTracking().Include(x => x.WorkOrderRecord)
            .Include(x => x.BalanceDetails).SingleOrDefaultAsync(x => x.Id == id, token)
            ?? throw new ModelProfileException("Production result not found.", 404);
        if (result.Result == "NG" || result.Disposition != "PRODUCTION")
            throw new ModelProfileException("This production result is excluded from MES delivery.", 422);
        // Automatic-plan stations are already persisted from either a confirmed profile
        // or the catalog-filtered MES line discovery. Re-reading line info here would
        // defeat the profile-first path and can reject a valid saved route before its
        // required post-send history verification.
        var allowed = automaticPlan ? null : await TrialStationsAsync(id, token);
        if (stations.Length == 0 || stations.Distinct().Count() != stations.Length ||
            (allowed != null && stations.Except(allowed).Any()))
            throw new ModelProfileException("Select valid stations from MES line info.", 400);
        var session = await sessions.GetLatestActiveAsync(token)
            ?? throw new ModelProfileException("MES login is required to send a result.", 409);
        var wo = result.WorkOrderRecord!;
        var kind = RotorPartRules.Classify(await RotorPartLookup.EffectiveAsync(db, result, token));
        var sharedTwin = (kind is RotorPartKind.Front or RotorPartKind.Rear) &&
            result.ProcessType == ProductionProcesses.ActiveBalance &&
            stations.Any(x => x.Group is not ("ROTOR_BALANCE_F" or "ROTOR_BALANCE_R"));
        if (sharedTwin && stations.Length != 1)
            throw new ModelProfileException("Select one shared station for this twin part.", 400);
        var quota = new RotorQuotaService(db);
        var routingData = stations.Select(station =>
        {
            string[] fields = [result.SerialNumber, wo.WorkOrderNumber, wo.Model, station.Line,
                station.Section, station.Group, station.Station, "", result.Result, session.Details.EmployeeId, "1"];
            if (fields.Any(field => field.Contains('}')))
                throw new ModelProfileException("A routing field contains the MES delimiter.", 422);
            return string.Join('}', fields);
        }).ToArray();
        var balance = result.BalanceDetails;
        var testData = balance is null ? "" : FormattableString.Invariant(
            $"P1_Mass:{balance.P1Mass};P1_Phase:{balance.P1Phase};P2_Mass:{balance.P2Mass};P2_Phase:{balance.P2Phase};ST_Mass:{balance.StMass};ST_Phase:{balance.StPhase};RPM:{balance.RpmRef};CycleTime:{result.CycleTimeSeconds}");
        var endpoint = configuration["MesArchive:TrialSendUrl"]
            ?? "http://10.204.212.22:5207/api/mes/tdc/typed/no-route";
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { routingData, testData })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);

        var directory = configuration["MesArchive:TrialReceiptDirectory"]
            ?? Path.Combine(environment.ContentRootPath, "App_Data", "mes-trial-receipts");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{result.EventId:N}.json");
        FileStream receipt;
        try { receipt = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException)
        { throw new ModelProfileException("This result already has a send attempt. Check MES before taking further action.", 409); }
        await using (receipt)
        {
            if (receipt.Length > 0)
            {
                string? previousBody = null;
                int? previousStatus = null;
                try
                {
                    using var previous = await JsonDocument.ParseAsync(receipt, cancellationToken: token);
                    previousBody = NullText(previous.RootElement, "body");
                    previousStatus = Int(previous.RootElement, "status");
                }
                catch (JsonException) { }
                var verifiedAbsent = automaticPlan && await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT 1 FROM mes_wo_attempt WHERE result_id={id}
                        AND state=mes_attempt_state_code('REJECTED') AND response={previousBody} AND http_status={previousStatus}) AS "Value"
                    """).SingleAsync(token);
                if (!verifiedAbsent && !IsWorkOrderFull(previousBody) && !(tryNextGroup && previousStatus is int statusCode &&
                    DeliveryState(new(statusCode, previousBody ?? "", false)) != "SENT"))
                    throw new ModelProfileException("This result already has a send attempt. Check MES before taking further action.", 409);
            }
            // Recheck the current catalog even for pre-existing plans and manual retries.
            var activeGroups = await ActiveGroupsAsync(result.ProcessType, token);
            if (stations.Any(x => !activeGroups.Contains(x.Group)))
                throw new ModelProfileException("The destination group is not active in the catalog for this process.", 409);
            if (sharedTwin)
                await quota.ReserveAsync(wo.WorkOrderNumber, result.SerialNumber, kind, token, result.ExtensionNo.HasValue ? result.PartNo : null);
            receipt.SetLength(0);
            receipt.Position = 0;
            await JsonSerializer.SerializeAsync(receipt, new { status = "pending", stations }, cancellationToken: CancellationToken.None);
            await receipt.FlushAsync(CancellationToken.None);
            int? status = null;
            string body;
            try
            {
                using var response = await clients.CreateClient("MesData").SendAsync(request, CancellationToken.None);
                status = (int)response.StatusCode;
                body = await response.Content.ReadAsStringAsync();
            }
            catch (OperationCanceledException) { body = "MES timed out. Delivery could not be verified."; }
            catch (HttpRequestException) { body = "MES connection failed. Delivery could not be verified."; }
            var outcome = new DeliveryResponse(status, body, IsWorkOrderFull(body));
            if (sharedTwin)
            {
                var state = "unknown";
                if (DeliveryState(outcome) is "MES_FULL" or "MES_CLOSED") state = "full";
                else if (DeliveryState(outcome) == "SENT" && !automaticPlan) state = "accepted";
                await quota.FinishAsync(wo.WorkOrderNumber, result.SerialNumber, state);
            }
            receipt.SetLength(0);
            await JsonSerializer.SerializeAsync(receipt, new { status, body, canRetry = outcome.CanRetry }, cancellationToken: CancellationToken.None);
            return outcome;
        }
    }

    private static bool IsWorkOrderFull(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return false;
        try
        {
            using var response = JsonDocument.Parse(body);
            return response.RootElement.ValueKind == JsonValueKind.Object &&
                string.Equals(NullText(response.RootElement, "description"), "MO_HAS_FULL", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException) { return false; }
    }

    private static JsonElement? FindLineInfoRows(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array && value.EnumerateArray().Any(row =>
            row.ValueKind == JsonValueKind.Object &&
            row.TryGetProperty("LINE_NAME", out _) && row.TryGetProperty("STATION_NAME", out _)))
            return value;

        if (value.ValueKind == JsonValueKind.Object)
            foreach (var property in value.EnumerateObject())
                if (FindLineInfoRows(property.Value) is { } rows) return rows;

        return null;
    }

    public sealed record DiscoveredDestination(MesTrialStation[] Stations, bool RequiresTrial);

    public async Task<DiscoveredDestination> DiscoverDestinationAsync(long id, CancellationToken token, string? testedGroup = null)
    {
        var result = await db.ProductionResultEvents.AsNoTracking().Include(x => x.WorkOrderRecord)
            .SingleAsync(x => x.Id == id, token);
        if (string.IsNullOrWhiteSpace(result.PartNo))
            throw new ModelProfileException("Part number is required for automatic routing.", 422);

        var wo = result.WorkOrderRecord!;
        var history = JsonSerializer.SerializeToElement(await DiscoverAsync(wo.WorkOrderNumber, result.ProcessType, token, allowEmpty: true));
        if (Text(history, "modelName") is { Length: > 0 } model &&
            !string.Equals(model, wo.Model, StringComparison.OrdinalIgnoreCase))
            throw new ModelProfileException("The model in MES differs from the local work order.", 409);
        var groups = history.GetProperty("routes").EnumerateArray().Select(x => Text(x, "groupName"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stations = await TrialStationsAsync(id, token, configuring: true);
        var matching = stations.Where(x => groups.Contains(x.Group))
            .DistinctBy(x => x.Group, StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (matching.Length == 0 && testedGroup is null)
        {
            if (groups.Count > 0)
                throw new ModelProfileException(
                    $"MES history contains {string.Join(", ", groups)}, but no matching station was found on line {result.LineName}. Verify the production result line.", 409);
            var candidates = stations.DistinctBy(x => x.Group, StringComparer.OrdinalIgnoreCase).ToArray();
            if (candidates.Length > 0)
                return new(candidates, true);
        }
        if (matching.Length != 1)
            throw new ModelProfileException("MES history and line info must identify one group for this part.", 409);

        var station = matching[0];
        if (testedGroup != null && !string.Equals(testedGroup, station.Group, StringComparison.OrdinalIgnoreCase))
            throw new ModelProfileException("MES history has not confirmed the tested group.", 409);
        var now = timeProvider.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var lockKey = $"mes-profile:{wo.Model.ToUpperInvariant()}:{result.ProcessType}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", token);
        var profile = await db.ModelProfiles.Include(x => x.Routes)
            .SingleOrDefaultAsync(x => x.ModelName == wo.Model && x.ProcessType == result.ProcessType, token);
        if (profile is null)
        {
            profile = new ModelProfile
            {
                ModelName = wo.Model, ProcessType = result.ProcessType, SourceType = "MES_HISTORY",
                SourceWorkOrder = wo.WorkOrderNumber, CreatedAt = now, Status = "CONFIRMED",
                ConfirmedAt = now, ConfirmedBy = "MES_HISTORY"
            };
            db.ModelProfiles.Add(profile);
        }
        if (!profile.IsActive)
            throw new ModelProfileException("This model profile is inactive.", 409);
        var existing = profile.Routes.Where(x => x.IsActive &&
            x.PartNoCondition == result.PartNo && x.LineName == station.Line).ToArray();
        if (existing.Any(x => !string.Equals(x.GroupName, station.Group, StringComparison.OrdinalIgnoreCase) ||
            (x.StationName != null && x.StationName != station.Station)))
            throw new ModelProfileException("MES history conflicts with the saved part destination.", 409);
        var route = existing.SingleOrDefault() ?? new ModelProfileRoute();
        if (existing.Length == 0) profile.Routes.Add(route);
        route.GroupName = station.Group;
        route.LineName = station.Line;
        route.SectionName = station.Section;
        route.StationName = station.Station;
        route.PartNoCondition = result.PartNo;
        route.PartNameCondition = await RotorPartLookup.EffectiveAsync(db, result, token);
        profile.Status = "CONFIRMED";
        profile.ConfirmedAt = now;
        profile.ConfirmedBy = "MES_HISTORY";
        profile.UpdatedAt = now;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new([station], false);
    }

    public async Task<object> DiscoverAsync(string workOrder, string? processType, CancellationToken token, bool allowEmpty = false)
    {
        workOrder = workOrder.Trim();
        if (workOrder.Length == 0) throw new ModelProfileException("Work order is required.", 400);
        var session = await sessions.GetLatestActiveAsync(token)
            ?? throw new ModelProfileException("MES login is required before discovering a profile.", 409);
        using var request = new HttpRequestMessage(HttpMethod.Post, "mes/get-mo-pass-yield")
        {
            Content = JsonContent.Create(new { moList = new[] { workOrder }, session = session.LoginResponse })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        JsonDocument document;
        try
        {
            using var response = await clients.CreateClient("MesData").SendAsync(request, token);
            if (!response.IsSuccessStatusCode)
                throw new ModelProfileException($"MES discovery failed (HTTP {(int)response.StatusCode}).", 502);
            document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
        }
        catch (ModelProfileException) { throw; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new ModelProfileException("MES discovery timed out.", 504); }
        catch (HttpRequestException)
        { throw new ModelProfileException("Cannot connect to MES discovery service.", 502); }
        catch (JsonException)
        { throw new ModelProfileException("MES returned invalid discovery data.", 502); }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ModelProfileException("MES history response must be an object.", 502);
            if (root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False)
                throw new ModelProfileException("MES history query was unsuccessful. Verification will be retried without resending.", 502);
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new ModelProfileException("MES returned no route history for this work order.", 404);
            var rows = data.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object &&
                (Text(x, "mo_NUMBER").Length == 0 || string.Equals(Text(x, "mo_NUMBER"), workOrder, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (allowEmpty && data.GetArrayLength() == 0)
                return new { modelName = "", routes = Array.Empty<object>() };
            var models = rows.Select(x => Text(x, "model_NAME")).Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (models.Length == 0) throw new ModelProfileException("MES history does not contain a model name.", 422);
            if (models.Length > 1) throw new ModelProfileException("MES history contains more than one model for this work order.", 409);
            var catalog = await db.MesGroupCatalog.AsNoTracking().ToDictionaryAsync(x => x.GroupName, StringComparer.OrdinalIgnoreCase, token);
            var requestedProcess = string.IsNullOrWhiteSpace(processType) ? null : ProductionProcesses.Normalize(processType);
            var allRoutes = rows.Select(x => new
                {
                    groupName = Text(x, "group_NAME"), routeCode = NullText(x, "route_CODE"),
                    routeName = NullText(x, "route_NAME"), stepSequence = Int(x, "step_SEQUENCE"),
                    recognized = catalog.TryGetValue(Text(x, "group_NAME"), out var mapping) && mapping.Status == "ACTIVE" &&
                        (requestedProcess is null || mapping.ProcessType == requestedProcess),
                    mappingStatus = catalog.TryGetValue(Text(x, "group_NAME"), out var current) ? current.Status : "UNMAPPED",
                    mappedProcessType = catalog.TryGetValue(Text(x, "group_NAME"), out var mapped) ? mapped.ProcessType : null
                })
                .Where(x => x.groupName.Length > 0)
                .DistinctBy(x => $"{x.groupName}\u001f{x.routeCode}", StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x.stepSequence).ThenBy(x => x.groupName).ToArray();
            var routes = allRoutes.Where(x => x.recognized).ToArray();
            var totals = rows.GroupBy(x => Text(x, "group_NAME"), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => new { pass = g.Max(x => Int(x, "pass_QTY")), fail = g.Max(x => Int(x, "fail_QTY")) }, StringComparer.OrdinalIgnoreCase);
            return new
            {
                workOrder, modelName = models[0],
                modelDescription = rows.Select(x => NullText(x, "model_DESC")).FirstOrDefault(x => x is not null),
                processType = requestedProcess, routes, allRoutes, totals,
                warning = routes.Length == 0 ? "No configured MES group was found for this Work Order. Review the returned routes and map the correct group." : null
            };
        }
    }

    public async Task<ModelProfile> CreateAsync(SaveModelProfileRequest input, string actor, CancellationToken token)
    {
        Validate(input);
        var process = ProductionProcesses.Normalize(input.ProcessType);
        var model = input.ModelName.Trim();
        if (await db.ModelProfiles.AnyAsync(x => x.ModelName.ToUpper() == model.ToUpper() && x.ProcessType == process, token))
            throw new ModelProfileException("A profile for this model and process already exists.", 409);
        var now = timeProvider.GetUtcNow();
        var entity = new ModelProfile
        {
            ModelName = model, ModelDescription = Clean(input.ModelDescription), ProcessType = process,
            Status = input.Routes.Count == 0 ? "INCOMPLETE" : "DRAFT", SourceType = "MES_HISTORY",
            SourceWorkOrder = Clean(input.SourceWorkOrder), CreatedBy = actor, CreatedAt = now, UpdatedAt = now,
            Routes = BuildRoutes(input.Routes)
        };
        db.ModelProfiles.Add(entity);
        await db.SaveChangesAsync(token);
        return entity;
    }

    public async Task<ModelProfile> UpdateAsync(long id, SaveModelProfileRequest input, string actor, CancellationToken token)
    {
        Validate(input);
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var entity = await db.ModelProfiles.FromSqlInterpolated($"SELECT * FROM model_profiles WHERE \"Id\"={id} FOR UPDATE")
            .Include(x => x.Routes).SingleOrDefaultAsync(token)
            ?? throw new ModelProfileException("Model profile was not found.", 404);
        var process = ProductionProcesses.Normalize(input.ProcessType);
        var model = input.ModelName.Trim();
        if (await db.ModelProfiles.AnyAsync(x => x.Id != id && x.ModelName.ToUpper() == model.ToUpper() && x.ProcessType == process, token))
            throw new ModelProfileException("A profile for this model and process already exists.", 409);
        entity.ModelName = model;
        entity.ModelDescription = Clean(input.ModelDescription);
        entity.ProcessType = process;
        entity.SourceWorkOrder = Clean(input.SourceWorkOrder);
        if (entity.IsActive)
            entity.Status = entity.Status == "CONFIRMED" || input.Routes.Count > 0 ? "DRAFT" : "INCOMPLETE";
        entity.ConfirmedAt = null;
        entity.ConfirmedBy = null;
        entity.UpdatedAt = timeProvider.GetUtcNow();
        db.ModelProfileRoutes.RemoveRange(entity.Routes);
        entity.Routes = BuildRoutes(input.Routes);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return entity;
    }

    public async Task<ModelProfile> SetStatusAsync(long id, string status, string actor, CancellationToken token)
    {
        var entity = await db.ModelProfiles.Include(x => x.Routes).SingleOrDefaultAsync(x => x.Id == id, token)
            ?? throw new ModelProfileException("Model profile was not found.", 404);
        var now = timeProvider.GetUtcNow();
        if (status == "CONFIRMED")
        {
            var routes = entity.Routes.Where(x => x.IsActive).ToArray();
            if (!entity.IsActive || routes.Length == 0)
                throw new ModelProfileException("The profile needs an active destination.", 409);
            foreach (var line in routes.Where(x => x.BalanceType == "Twin").GroupBy(x => x.LineName))
            {
                if (line.Select(x => RotorPartRules.Classify(x.PartNameCondition)).Distinct().Count() != 2)
                    throw new ModelProfileException("Needs review: complete both F and R destinations for this line.", 409);
            }
            entity.Status = "CONFIRMED"; entity.ConfirmedBy = actor; entity.ConfirmedAt = now;
        }
        else if (status == "INACTIVE")
        { entity.Status = "INACTIVE"; }
        else throw new ModelProfileException("Unsupported profile status.", 400);
        entity.UpdatedAt = now;
        await db.SaveChangesAsync(token);
        return entity;
    }

    private static void Validate(SaveModelProfileRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.ModelName)) throw new ModelProfileException("Model name is required.", 400);
        if (!ProductionProcesses.All.Contains(ProductionProcesses.Normalize(input.ProcessType)))
            throw new ModelProfileException("Unsupported process type.", 400);
        if (input.Routes.Any(x => string.IsNullOrWhiteSpace(x.GroupName)))
            throw new ModelProfileException("Every route must have a group name.", 400);
        if (input.Routes.GroupBy(x => $"{x.GroupName.Trim()}\u001f{x.PartNoCondition?.Trim()}\u001f{x.LineName?.Trim()}", StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1))
            throw new ModelProfileException("Duplicate group and route entries are not allowed.", 400);
    }
    private static List<ModelProfileRoute> BuildRoutes(IEnumerable<ModelProfileRouteInput> routes) => routes.Select(x => new ModelProfileRoute
    { GroupName = x.GroupName.Trim().ToUpperInvariant(), RouteCode = Clean(x.RouteCode), RouteName = Clean(x.RouteName),
      StepSequence = x.StepSequence, PartNoCondition = Clean(x.PartNoCondition), PartNameCondition = Clean(x.PartNameCondition),
      LineName = Clean(x.LineName), SectionName = Clean(x.SectionName), StationName = Clean(x.StationName), IsActive = x.IsActive }).ToList();
    private static string Text(JsonElement item, string name) => NullText(item, name) ?? "";
    private static string? NullText(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? Clean(value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString()) : null;
    private static int? Int(JsonElement item, string name) => item.TryGetProperty(name, out var value) && int.TryParse(value.ToString(), out var number) ? number : null;
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class ModelProfileException(string message, int statusCode) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    internal bool RecommendationTargetUnavailable { get; init; }
}
