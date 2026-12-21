using System.Collections.Concurrent;
using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.MES.Services;

// Multiplex WO leases on one PostgreSQL session per pool. The mutex only covers
// session commands. No worker DbContext connection is pinned during MES calls.
// PostgreSQL session locks are reentrant, so never acquire a key twice locally.
internal sealed class DeliveryLease : IAsyncDisposable
{
    private sealed class Coordinator
    {
        internal readonly SemaphoreSlim Gate = new(1);
        internal readonly Dictionary<string, DeliveryLease> Owners = new(StringComparer.Ordinal);
        internal NpgsqlConnection? Session;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RotorMonitorDbContext, DeliveryLease> Active = new();
    private readonly RotorMonitorDbContext context;
    private static readonly ConcurrentDictionary<string, Coordinator> Pools = new();
    private readonly Coordinator pool;
    private readonly string key;
    private readonly CancellationTokenSource deadline;
    private readonly NpgsqlConnection session;

    private DeliveryLease(RotorMonitorDbContext context, Coordinator pool, string key, NpgsqlConnection session, CancellationToken token)
    {
        this.context = context;
        this.pool = pool;
        this.key = key;
        this.session = session;
        deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
    }

    public CancellationToken Token => deadline.Token;

    public static async Task<DeliveryLease?> TryAcquireAsync(RotorMonitorDbContext db, string key, CancellationToken token)
    {
        var source = (NpgsqlConnection)db.Database.GetDbConnection();
        var pool = Pools.GetOrAdd(source.DataSource + "/" + source.Database + "/" + source.UserName,
            static _ => new Coordinator());
        await pool.Gate.WaitAsync(token);
        try
        {
            if (pool.Owners.ContainsKey(key)) return null;
            if (pool.Session == null)
            {
                var session = (NpgsqlConnection)((ICloneable)source).Clone();
                try { await session.OpenAsync(token); }
                catch { await session.DisposeAsync(); throw; }
                pool.Session = session;
            }
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended($1,0))",pool.Session);
            command.Parameters.AddWithValue(key);
            // Do not cancel a lock operation between acquisition and registration.
            if (await command.ExecuteScalarAsync(CancellationToken.None) is not true) return null;
            var lease = new DeliveryLease(db, pool, key, pool.Session, token);
            Active.Add(db, lease);
            pool.Owners.Add(key, lease);
            return lease;
        }
        catch
        {
            await InvalidateAsync(pool);
            throw;
        }
        finally
        {
            try { if (pool.Owners.Count == 0) await InvalidateAsync(pool); }
            finally { pool.Gate.Release(); }
        }
    }

    private static async Task InvalidateAsync(Coordinator pool)
    {
        var previous = pool.Session;
        pool.Session = null;
        foreach (var owner in pool.Owners.Values) owner.deadline.Cancel();
        if (previous != null) await previous.DisposeAsync();
    }

    internal static async Task ConfirmSendAsync(RotorMonitorDbContext db, string key)
    {
        if (!Active.TryGetValue(db, out var lease) || lease.key != key)
            throw new ModelProfileException("WO lease is not held. No result was sent.", 409);
        await lease.ConfirmAsync();
    }

    public async Task ConfirmAsync()
    {
        await pool.Gate.WaitAsync(Token);
        try
        {
            if (pool.Session != session || session.State != ConnectionState.Open ||
                !pool.Owners.TryGetValue(key,out var owner) || owner != this)
                throw new OperationCanceledException("MES delivery lease lost.");
            await using var command = new NpgsqlCommand("SELECT 1", session);
            await command.ExecuteScalarAsync(CancellationToken.None);
            Token.ThrowIfCancellationRequested();
        }
        finally { pool.Gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await pool.Gate.WaitAsync();
        try
        {
            if (!pool.Owners.TryGetValue(key,out var owner) || owner != this) return;
            pool.Owners.Remove(key);
            Active.Remove(context);
            if (pool.Session != session) return;
            await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtextextended($1,0))",session);
            cmd.Parameters.AddWithValue(key);
            if (await cmd.ExecuteScalarAsync() is not true)
                throw new InvalidOperationException("MES lease was no longer held.");
            if (pool.Owners.Count == 0) await InvalidateAsync(pool);
        }
        catch
        {
            await InvalidateAsync(pool);
            throw;
        }
        finally
        {
            deadline.Dispose();
            pool.Gate.Release();
        }
    }
}
