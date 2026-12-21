# Read only. Run from any directory to see the newest report for each check.
$work = Join-Path $PSScriptRoot '../.tmp'
$mesLogs = Get-ChildItem -Path (Join-Path $work 'mes-soak*/outage-*.jsonl') -File -ErrorAction SilentlyContinue
foreach ($pattern in 'browser-soak-*.jsonl','outage-*.jsonl','dbsoak/bin/Debug/net9.0/database-*.jsonl') {
    $logs = if ($pattern -like 'outage*') { $mesLogs } else { Get-ChildItem -Path (Join-Path $work $pattern) -File -ErrorAction SilentlyContinue }
    $log = $logs |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if (!$log) { Write-Warning "No report matching $pattern"; continue }
    $entries = @(Get-Content -LiteralPath $log.FullName | ForEach-Object {
        try { ConvertFrom-Json -InputObject $_ -ErrorAction Stop } catch { Write-Warning 'Partial sample' }
    })
    if (!$entries.Count) { Write-Warning 'No complete samples'; continue }
    $latest = $entries[-1]
    # Both fixtures sample about once a minute. A gap invalidates continuity
    # even after the process wakes up and starts reporting again.
    $covered = 0.0
    $gaps = 0
    for ($i = 1; $i -lt $entries.Count; $i++) {
        $delta = ([datetimeoffset]$entries[$i].at - [datetimeoffset]$entries[$i-1].at).TotalSeconds
        if ($delta -gt 90 -or $delta -lt 0) { $gaps++ }
        else { $covered += $delta }
    }
    $age = ([datetimeoffset]::UtcNow - [datetimeoffset]$latest.at).TotalSeconds
    $state = if ($latest.result) { $latest.result } else { $latest.stage }
    if ($state -notin 'PASS','FAILED','STOPPED') {
        if ($age -gt 180) { $state = 'STALE' } elseif (!$state) { $state = 'RUNNING' }
    }
    if ($null -ne $latest.activeSeconds) {
        $covered = [double]$latest.activeSeconds
        $gaps = [int]$latest.gaps
        if ($state -eq 'PASS' -and $covered -lt 259200) { $state = 'INCOMPLETE' }
    }
    elseif ($gaps -and $state -notin 'FAILED','STOPPED','STALE') { $state = 'INTERRUPTED' }
    [pscustomobject]@{
        Log = $log.Name
        State = $state
        Mode = if ($null -ne $latest.activeSeconds) { 'Cumulative' } else { 'Continuous' }
        Reconnects = [int]$latest.restarts
        RemainingHours = [math]::Round([math]::Max(0.0,72.0 - $covered / 3600),3)
        Samples = $entries.Count
        VerifiedPieces = $latest.pieces
        MockPosts = $latest.posts
        SampleGaps = $gaps
        CoveredHours = [math]::Round($covered / 3600,3)
        LatestUtc = $latest.at
        ElapsedHours = [math]::Round((([datetimeoffset]$latest.at - [datetimeoffset]$entries[0].at).TotalHours),3)
        HeapMiB = if ($latest.heapMiB) { $latest.heapMiB } else { [math]::Round($latest.heap / 1MB,2) }
        Recovered = [bool]($entries | Where-Object stage -eq 'RECOVERED')
    }
}
