using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

sealed class QueryProbe:DbCommandInterceptor
{
    public List<(double Milliseconds,string Sql,NpgsqlParameter[] Parameters)> Samples { get; }=[];
    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,CommandExecutedEventData data,DbDataReader result,CancellationToken cancellationToken=default)
    {
        Samples.Add((data.Duration.TotalMilliseconds,command.CommandText,command.Parameters.Cast<NpgsqlParameter>()
            .Select(x=>(NpgsqlParameter)((ICloneable)x).Clone()).ToArray()));
        return ValueTask.FromResult(result);
    }
}
