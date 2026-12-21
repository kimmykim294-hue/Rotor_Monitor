# Use an isolated localhost cluster. Create new databases and never replace them.
param(
    [Parameter(Mandatory)][ValidateRange(1024,65535)][int]$Port,
    [Parameter(Mandatory)][string]$User,
    [string]$Bin = 'C:\Program Files\PostgreSQL\18\bin'
)
$ErrorActionPreference = 'Stop'
$source = 'queue_bench_' + [guid]::NewGuid().ToString('N')
$restore = $source + '_restore'
$dump = Join-Path ([IO.Path]::GetTempPath()) "$source.dump"
$connection = @('-h','127.0.0.1','-p',"$Port",'-U',$User)
Write-Output "Source $source restore $restore backup $dump"
& "$Bin\createdb.exe" @connection $source
if ($LASTEXITCODE) { throw 'Create fixture failed' }
@'
SELECT pg_current_wal_lsn() AS initial_lsn \gset
CREATE TABLE queue_review AS SELECT n AS result_id, now() - (n/10)*interval '1 second' AS received_at,
    (CASE WHEN n%100=0 THEN 1+(n%3) ELSE 8 END)::smallint AS state FROM generate_series(1,20000000) n;
CREATE INDEX queue_review_idx ON queue_review(received_at,result_id) WHERE state IN (1,2,3,4,7);
VACUUM ANALYZE queue_review;
EXPLAIN (ANALYZE,BUFFERS) SELECT result_id FROM queue_review WHERE state IN (1,2,3,4,7)
ORDER BY received_at DESC,result_id DESC OFFSET 1000 LIMIT 10;
SELECT pg_size_pretty(pg_total_relation_size('queue_review')) AS table_size,
    pg_size_pretty(pg_wal_lsn_diff(pg_current_wal_lsn(), :'initial_lsn')) AS cluster_wal_delta;
SHOW autovacuum;
'@ | & "$Bin\psql.exe" @connection -X -v ON_ERROR_STOP=1 -d $source
if ($LASTEXITCODE) { throw 'Load or EXPLAIN failed' }
& "$Bin\pg_dump.exe" @connection -Fc -Z 1 -f $dump $source
if ($LASTEXITCODE) { throw 'Dump failed' }
& "$Bin\createdb.exe" @connection $restore
if ($LASTEXITCODE) { throw 'Create restore database failed' }
& "$Bin\pg_restore.exe" @connection -e -d $restore $dump
if ($LASTEXITCODE) { throw 'Restore failed' }
foreach ($db in @($source,$restore)) {
    $stats = & "$Bin\psql.exe" @connection -X -At -d $db -c 'select count(*),sum(result_id),count(*) filter(where state<>8) from queue_review'
    if ($LASTEXITCODE -or $stats -ne '20000000|200000010000000|200000') { throw "Mismatch in $db" }
}
Write-Output 'PASS: fixture and restored database have matching row counts, ID sums and pending counts.'
