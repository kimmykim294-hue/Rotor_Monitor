$ErrorActionPreference='Stop'
$deck='D:\Program_Dev\Rotor_Monitor\PP_Rotor_Monitor_Competition_v3.pptx'
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
$bodies=@{
 6=@('PASS / FAIL count attempts, including retests. Total = PASS + FAIL; pass rate = PASS / Total × 100. Cycle = cycle seconds / valid samples. Online machines = live Online / fleet total.','Green = PASS attempts; red = FAIL attempts; orange = their total. Today groups results by hour; 7 / 30 days groups by day, in Thailand time.','Green Online; blue Idle; orange Maintenance; purple CALCULATE; red Alarm follow reported status. Grey Offline = explicit OFFLINE, missing heartbeat or heartbeat over 2 minutes old.')
 8=@('Machines lists equipment; Work Orders groups current assignments by WO. Search and status filters narrow the list. Switching tabs resets search and filters.','Name, device name (or ID), location, live status, today-only average cycle time and output, lifetime CALCULATE requests, RPM load and current WO. Click a card for details.')
 10=@('Selected machine name and ID. Back returns to the previous view.','Physical location; editable by Admin, Rotor_Admin or users with location-edit permission. Save updates the shared record.','Live status, group/station/line, program and period output. KPIs: mean RPM, attempt pass rate, mean cycle time and total attempts.','Assigned WO, model, part, operator, target, actual, status and latest serial/time. Actual uses MES PASS first, then local PASS.','Result: counts. Parameter: measurements. CALCULATE / Alarm / Maintenance: status entries. See page 11 for the rules.')
 11=@('Hourly / daily PASS and FAIL attempts; orange = their total. Retests count; operational rejections do not.','Choose mass, phase, vibration or RPM. Points = average of supplied values; tooltip = min, max and sample count.','Entries into CALCULATE, not completed calibrations. Repeated heartbeats in the same status count once.','Entries into ALARM / ERROR, not failed pieces. Each status tab has its own period filter and lifetime count.','Entries into MAINTENANCE, not repair time. Thailand-time charts use recorded events; older lifetime totals may lack chart history.')
 12=@('The 5 newest retained production events for this machine within the selected Today / 7 / 30 day period, ordered by result time.','Time, operator, serial, WO, model, shift and PASS / FAIL describe one attempt. A serial can reappear on retest; rows are not unique output pieces.','Click a row or arrow for its Result Detail. View Full History opens the searchable Machine Traceability Log shown on page 13.')
 15=@('Enter the WO number and press Search WO to load separate Balance and Insert summaries.','Actual / Target, progress, local latest-PASS / FAIL serial counts, last result time and retention state for Balance.','The same fields for Insert. No production data means no process summary was found, not confirmed zero output.','View details opens that process (5, page 16). Close process needs permission and a reason; only that process enters retention.')
 16=@('One WO and one process: progress, latest serial state, shifts, machines and retained attempts.','Actual = MES PASS, else local latest-PASS. Remaining = max(Target − Actual, 0). Test pass rate = PASS attempts / attempts × 100.','Local latest-PASS / FAIL counts each serial once. Repeat tests = attempts − unique serials. Ring = latest-state PASS share.','DAY / NIGHT / UNASSIGNED group attempts by Bangkok result time. Bar = PASS attempts / shift attempts.','Names and IDs of machines that processed this WO; historical membership, not only current assignments.','Exact SN / machine search; PASS / FAIL filter; newest / oldest sort; 50 rows/page. Filters leave the WO summary unchanged.')
}
$issues=@()
foreach($n in 6..18){
 $s=$p.Slides.Item($n)
 if($n -notin @(13,14)){
  $count= switch($n){6{3}7{3}8{2}9{4}10{5}11{5}12{3}15{4}16{6}17{3}18{3}}
  $row=$(if($n -eq 8){231}else{313})/$count
  $labels=@($s.Shapes|Where-Object {$_.Type -eq 17 -and $_.Left -gt 608 -and $_.Left -lt 611 -and $_.Top -ge 140 -and $_.Top -lt 463}|Sort-Object Top)
  if($labels.Count -ne 2*$count){throw "Unexpected callout count on slide $n : $($labels.Count)"}
  for($j=0;$j -lt $count;$j++){
   $title=$labels[$j*2];$body=$labels[$j*2+1];$y=149+$j*$row
   if($bodies.ContainsKey($n)){$body.TextFrame.TextRange.Text=$bodies[$n][$j]}
   foreach($sh in @($title,$body)){$sh.TextFrame.AutoSize=0;$sh.TextFrame2.AutoSize=0;$sh.TextFrame.WordWrap=-1}
   $title.Top=[single]($y-1);$title.Height=22
   $title.TextFrame.TextRange.Font.Size=[single]$(if($count -ge 5){12.6}else{15})
   $body.Top=[single]($y+$(if($count -eq 6){20}else{24}))
   $body.Height=[single]($row-$(if($count -eq 6){25}else{30}))
   $body.TextFrame.TextRange.Font.Size=[single]$(if($count -eq 6){10.3}elseif($count -eq 5){11}else{12})
   while($body.TextFrame2.TextRange.BoundHeight -gt $body.Height+0.5 -and $body.TextFrame.TextRange.Font.Size -gt 9.4){$body.TextFrame.TextRange.Font.Size=[single]($body.TextFrame.TextRange.Font.Size-0.2)}
   if($body.TextFrame2.TextRange.BoundHeight -gt $body.Height+1){$issues+="slide$n row$j"}
  }
 }
 foreach($sh in $s.Shapes){
  if($sh.Type -eq 17 -and $sh.Top -gt 480){$sh.TextFrame.AutoSize=0;$sh.TextFrame2.AutoSize=0}
 }
}
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
foreach($n in 6..18){$check.Slides.Item($n).Export(('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide'+$n+'.png'),'PNG',1920,1080)}
Write-Output ('Layout overflow issues='+$issues.Count);$issues|ForEach-Object{Write-Output $_}
$check.Close();$ppt.Quit()
