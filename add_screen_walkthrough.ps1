$ErrorActionPreference='Stop'
$helper=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update_slide5.ps1'))
. ([scriptblock]::Create($helper.Substring(0,$helper.IndexOf('$ppt=New-Object'))))
$pages=@(
 @{Title='Active Balance M/C — Overview';Sub='Understand the production picture before opening individual records.';Image='112444';Sections=@(@('Production KPIs','PASS / FAIL attempts, total results, pass rate and cycle time.'),@('Charts & Live Status','Compare output trends, machine status, load and output by machine.'),@('Work Orders & Activity','Check running WO progress and recent production results.'));Action='Select Today / 7 Days / 30 Days, then click a machine or recent result.';Note='Use a fresh screenshot. Explain that production metrics follow the selected period, while machine availability is live. PASS/FAIL attempt counts can include retests; WO output may use a different counting basis.'},
 @{Title='Machines — Live Machine List';Sub='Find a machine and identify the equipment that needs attention.';Image='113245';Sections=@(@('Find a Machine','Search by machine ID, name or model.'),@('Read the Machine Card','Check live status, output, cycle time, load and current WO.'),@('Open More Detail','Click a machine card to inspect that machine.'));Action='Open Machines → use search or status filters → select a machine.';Note='Explain the colors using the actual UI: Online, Offline, Idle, Maintenance, Calculate and Alarm. Replace with a current screenshot if needed.'},
 @{Title='Machines — Active Work Orders';Sub='See how machines are assigned to the work orders currently running.';Image='113312';Sections=@(@('Work Order Groups','View active WOs with their model and assigned machine count.'),@('Production Progress','Compare produced quantities with the WO target.'),@('Station & Machine Detail','Expand a group to see its machines and quantities.'));Action='Open Machines → switch to Work Orders → expand a group or select a machine.';Note='Distinguish MES quantities from local PASS quantities where both appear. Pending or missing sync information should not be presented as confirmed zero output.'},
 @{Title='Individual Machine — Dashboard';Sub='Inspect one machine, its current job and its production performance.';Image='133757';Sections=@(@('Machine Performance','Average RPM, pass rate, average cycle time and total run.'),@('Current Production','WO, model, operator, target, actual output and latest serial.'),@('Detailed Views','Review Result, Parameter, Calculate, Alarm and Maintenance tabs.'));Action='Select a machine → choose a period or tab → open a history or result record.';Note='Use this slide to explain the main layout. The next slides explain the two different machine history views. Current production and period totals can represent different scopes.'},
 @{Title='Machine — Work Order & Operator History';Sub='Follow changes in the work orders and operators associated with one machine.';Image='';Sections=@(@('Activity Timeline','Review work order and operator changes from production results.'),@('Event Context','Read the event time and related WO or operator.'),@('Production Trace','Use the timeline to understand who ran which job and when.'));Action='Open Machine Details → Current Production → Work Order & Operator History.';Note='Replace the left placeholder with the Activity Timeline screen. Show one example of a WO change and one operator change. Events are derived from received production results, not a manual attendance log.'},
 @{Title='Machine — Production Result History';Sub='Search the serial-level production records belonging to one machine.';Image='';Sections=@(@('Find a Record','Search by serial number or work order.'),@('Review the Result List','Check time, WO, operator, serial and PASS / FAIL.'),@('Inspect a Serial','Open a row to view its Result Detail.'));Action='Open Machine Details → View Full History → search → select a result.';Note='Replace with the Machine Traceability Log screenshot. Demonstrate the filters that are actually visible on this page. Avoid claiming every WO filter is available here.'},
 @{Title='Query by Work Order';Sub='Search once to compare Balance and Insert production progress.';Image='113406';Sections=@(@('Search the WO','Enter a work order number and select Search WO.'),@('Compare Processes','Check the target and the Balance / Insert progress cards.'),@('Open Process Details','Select View details for the process you want to inspect.'));Action='Open Query by Work Order → enter a WO → choose Balance or Insert details.';Note='Explain no-data states. Closing a process is permission-dependent and should only be demonstrated with appropriate authority and a safe example.'},
 @{Title='Balance Work Order — Details';Sub='Review production progress and the serial records for a selected work order.';Image='113439';Sections=@(@('WO Progress','Target, actual output, remaining quantity and pass rate.'),@('Production Summary','Result summary, day / night shift breakdown and machines.'),@('Production Records','Search and filter the record list, then open a result.'));Action='Choose View details → review the summary → filter records → select a serial.';Note='Explain unique successful output versus attempts/retests. Keep the exact filter names aligned with the current page when replacing the screenshot.'},
 @{Title='Balance Result Detail — One Serial';Sub='Inspect the measurements and production context for a single serial result.';Image='';Sections=@(@('Record Identity','Serial, PASS / FAIL, attempt, machine, WO, operator and time.'),@('Balance Measurements','Balance Planes, Vibration and Speed Range.'),@('Cycle & Program','Cycle time and the machine program version.'));Action='Select a production record → verify the serial → review its measurements.';Note='Add a screenshot of Balance Result Detail, not the machine dashboard or WO summary. Point out units exactly as shown. These measurements belong to the selected production event/attempt.'},
 @{Title='Production Issues';Sub='Review work order exceptions and follow their resolution history.';Image='';Sections=@(@('Identify the Issue','WO Full, WO Closed and Line Lock exceptions.'),@('Acknowledge & Investigate','Review the machine, WO, reason and repeated occurrences.'),@('Verify & Resolve','Confirm the correction and retain the action history.'));Action='Open Production Issues → select a case → acknowledge → verify or resolve.';Note='Add the Production Issues screen. This queue tracks WO/line exceptions, not every machine alarm. Acknowledging a case does not resolve it. Use a safe demo case for any state-changing action.'},
 @{Title='WO Retention';Sub='Check which work orders and detailed records are still retained.';Image='';Sections=@(@('Retention Status','Review work orders and their current retention status.'),@('Locate a Work Order','Use available search or filters to find the required WO.'),@('Open the WO','Select a work order to inspect its process details.'));Action='Open Query by Work Order → WO Retention → select a work order.';Note='Add the WO Retention screen. Confirm retention periods against the deployed configuration before presenting exact day counts. Do not imply all serial events are stored forever.'},
 @{Title='MES Archive — Older Records';Sub='Retrieve older serial records when they are available in MES.';Image='113406';Sections=@(@('Load Archive Options','Open the MES Archive section for the selected WO.'),@('Choose the Search Scope','Select the available machine and date / time scope.'),@('Review Archived Results','Search MES and page through the returned records.'));Action='Search a WO → Load records from MES Archive → set scope → Search MES.';Note='Replace the screenshot with the expanded MES Archive panel. The current image only locates the section. MES Archive is a section within WO traceability, not a separate sidebar page.'}
)
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$initial=$p.Slides.Count
for($index=0;$index -lt $pages.Count;$index++){
 $data=$pages[$index];$n=6+$index
 $s=$p.Slides.Item(5).Duplicate().Item(1)
 $s.MoveTo($n)
 for($i=$s.Shapes.Count;$i -ge 1;$i--){$s.Shapes.Item($i).Delete()}
 Text $s ('SCREEN GUIDE / ACTIVE BALANCE / '+('{0:D2}' -f ($index+1))) 40 24 880 18 10 $blue $true|Out-Null
 $fontSize=if($data.Title.Length -gt 40){24}else{28}
 Text $s $data.Title 40 51 880 43 $fontSize $navy $true|Out-Null
 Text $s $data.Sub 41 103 879 34 14 $gray|Out-Null
 Box $s 40 149 530 298 $pale|Out-Null
 $replaceImage=$data.Image -eq '' -or $index -eq 11
 Text $s $(if($replaceImage){'SCREENSHOT AREA — REPLACE WITH THIS SCREEN'}else{'SCREEN EXAMPLE — CLICK TO REPLACE'}) 54 161 500 18 9 $blue $true|Out-Null
 if($data.Image -ne ''){
  Picture $s $data.Image 54 189 502 242|Out-Null
 }else{
  $screen=$s.Shapes.AddShape(1,128,219,352,137);$screen.Fill.ForeColor.RGB=0xFFFFFF;$screen.Line.ForeColor.RGB=$line;$screen.Line.DashStyle=4
  $t=Text $s 'ADD SCREENSHOT' 148 250 312 30 22 $navy $true;$t.TextFrame.TextRange.ParagraphFormat.Alignment=2
  $t=Text $s 'Insert → Pictures → resize to this frame' 146 291 316 37 13 $gray;$t.TextFrame.TextRange.ParagraphFormat.Alignment=2
  $t=Text $s $data.Title 64 387 482 32 13 $gray;$t.TextFrame.TextRange.ParagraphFormat.Alignment=2
 }
 for($j=0;$j -lt 3;$j++){
  $y=155+$j*94
  $c=$s.Shapes.AddShape(9,594,$y,24,24);$c.Fill.ForeColor.RGB=$blue;$c.Line.Visible=0
  $t=Text $s ($j+1).ToString() 594 ($y+4) 24 16 10 0xFFFFFF $true;$t.TextFrame.TextRange.ParagraphFormat.Alignment=2
  Text $s $data.Sections[$j][0] 630 ($y-1) 289 28 17 $navy $true|Out-Null
  Text $s $data.Sections[$j][1] 630 ($y+31) 285 53 13 $gray|Out-Null
 }
 Box $s 40 463 880 39 $navy $navy|Out-Null
 Text $s 'HOW TO USE' 54 475 88 15 9 0xF4CD90 $true|Out-Null
 Text $s $data.Action 153 473 750 26 11.5 0xFFFFFF|Out-Null
 $s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text=('EDITING GUIDE: Replace the screenshot, revise the three explanation blocks and demonstrate one real example. '+$data.Note)
}
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
foreach($n in @(6,7,9,10,14,17)){$check.Slides.Item($n).Export(('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide'+$n+'.png'),'PNG',1920,1080)}
Write-Output ('Inserted '+$pages.Count+' slides after slide 5. Before='+$initial+'; After='+$check.Slides.Count)
$check.Close();$ppt.Quit()
