$ErrorActionPreference='Stop'
$helper=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update_slide5.ps1'))
. ([scriptblock]::Create($helper.Substring(0,$helper.IndexOf('$ppt=New-Object'))))

# Copy is verified against the local frontend and backend. Detailed rules and source
# paths are retained in each slide's speaker notes instead of crowding the slide.
$pages=@{
6=@{Chapter='01 / OVERVIEW';Part='1 OF 2';Title='Overview — KPIs, Results & Status';Sub='Production follows the selected period; machine availability stays live.';Items=@(
 @('1','Production KPIs','PASS and FAIL count test attempts, including retests. Total = PASS + FAIL. Pass rate = PASS / Total × 100. Average cycle = total cycle seconds / samples with a cycle value.'),
 @('2','Production Results','Green = PASS attempts; red = FAIL attempts; orange = their total. Today groups results by hour; 7 / 30 days groups by day, in Thailand time.'),
 @('3','Live Machine Status','Green Online; blue Idle; orange Maintenance; purple CALCULATE; red Alarm follow reported status. Grey Offline = explicit OFFLINE, missing heartbeat or heartbeat over 2 minutes old.')
 );Flow='Select Today / 7 / 30 days. Continue on page 7 for callouts 4–6.';Sources='pages/Overview.jsx; components/Dashboard.jsx (ProductionComboChart); Services/DashboardQueryService.cs (ComputeOverviewAsync); utils/machineStatus.js; Domain/MachineStatus.cs';Notes='All KPIs are process-scoped. Yield is zero if PASS+FAIL=0. API cycle average excludes null cycle values; UI displays 0.0 when unavailable. Counts combine hourly retained summaries and daily archived summaries. Fleet total is all registered machines for the selected process. Offline count is total minus fresh recognized status buckets. Donut percentages are rounded count / fleet total. RUN/RUNNING/ONLINE map to Online; STANDBY/IDLE/IDEL to Idle; ERROR/ALARM to Alarm; CALCULAT/CALCULATE to CALCULATE. Production time is Bangkok calendar midnight through now. Operational rejections are excluded. Source code, not the screenshot historical values, defines these rules.'}
7=@{Chapter='01 / OVERVIEW';Part='2 OF 2';Title='Overview — Machine Output & Running WOs';Sub='Continued from page 6 • callouts 4–6 explain the lower dashboard.';Items=@(
 @('4','Output by Machine','Shows up to 5 machines with the newest heartbeats, not the highest output. Bars show their successful output in the selected period. Click a row to open that machine.'),
 @('5','Machine Load','Load = rounded average RPM / 5,000 × 100, capped at 100%. The same 5 machines are used. Colour follows live status; missing RPM displays 0. This is a speed ratio, not uptime or OEE.'),
 @('6','Running Work Orders','Up to 5 ACTIVE WOs below target, newest result first. Actual uses MES PASS when available, otherwise local latest-PASS serials. Progress = Actual / Target; M/C counts current WO assignments.')
 );Flow='Click a machine for its dashboard, or click a WO to open Query by Work Order.';Sources='pages/Overview.jsx (OutputByMachineChart, MachineLoadChart, RunningWorkOrdersChart); Services/DashboardQueryService.cs (GetOverviewMachineRowsAsync, ComputeOverviewAsync); api/rotorApi.js (toMachineCard)';Notes='Machine selection orders LastHeartbeatAt descending, then MachineId, Take(5). Average RPM uses non-null RPM reference samples from retained result events plus archived totals/samples; displayed speed is rounded before load. Output combines hourly and archived daily Output totals. Load is Min(100, Round(displayed average RPM / 5000*100)); not measured utilization. Status remains Online/Offline/Idle/Maintenance/CALCULATE/Alarm, independent of the production period. Running WOs use process Status ACTIVE and (MesPassQty ?? CurrentPassQty) < Target, order LastResultAt descending, Take(5); progress capped at 100, zero if Target<=0. This is current cumulative WO progress, not period-only output. M/C assignments do not require fresh heartbeat or Online status; even a displayed WO may have zero current assignments.'}
8=@{Chapter='02 / MACHINE DIRECTORY';Part='1 OF 2';Title='Machines — Read the Machine Cards';Sub='Choose the Machines tab to inspect registered equipment in the selected process.';Items=@(
 @('1','Machines or Work Orders','Machines lists registered equipment; Work Orders groups current machine assignments by WO. Search and status filters narrow the list. Switching tabs resets the search and filters.'),
 @('2','What Each Card Shows','Machine name, device name (or machine ID), optional location, live status, today average cycle time, output, calibration requests, load and current WO. Click a card to open its details.')
 );Legend=$true;Flow='Device name / machine ID is not an IP address. Continue to page 9 for the WO view.';Sources='pages/Machines.jsx; api/rotorApi.js (toMachineCard); utils/machineStatus.js; Services/DashboardQueryService.cs (GetMachinesAsync, GetMachineRowsAsync); Services/MachineService.cs';Notes='The second line renders deviceName.trim() or machine.id, not an IP field. Location appears only when supplied. Today metrics are requested using utcPeriod(1). Output counts latest PASS serial states in that period; cycle time averages non-null production event cycle values. Calibration requests is the lifetime CALCULATE-entry counter, not today-only; repeated identical status heartbeats count once. Load uses average RPM / 5000 rounded and capped at100 for Balance. Status reason is displayed only for Alarm, Maintenance or CALCULATE when a message exists. 9/12/24/48/100 machines per page. Status colours: green #16865f, grey #8995a5, blue #3b82f6, orange #e79a34, purple #8b5cf6, red #d14343. Offline after missing/stale heartbeat or explicit Offline. Machine lists cover registered equipment, not just the 5 Overview machines.'}
9=@{Chapter='02 / MACHINE DIRECTORY';Part='2 OF 2';Title='Work Orders — Assignments & Group Totals';Sub='Continued from page 8 • switch to Work Orders for callouts 3–6.';Items=@(
 @('3','Switch to Work Orders','Lists distinct WOs currently assigned in machine state for this process. Search by WO, model or machine. An assigned machine may be offline.'),
 @('4','Read the WO Header','Shows WO, model, assigned machine count and status split. Actual is the sum of MES totals for recorded groups; incomplete totals stay Pending rather than showing zero.'),
 @('5','Group Quantity — MES','The group name comes from recorded production. Its quantity is MES PASS for that group, with the last sync time or an error. Expand the group to see its machines.'),
 @('6','Machine Quantity — Local PASS','Rows show machines that produced in this WO/group. Local PASS comes from latest serial results received by this system, credited to that machine; it is separate from the MES group total.')
 );Flow='Expand a group → inspect MES vs Local PASS → click a machine for its dashboard.';Sources='pages/Machines.jsx; components/WorkOrderGroups.jsx; Services/DashboardQueryService.cs (GetWorkOrdersAsync); Services/WorkOrderGroupQuery.cs; Data/WorkOrderGroupProjectionSql.cs';Notes='Corrected the duplicated explanatory number 5 to 6, matching the screenshot. The directory does not filter WorkOrderProcessSummary.Status==ACTIVE; it finds distinct non-null MachineState.CurrentWorkOrder. Therefore assigned WOs can remain visible with offline machines. machineCount/status split describes current assignments. Group machine rows are historical production membership and may differ. GroupTotal.ActualQty is present only when backfill ready, groups exist and all group names/MES values are valid; otherwise null. Known MES sums are shown as partial. Local per-group/machine PASS is a projection keyed by WO/process/group/serial; a later FAIL or transfer can adjust the quantity. Do not equate these with raw test attempts or MES totals.'}
10=@{Chapter='03 / MACHINE DETAILS';Part='1 OF 5';Title='Machine Details — Identity & Production';Sub='From Machines, select a card to open the dashboard for that specific machine.';Items=@(
 @('1','Machine Identity','The heading shows the selected machine name and ID. Back returns to the previous view.'),
 @('2','Machine Location','View the saved physical location. Edit is available to Admin, Rotor_Admin or users granted the location-edit permission; Save updates it for all viewers.'),
 @('3','Status, Context & KPIs','Live status, group/station/line, program version and period output. KPIs show average RPM, attempt-based pass rate, average cycle time and total production attempts.'),
 @('4','Current Production','Shows the assigned WO, model, part, operator, target, actual, status and latest serial/result. Actual prefers MES PASS; otherwise local PASS. This WO total is separate from period output.'),
 @('5','Choose a Detail Tab','Result = attempt counts; Parameter = measurements; CALCULATE / Alarm / Maintenance = status-entry counts. Their calculations are explained on page 11.')
 );Flow='Choose Today / 7 / 30 days for production. Live status and the assigned WO are current.';Sources='pages/MachineDetail.jsx; components/MachineLocation.jsx; Endpoints/MachineEndpoints.cs; Extensions/PermissionClaims.cs; Services/DashboardQueryService.cs (GetMachineSummaryAsync)';Notes='Location limit300 chars; blank clears. Permission rotor.machines.location.edit is checked in frontend /me and API RequireAuthorization; Admin and Rotor_Admin satisfy permissions. It is not Admin-only. Period production output counts SerialLatestResults PASS with machine/process/resultAt in range. Attempt totals count PRODUCTION events; null cycle/RPM values are ignored in averages. Live machine identity derives from selected machine. Current part/serial/result comes from latest retained PRODUCTION result for the assigned WO on this machine, ordered ResultAt then ID; the process WO Actual is MesPassQty ?? CurrentPassQty, so it may aggregate work across machines. CurrentProduction can show a completed WO still assigned; do not describe it as necessarily running. ProgramVersion and operator are machine-state context. Yield=PASS/(PASS+FAIL)*100; zero denominator=>0. Total Run is event count, not output pieces.'}
11=@{Chapter='03 / MACHINE DETAILS';Part='2 OF 5';Title='Machine Details — Charts & Counting Rules';Sub='Continued from page 10 • the five tabs answer different questions.';Items=@(
 @('6','Result — Production Attempts','PASS / FAIL bars count attempts by hour (Today) or day (7 / 30 days). The orange line is PASS + FAIL. Retests are counted; operational rejections are excluded.'),
 @('7','Parameter — Measurement Trend','Choose P1/P2/ST mass or phase, vibration or RPM. Each point is the hourly/daily average of non-null values; the tooltip shows min, max and sample count.'),
 @('8','CALCULATE — Status Entries','Counts transitions into CALCULATE, not completed calibrations. Repeated heartbeats in the same status do not add a new occurrence.'),
 @('9','Alarm — Status Entries','Counts transitions into ALARM/ERROR, not failed pieces. The tab has its own Today / 7 / 30 day filter and lifetime occurrence total.'),
 @('10','Maintenance — Status Entries','Counts transitions into MAINTENANCE, not repair duration. Graphs use recorded history in Thailand time; lifetime totals may include older events absent from the graph.')
 );Flow='Result / Parameter follow the machine period. Each status tab has its own period and Refresh.';Sources='pages/MachineDetail.jsx; components/ProductionResultsChart.jsx; components/ParameterTrendChart.jsx; components/StatusStatistics.jsx; Services/DashboardQueryService.cs (GetParameterTrendAsync, GetProductionOutputAsync); Services/MachineService.cs; Services/StatusStatistics.cs';Notes='Transition condition: updated heartbeat and tracked normalized status differs from previous persisted normalized status; no heartbeat spam counting. CALCULAT alias is accepted. Selected-period charts derive machine_status_events; lifetime values live on Machines (CalibrationRequestCount, AlarmCount, MaintenanceCount). Graph today hourly,7/30 daily, Bangkok midnight and UTC conversions; zero buckets filled. These are occurrence counts, not dwell time, uptime, completed calibration or repairs. Parameter source is PRODUCTION result events with non-null selected field; AVG/MIN/MAX and sample count per bucket; P1/P2/ST mass/phase, Vib1/Vib_p1/Vib2/Vib_p2,RPM_Ref/Max/Min. StatusStatistics has its own days state initialized1, so it does not inherit the main machine days selection.'}
12=@{Chapter='03 / MACHINE DETAILS';Part='3 OF 5';Title='Machine Details — Latest Production Records';Sub='Continued from page 11 • callout 11 is a preview of recent result events.';Items=@(
 @('11','Latest 5 Results in the Selected Period','Yes — these are the selected machine: 5 newest retained production events within the selected Today / 7 / 30 day period, ordered by result time.'),
 @('','Read Each Row','Time, operator, serial, WO, model, shift and PASS / FAIL describe one attempt. A serial may appear again when retested; these rows are not unique output pieces.'),
 @('','Go Deeper','Click a row or its arrow to open that event Result Detail. View Full History opens the searchable Machine Traceability Log shown on page 13.')
 );Flow='Same machine → latest 5 results → View Full History (page 13) or Result Detail (page 14).';Sources='pages/MachineDetail.jsx (machineResults pageSize5); Services/ResultQueryService.cs (GetPagedAsync); components/Dashboard.jsx (LogTable); api/rotorApi.js (toLogRow)';Notes='Events filtered Disposition PRODUCTION, selected machine and from/to; ResultAt descending then numeric ID descending; pageSize5. This is latest by production completion time, not server receipt order. Only retained events appear. Repeated serial attempts remain separate rows. Start Time is currently a dash in toLogRow; End Time is formatted resultAt, so do not invent a measured start/end duration from those two columns. Selected machine history is independent of its current WO. View Full History initializes its own period to Today; it does not automatically retain the dashboard period.'}
13=@{Chapter='03 / MACHINE DETAILS';Part='4 OF 5';Title='Machine History — From Preview to Full Log';Sub='Continued from page 12 • View Full History opens a dedicated searchable result log.';Mode='pair';PairLabels=@('11  Latest 5 results','12  Machine Traceability Log');Items=@(
 @('11','Quick Preview','The dashboard shows only 5 recent retained attempts for its selected period.'),
 @('12','Full History','Choose Today / 7 / 30 days, search an exact serial or WO, and page through 20 results at a time. Retention limits which records are available.')
 );Flow='View Full History opens with Today selected. Choose a wider period when needed.';Sources='pages/MachineDetail.jsx; pages/MachineResultHistory.jsx; Services/ResultQueryService.cs (ApplyFilters, GetPagedAsync)';Notes='Full history is not all-time/all-SN without limits: only retained PRODUCTION events for that machine and its selected period. It initializes days1 independently. PageSize20, newest first, cursor paging. Search is exact equality against serial, machine ID or WO in backend, not substring. UI asks for serial/WO. Clicking a row routes to /balance/record/{eventId}. The screenshot previews the same transition; continuation numbering11/12 is preserved.'}
14=@{Chapter='03 / MACHINE DETAILS';Part='5 OF 5';Title='Result Detail — Inspect One Serial Attempt';Sub='Continued from page 13 • select a result row to inspect the exact event, not just a serial name.';Mode='pair';PairLabels=@('13  Select a result row','14  Balance Result Detail');Items=@(
 @('13','Open the Selected Event','Click a row or arrow in the Machine Traceability Log. The event ID selects the exact attempt, even if that serial was tested more than once.'),
 @('14','Read Identity & Measurements','Shows SN, PASS/FAIL, attempt, machine, WO, operator and time; Balance Planes, Vibration, RPM reference/min/max, cycle time and program version. FAIL details appear when supplied.')
 );Flow='Machine → result history → one result event → Back to the previous view.';Sources='pages/MachineResultHistory.jsx; components/Dashboard.jsx (LogTable); pages/BalanceRecordDetail.jsx; Services/ResultQueryService.cs (GetByEventIdAsync, ToDetail)';Notes='Result details are read by unique EventId, not only SerialNumber. Balance Planes: P1/P2/ST mass and phase; phase units deg; do not invent mass or vibration units. Vibration: Vib1,Vib_p1,Vib2,Vib_p2. RPM: reference, maximum,minimum. CycleTime sec, ProgramVersion. Missing values show a dash / No value supplied, not zero. FAIL panels show code/failed step/message when available. Operational rejection and ARCHIVED_LATE events can be opened separately as evidence, with a banner; they do not contribute to production totals. Local event details may be unavailable once archived/purged.'}
15=@{Chapter='04 / WORK ORDER TRACEABILITY';Part='1 OF 4';Title='Query by Work Order — Compare Processes';Sub='Search once, then compare Balance and Insert for the same WO.';Items=@(
 @('1','Search the WO','Enter the work order number and press Search WO. The page loads separate process summaries for Balance and Insert.'),
 @('2','Active Balance Card','Shows Actual / Target, progress, latest local PASS / FAIL serial counts, latest result time and retention state for Balance.'),
 @('3','Insert Card','Shows the same fields for Insert. No production data means no process summary was found for this WO; it is not the same as zero output.'),
 @('4','Process Actions','View details opens the selected process (5, page 16). Close process is permission-controlled, needs a reason and starts that process retention countdown only.')
 );Flow='Search WO → compare processes → View details (5) → process dashboard on page 16.';Sources='pages/QueryWorkOrder.jsx (WorkOrderOverview, retentionLabel, CloseProcessDialog); Services/DashboardQueryService.cs (GetWorkOrderSummaryAsync); Extensions/PermissionClaims.cs';Notes='Top shared target/model are from the first available process summary. Actual = MesPassQty if present, else CurrentPassQty; CurrentPass/Fail are local latest serial states. Progress capped for rendering. Process states: Active; Completed displays Waiting retention and purge due date; Archived directs detailed records to MES Archive. No summary results in No production data, but a request error can also cause missing data; check UI/API error. Close process appears only canCloseWorkOrderProcess and ACTIVE; permission rotor.workorders.process.close (Admin/Rotor_Admin or explicit grant), reason minimum8,max1000; closes only selected process/operation, other process unaffected. UI message says7-day retention; backend uses configured CompletedWorkOrderDays. Duplicate preview of screenshot5 removed here because page16 shows that screen in full.'}
16=@{Chapter='04 / WORK ORDER TRACEABILITY';Part='2 OF 4';Title='Work Order Details — Progress & Records';Sub='Continued from page 15 • example: Insert Work Order Details, callouts 5–5.5.';Items=@(
 @('5','Selected Process Dashboard','One WO, one process: progress, latest serial state, shifts, machines and retained test records.'),
 @('5.1','Progress & KPI Cards','Actual prefers MES PASS, otherwise local latest-PASS serials. Remaining = max(Target − Actual, 0). Test pass rate = PASS attempts / all attempts × 100.'),
 @('5.2','Latest State & Repeat Tests','Latest PASS / FAIL count each local serial once. Repeat tests = all attempts − unique serials; the ring uses latest serial state, not attempt yield.'),
 @('5.3','Shift Breakdown','Counts attempts by DAY / NIGHT / UNASSIGNED from result time in Bangkok. Each bar is PASS attempts / shift attempts.'),
 @('5.4','Machines','Lists machines that processed this WO in the selected process, with machine name and ID. This is production history, not only current assignments.'),
 @('5.5','Production Records','Search an exact SN or machine ID, filter PASS / FAIL, sort newest/oldest and page through 50 attempts. Filters do not change the WO summary above.')
 );Flow='Balance and Insert use the same detail layout. Back returns to the process comparison.';Sources='pages/QueryWorkOrder.jsx (LiveWorkOrderDashboard, ProductionRecords); Services/DashboardQueryService.cs (GetWorkOrderSummaryAsync); Services/ResultQueryService.cs; Services/ShiftResolver.cs';Notes='5.1 progress=Actual/Target*100 (0 if target0), UI ring/bar capped100; Actual may use MES whereas subtitle says unique latest PASS, so this slide clarifies source precedence. Remaining clamped0; yield=PassAttemptQty/(PassAttemptQty+FailAttemptQty). 5.2 passingPieces=CurrentPassQty ?? ActualQty, failingPieces=CurrentFailQty; repeat=max(0,passAttempts+failAttempts-passingPieces-failingPieces); ring=passingPieces/(passingPieces+failingPieces)*100. 5.3 day07:40–19:10,night19:40–07:10; gaps UNASSIGNED with current defaults/config. Shift summary query groups retained PRODUCTION events; after purge it may be empty even though permanent totals remain. 5.4 machine membership unions retained events and archived daily summaries. 5.5 no visible date/shift filter on this WO list; search exact SN/machine,Result,Sort,Clear,Previous/Next; pageSize50. ARCHIVED suppresses local serial list and retains permanent summary. Do not describe the exact WO UI as having a shift/date filter.'}
17=@{Chapter='04 / WORK ORDER TRACEABILITY';Part='3 OF 4';Title='MES Archive — Open Historical Records';Sub='Continued from page 16 • return to the WO comparison and open MES Archive.';Items=@(
 @('6','Load Archive Options','Loads the saved production scope for this WO: group, station, line, machine and the first/last recorded result times.'),
 @('','Choose a Valid Scope','These saved scopes define where and when this WO was produced. Select a scope before searching the central MES system.'),
 @('','Understand Availability','COMPLETED does not immediately remove local SN details. Local details are removed after the retention deadline and the process becomes ARCHIVED; the permanent summary remains.')
 );Flow='Query by Work Order → Load records from MES Archive → choose scope and dates (page 18).';Sources='components/MesArchivePanel.jsx; Services/MesArchiveService.cs (GetScopeAsync); Services/RetentionWorker.cs; pages/QueryWorkOrder.jsx (retentionLabel, ProductionRecords)';Notes='The button loads local permanent WorkOrderProductionScopes, not the remote test-data records yet. Scope contains GroupName/StationName/LineName/MachineId/FirstResultAt/LastResultAt. This panel exists on the overall query page. The selected scope defaults time window from firstResultAt up to configured max minutes, clamped lastResultAt. GetScope can have no scopes. Completion is process-specific; purge happens only COMPLETED with due PurgeAfter after group-history readiness check; it deletes local serial events, latest serial state and hourly summaries after archiving compact daily summaries, then marks ARCHIVED. Retention default7 days is configurable. Permanent process summaries and scopes remain. MES availability depends on valid session and returned data, not only completion status.'}
18=@{Chapter='04 / WORK ORDER TRACEABILITY';Part='4 OF 4';Title='MES Archive — Search Scope & Read Results';Sub='Continued from page 17 • callout 7 searches central MES, not local measurement events.';Items=@(
 @('7','Scope, Dates & Search','Choose group/station/line/machine, then From and To inside its recorded period. Each request is limited to the configured window (currently 60 minutes). Optional search matches SN, log or operator.'),
 @('','Archive Result Table','Search MES returns time, operator, SN, machine, model, PASS / FAIL and Log ID. The list shows 20 records per page and can be paged forward or back.'),
 @('','What Is Not Shown Here','The current MES table has no Result Detail link or Balance Planes / Vibration / RPM / Cycle Time view. After local retention purge, those local measurement events cannot be opened from this table.')
 );Flow='Select a recorded scope → set a valid time window → Search MES → review or page results.';Sources='components/MesArchivePanel.jsx; Services/MesArchiveService.cs (SearchAsync, ValidateSearch, LoadFromMesAsync); appsettings.json (MesArchive.MaximumWindowMinutes); Services/RetentionWorker.cs';Notes='Explicit correction: not simply "Completed WOs only show PASS/FAIL". COMPLETED local details remain until retention purge/ARCHIVED. MES UI has serial-level rows, but no deep measurement-detail navigation. The backend maps additional TestData/filepath fields from MES; we do not claim MES never stores measurements, only that the current web table does not display/open them. Search uses website Bearer token and stored MES session. Scopes validate WO/group/line and recorded first/last time (server allows1-minute tolerance for minute-input precision); From<=To and span<=configured MaximumWindowMinutes, currently60 in repo settings; deployment may override. Input/display Bangkok. PageSize20. Optional case-insensitive contains filter also checks WO in backend. Results de-duplicated byLogId or SN/time/result; sorted newest test time first. API record limit currently5000; UI has no result-detail row click. Permanent summary remains after local serial purge.'}
}

