[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][string]$Database,
    [string]$Psql = 'psql',
    [switch]$RemoveSettled
)
$ErrorActionPreference = 'Stop'
$folder = Get-Item -LiteralPath $Directory
if (!$folder.PSIsContainer -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected a local receipt directory.'
}
$query = @'
SELECT replace(e."EventId"::text,'-',''),a.id
FROM mes_receipt_cleanup c
JOIN production_result_events e ON e."Id"=c.result_id AND e."EventId"=c.event_id
JOIN mes_delivery d ON d.result_id=c.result_id
JOIN mes_wo_attempt a ON a.result_id=c.result_id
WHERE d.state=mes_delivery_state_code('SENT') AND a.state=mes_attempt_state_code('ACCEPTED')
AND greatest(c.eligible_since,d.updated_at,a.updated_at)<now()-interval '10 minutes'
AND NOT EXISTS (SELECT FROM mes_wo_attempt x WHERE x.result_id=c.result_id
    AND x.state NOT IN (mes_attempt_state_code('ACCEPTED'),mes_attempt_state_code('REJECTED')))
'@
$rows = $query | & $Psql -X -w -qAt -v ON_ERROR_STOP=1 -d $Database
if ($LASTEXITCODE -ne 0) { throw 'Receipt audit failed. No files removed.' }
$accepted = @{}
foreach ($line in $rows) {
    if ($line -notmatch '^([a-f0-9]{32})[|]([0-9]+)$') {throw 'Unexpected audit output.'}
    $accepted[$Matches[1]] = $Matches[2]
}
$cutoff = [datetime]::UtcNow.AddMinutes(-10)
foreach ($file in Get-ChildItem -LiteralPath $folder.FullName -File -Filter '*.json') {
    $state = 'Review'
    if ($file.Name -match '^([a-f0-9]{32})(?:[.]split-([0-9]+)(?:-[0-9]+)?)?[.]json$' -and
        $accepted.ContainsKey($Matches[1]) -and (!$Matches[2] -or $accepted[$Matches[1]] -eq $Matches[2]) -and
        $file.LastWriteTimeUtc -lt $cutoff -and !($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        $state = 'Settled'
        if ($RemoveSettled -and $PSCmdlet.ShouldProcess($file.FullName,'Remove settled legacy receipt')) {
            Remove-Item -LiteralPath $file.FullName
            $state = 'Removed'
        }
    }
    [pscustomobject]@{File=$file.Name; Status=$state}
}
