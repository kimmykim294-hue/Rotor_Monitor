using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Extensions;

namespace RotorMonitor.Api.Endpoints;

public static class MachineAppSettingsEndpoints
{
    private const int MaxSettingsBytes = 64 * 1024;
    private static readonly string[] StringFields = ["username", "password", "empid", "CLOSEPassword", "NGPassword"];
    private static readonly string[] PermissionFields = ["Role_PERMISSION", "Admin_PERMISSION"];
    private static readonly string[] ApiGroups = ["AUTH_API", "WORKORDER_YIELD_API", "MES_ROUTING_API", "RESULT_MONITORING_API"];

    public static void MapMachineAppSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/machine-settings", GetAsync).AllowAnonymous()
            .WithTags("Machine settings").WithSummary("Read the shared machine application settings");
        endpoints.MapPut("/admin/machine-settings", PutAsync)
            .RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireAssertion(
                context => AdminAccess.IsAdmin(context.User)))
            .Accepts<JsonElement>("application/json")
            .WithMetadata(new RequestSizeLimitAttribute(MaxSettingsBytes))
            .WithTags("Machine settings").WithSummary("Publish a version of the shared machine application settings");
    }

    private static async Task<IResult> GetAsync(HttpContext context, RotorMonitorDbContext db, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<SettingsRow>($"""
            SELECT settings::text AS "Document", revision AS "Revision"
            FROM machine_app_settings WHERE id = 1
            """).SingleOrDefaultAsync(ct);
        context.Response.Headers.CacheControl = "private, no-cache";
        if (row is null)
            return Results.NotFound(new { code = "MACHINE_SETTINGS_UNPUBLISHED", error = "Machine settings have not been published." });

        var etag = RevisionTag(row.Revision);
        context.Response.GetTypedHeaders().ETag = etag;
        if (context.Request.GetTypedHeaders().IfNoneMatch.Any(tag =>
            tag.Equals(EntityTagHeaderValue.Any) || tag.Compare(etag, useStrongComparison: false)))
            return Results.StatusCode(StatusCodes.Status304NotModified);

        return Results.Content(row.Document, "application/json", Encoding.UTF8);
    }

    private static async Task<IResult> PutAsync(
        [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromHeader(Name = "If-None-Match")] string? ifNoneMatch, HttpContext context,
        RotorMonitorDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (ifMatch is null && ifNoneMatch is null)
            return Results.Problem("Send If-Match with the current ETag, or If-None-Match: * to publish the first version.",
                statusCode: StatusCodes.Status428PreconditionRequired);

        var create = ifMatch is null && ifNoneMatch?.Trim() == "*";
        long revision = 0;
        if (!create && (ifNoneMatch is not null || !EntityTagHeaderValue.TryParse(ifMatch, out var tag) ||
            !TryReadRevision(tag, out revision)))
            return Results.BadRequest(new { error = "Send one strong revision ETag or If-None-Match: *." });

        var actor = UserIdentity.Actor(context.User);
        if (actor is null) return Results.Forbid();

        if (!context.Request.HasJsonContentType())
            return Results.Problem("Send settings as application/json.",
                statusCode: StatusCodes.Status415UnsupportedMediaType);

        JsonElement settings;
        try
        {
            settings = await context.Request.ReadFromJsonAsync<JsonElement>(ct);
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "Invalid JSON. Paste the settings object from { to } without quotes around the whole body." });
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        if (settings.ValueKind != JsonValueKind.Object)
            return Results.BadRequest(new { error = "Settings must be a JSON object. Paste it from { to } without quotes around the whole body." });

        var document = settings.GetRawText();
        if (Encoding.UTF8.GetByteCount(document) > MaxSettingsBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var error = Validate(settings);
        if (error is not null) return Results.BadRequest(new { error });

        var now = clock.GetUtcNow();
        // The precondition and the write share a single SQL statement.
        var changed = create
            ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO machine_app_settings (id, settings, revision, updated_at, updated_by)
                VALUES (1, CAST({document} AS jsonb), 1, {now}, {actor})
                ON CONFLICT (id) DO NOTHING
                """, ct)
            : await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE machine_app_settings
                SET settings = CAST({document} AS jsonb), revision = revision + 1,
                    updated_at = {now}, updated_by = {actor}
                WHERE id = 1 AND revision = {revision}
                """, ct);
        if (changed == 0)
            return Results.Problem("The settings version changed. Reload the current settings before saving.",
                statusCode: StatusCodes.Status412PreconditionFailed);

        if (!create) return Results.NoContent();
        context.Response.Headers.Location = "/machine-settings";
        return Results.StatusCode(StatusCodes.Status201Created);
    }

    private static EntityTagHeaderValue RevisionTag(long revision) =>
        new($"\"{revision.ToString(CultureInfo.InvariantCulture)}\"");

    private static bool TryReadRevision(EntityTagHeaderValue tag, out long revision)
    {
        revision = 0;
        var value = tag.Tag.AsSpan();
        return !tag.IsWeak && value.Length >= 3 && long.TryParse(value[1..^1], NumberStyles.None,
            CultureInfo.InvariantCulture, out revision) && revision > 0 &&
            string.Equals(tag.Tag.Value, RevisionTag(revision).Tag.Value, StringComparison.Ordinal);
    }

    private static string? Validate(JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object || HasDuplicateKeys(settings))
            return "Settings must be a JSON object with unique property names.";

        foreach (var field in StringFields)
            if (!settings.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String)
                return $"{field} must be a string.";

        foreach (var field in PermissionFields)
            if (!settings.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.Array ||
                value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(item.GetString())))
                return $"{field} must be an array of non-empty employee ID strings.";

        foreach (var field in ApiGroups)
        {
            if (!settings.TryGetProperty(field, out var api) || api.ValueKind != JsonValueKind.Object ||
                !api.TryGetProperty("BaseURL", out var url) || url.ValueKind != JsonValueKind.String ||
                !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host) ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                return $"{field}.BaseURL must be an absolute HTTP or HTTPS URL without credentials, a query, or a fragment.";

            if (!api.TryGetProperty("Endpoints", out var routes) || routes.ValueKind != JsonValueKind.Object ||
                !routes.EnumerateObject().Any() || routes.EnumerateObject().Any(route =>
                    string.IsNullOrWhiteSpace(route.Name) || route.Value.ValueKind != JsonValueKind.String ||
                    !IsEndpointPath(route.Value.GetString()!)))
                return $"{field}.Endpoints must be an object of relative endpoint paths.";
        }
        return null;
    }

    private static bool IsEndpointPath(string value) =>
        !string.IsNullOrWhiteSpace(value) && value == value.Trim() &&
        !value.StartsWith("//", StringComparison.Ordinal) && !value.Contains('\\') &&
        !value.Split('?', 2)[0].Contains(':') && !value.Any(char.IsControl);

    private static bool HasDuplicateKeys(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray().Any(HasDuplicateKeys);
        if (value.ValueKind != JsonValueKind.Object)
            return false;

        var names = new HashSet<string>(StringComparer.Ordinal);
        return value.EnumerateObject().Any(property => !names.Add(property.Name) || HasDuplicateKeys(property.Value));
    }

    private sealed record SettingsRow(string Document, long Revision);
}