function AddText($s,$txt,$x,$y,$w,$h,$size,$color,$bold=$false){
 $z=Text $s $txt $x $y $w $h $size $color $bold
 $z.TextFrame.TextRange.ParagraphFormat.SpaceAfter=0
 $z.TextFrame.TextRange.ParagraphFormat.SpaceBefore=0
 $z.TextFrame.TextRange.ParagraphFormat.LineRuleWithin=-1
 $z.TextFrame.TextRange.ParagraphFormat.SpaceWithin=1.06
 return $z
}
function FitGroup($g,$x,$y,$w,$h){
 $g.LockAspectRatio=-1;$ratio=[double]$g.Width/$g.Height
 if($w/$h -gt $ratio){$g.Height=[single]$h}else{$g.Width=[single]$w}
 $g.Left=[single]($x+($w-$g.Width)/2);$g.Top=[single]($y+($h-$g.Height)/2)
}
function Number($s,$value,$x,$y,$diameter=22){
 $z=$s.Shapes.AddShape(9,$x,$y,$diameter,$diameter);$z.Fill.ForeColor.RGB=$blue;$z.Line.Visible=0
 $t=AddText $s $value $x ($y+4) $diameter 16 $(if($value.Length -gt 2){9}else{10}) 0xFFFFFF $true
 $t.TextFrame.TextRange.ParagraphFormat.Alignment=2
}

$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$outside=@{}
foreach($n in 1..$p.Slides.Count){if($n -lt 6 -or $n -gt 18){$outside[$n]=$p.Slides.Item($n).SlideID.ToString()+':'+$p.Slides.Item($n).Shapes.Count}}
$overflow=@()
foreach($n in 6..18){
 $s=$p.Slides.Item($n);$data=$pages[$n]
 $userText=@()
 foreach($sh in $s.Shapes){if($sh.HasTextFrame -and $sh.TextFrame.HasText -and $sh.TextFrame.TextRange.Text -match '[\u0E00-\u0E7F]'){$userText+=$sh.TextFrame.TextRange.Text}}
 $names=@();$left=@();$right=@()
 foreach($sh in $s.Shapes){
  $pick=$false
  if($sh.Type -eq 13){$pick=-not($n -eq 15 -and $sh.Left -ge 560)}
  elseif($sh.Type -eq 1 -and $sh.Top -ge 140 -and $sh.Top -lt 450){
   if($sh.Line.ForeColor.RGB -eq 255){$pick=$true;$sh.Line.ForeColor.RGB=$blue;$sh.Line.Weight=1.1}
   elseif($sh.AutoShapeType -eq 9 -and $sh.Left -lt 580 -and $sh.Width -le 30){$pick=$true}
  }elseif($sh.HasTextFrame -and $sh.TextFrame.HasText -and $sh.Left -lt 580 -and $sh.Top -ge 140 -and $sh.TextFrame.TextRange.Text -match '^\d+(\.\d+)?$'){$pick=$true}
  if($pick){
   $names+=$sh.Name
   if($data.Mode -eq 'pair'){
    $split=if($n -eq 13){580}else{390}
    if($sh.Left -ge $split){$right+=$sh.Name}else{$left+=$sh.Name}
   }
  }
 }
 if($names.Count -lt 1){throw "No user screenshot found on slide $n"}
 $protected=@()
 if($data.Mode -eq 'pair'){
  $a=$s.Shapes.Range([object[]]$left).Group();$a.Name='UserScreens_Left';$protected+=$a.Name
  if($right.Count -eq 1){$b=$s.Shapes.Item($right[0])}else{$b=$s.Shapes.Range([object[]]$right).Group()}
  $b.Name='UserScreens_Right';$protected+=$b.Name
 }else{
  $a=$s.Shapes.Range([object[]]$names).Group();$a.Name='UserScreen_Annotated';$protected+=$a.Name
 }
 for($i=$s.Shapes.Count;$i -ge 1;$i--){if($s.Shapes.Item($i).Name -notin $protected){$s.Shapes.Item($i).Delete()}}

 AddText $s ($data.Chapter+'  /  '+$data.Part) 32 22 770 17 10 $blue $true|Out-Null
 AddText $s ('GUIDE  '+('{0:D2}' -f ($n-5))+' / 13') 798 22 130 17 9 $gray $true|Out-Null
 AddText $s $data.Title 32 49 896 43 27 $navy $true|Out-Null
 AddText $s $data.Sub 33 99 895 30 13 $gray|Out-Null
 $l=$s.Shapes.AddShape(1,32,133,46,2);$l.Fill.ForeColor.RGB=$blue;$l.Line.Visible=0
 if($data.Mode -eq 'pair'){
  foreach($x in @(32,488)){Box $s $x 148 440 216 $pale|Out-Null}
  AddText $s $data.PairLabels[0] 45 158 412 20 11 $blue $true|Out-Null
  AddText $s $data.PairLabels[1] 501 158 412 20 11 $blue $true|Out-Null
  FitGroup $a 42 187 420 165;FitGroup $b 498 187 420 165
  $a.ZOrder(0);$b.ZOrder(0)
  for($j=0;$j -lt 2;$j++){
   $x=32+456*$j;Box $s $x 376 440 85 0xFFFFFF|Out-Null
   $item=$data.Items[$j];Number $s $item[0] ($x+10) 387
   AddText $s $item[1] ($x+42) 385 387 24 14 $navy $true|Out-Null
   AddText $s $item[2] ($x+13) 415 414 42 11.5 $gray|Out-Null
  }
 }else{
  Box $s 32 148 528 313 $pale|Out-Null
  FitGroup $a 41 159 510 289;$a.ZOrder(0)
  $count=$data.Items.Count
  $available=if($data.Legend){231}else{313}
  $row=$available/$count
  $bodySize=if($count -ge 5){11}else{12}
  $titleSize=if($count -ge 5){13.2}else{15}
  for($j=0;$j -lt $count;$j++){
   $item=$data.Items[$j];$y=149+$j*$row
   if($item[0] -ne ''){Number $s $item[0] 577 $y}
   AddText $s $item[1] 609 ($y-1) 317 23 $titleSize $navy $true|Out-Null
   AddText $s $item[2] 609 ($y+25) 317 ($row-29) $bodySize $gray|Out-Null
  }
  if($data.Legend){
   $labels=@('Online','Offline','Idle','Maintenance','CALCULATE','Alarm')
   $colors=@(0x5F8616,0xA59589,0xF6823B,0x349AE7,0xF65C8B,0x4343D1)
   for($j=0;$j -lt 6;$j++){
    $x=580+($j%3)*115;$y=393+[math]::Floor($j/3)*25
    $c=$s.Shapes.AddShape(9,$x,$y,7,7);$c.Fill.ForeColor.RGB=$colors[$j];$c.Line.Visible=0
    AddText $s $labels[$j] ($x+12) ($y-3) 103 18 10 $gray|Out-Null
   }
   AddText $s 'Missing / stale heartbeat (>2 min) → Offline.' 580 446 347 16 9.5 $gray|Out-Null
  }
 }
 Box $s 32 476 896 27 $navy $navy|Out-Null
 AddText $s 'READ NEXT' 44 483 73 15 8.5 0xF4CD90 $true|Out-Null
 AddText $s $data.Flow 123 482 790 18 10.4 0xFFFFFF|Out-Null
 $s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text=("SOURCE-VERIFIED EXPLANATION`r`n"+$data.Notes+"`r`n`r`nLOCAL SOURCE FILES (paths relative to Rotor_Monitor_Web/src or Rotor_Monitor_Api):`r`n"+$data.Sources+"`r`n`r`nUSER'S ORIGINAL EDITING REQUESTS:`r`n"+($userText -join "`r`n"))
 foreach($sh in $s.Shapes){
  if($sh.Type -eq 17 -and $sh.HasTextFrame -and $sh.TextFrame.HasText){
   $bound=$sh.TextFrame2.TextRange.BoundHeight
   if($bound -gt $sh.Height+1){$overflow+=('slide '+$n+' '+$sh.Name+' height='+[math]::Round($sh.Height)+' bound='+[math]::Round($bound)+' '+$sh.TextFrame.TextRange.Text.Substring(0,[math]::Min(70,$sh.TextFrame.TextRange.Text.Length)))}
  }
 }
}
foreach($key in $outside.Keys){if(($p.Slides.Item($key).SlideID.ToString()+':'+$p.Slides.Item($key).Shapes.Count) -ne $outside[$key]){throw "Out-of-scope slide $key changed"}}
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
foreach($n in 6..18){$check.Slides.Item($n).Export(('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide'+$n+'.png'),'PNG',1920,1080)}
Write-Output ('Saved in place. Total slides: '+$check.Slides.Count+'; edited only 6–18.')
Write-Output ('Potential text overflow: '+$overflow.Count)
$overflow|ForEach-Object{Write-Output $_}
$check.Close();$ppt.Quit()
