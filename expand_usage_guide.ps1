$ErrorActionPreference='Stop'
# Reuse only drawing helpers; do not execute the previous slide-editing script.
$helper=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update_slide5.ps1'))
. ([scriptblock]::Create($helper.Substring(0,$helper.IndexOf('$ppt=New-Object'))))
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$s=$p.Slides.Item(5)
$replace=@{
 'Four simple steps from live production to historical records.'='Choose a process. Monitor production. Explore details. Trace history.'
 'View Overview'='Monitor Production'
 'Open a Machine'='Explore Details'
 'Trace a Work Order'='Search & Trace History'
 "Check output, PASS / FAIL`rand live machine status."="View KPIs, output and quality.`rCheck machine and WO status."
 "Select a machine to see`rits WO, results and history."="Open a machine or WO.`rReview charts, stats and results."
 "Search a WO to review`rprogress and past results."="Search a WO or serial.`rFilter and review past results."
 'START BROAD. DRILL DOWN.'='CHOOSE WHAT YOU NEED'
 'Overview  /  Machine details  /  Work order history'='Use the live views or search directly for a work order.'
}
foreach($sh in $s.Shapes){
 if($sh.HasTextFrame -and $sh.TextFrame.HasText){
  $old=$sh.TextFrame.TextRange.Text
  if($replace.ContainsKey($old)){$sh.TextFrame.TextRange.Text=$replace[$old];if($old -in @('View Overview','Open a Machine','Trace a Work Order')){$sh.TextFrame.TextRange.Font.Size=16}}
 }
}
# Create two content pages immediately after the overview guide.
$s.Duplicate().Item(1).MoveTo(6)
$p.Slides.Item(6).Duplicate().Item(1).MoveTo(7)
foreach($n in 6,7){$s=$p.Slides.Item($n);for($i=$s.Shapes.Count;$i -ge 1;$i--){$s.Shapes.Item($i).Delete()}}

function Header($s,$label,$title,$subtitle){
 Text $s $label 40 27 850 18 10 $blue $true|Out-Null
 Text $s $title 40 51 870 47 32 $navy $true|Out-Null
 Text $s $subtitle 41 106 870 25 16 $gray|Out-Null
}
function Step($s,$number,$title,$detail,$x,$y,$w=420){
 $c=$s.Shapes.AddShape(9,$x,$y,25,25);$c.Line.Visible=0;$c.Fill.ForeColor.RGB=$blue
 $t=Text $s $number $x ($y+4) 25 16 11 0xFFFFFF $true;$t.TextFrame.TextRange.ParagraphFormat.Alignment=2
 Text $s $title ($x+38) ($y-1) ($w-38) 24 18 $navy $true|Out-Null
 Text $s $detail ($x+38) ($y+29) ($w-38) 39 13 $gray|Out-Null
}

$s=$p.Slides.Item(6)
Header $s 'USER GUIDE / LIVE VIEWS' 'Live Monitoring' 'Start with the overview, or go straight to the machine or work order you need.'
Box $s 40 149 410 334 $pale|Out-Null
Text $s 'PRODUCTION AT A GLANCE' 56 162 375 20 10 $blue $true|Out-Null
Picture $s '112444' 56 193 378 272 0 0 0 0.35|Out-Null
Step $s '1' 'Choose a process' 'Select Balance or Insert from the sidebar.' 478 153
Step $s '2' 'Check the live views' "Overview: KPIs, PASS / FAIL and trends.`rMachines / Work Orders: live status and assignments." 478 239
Step $s '3' 'Open a machine' "Click a machine to review its current WO,`routput, status statistics and result history." 478 339
Box $s 478 435 442 48 $navy $navy|Out-Null
Text $s 'TIP' 491 447 36 18 10 0xF4CD90 $true|Out-Null
Text $s 'Use filters to focus on a status, machine or WO.' 529 446 375 29 12 0xFFFFFF|Out-Null
$s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text='Live monitoring is flexible, not a mandatory sequence. Select Balance or Insert. Use Overview for KPIs and trends, or open Machines directly. On Machines, switch between the Machines and Work Orders views. Select a machine to inspect production, current work order, status statistics and result history. Use available filters to narrow the view.'

$s=$p.Slides.Item(7)
Header $s 'USER GUIDE / HISTORICAL DATA' 'History & Traceability' 'Find a work order, choose a process and follow the production records.'
$titles=@('Search a WO','Select a Process','Filter Results','Open a Record')
$descs=@("Open Query by Work Order.`rEnter the WO and search.","Compare Balance and Insert.`rChoose View details.","Filter by serial, result,`rshift or time period.","Select a result to inspect`rthe production details.")
for($i=0;$i -lt 4;$i++){
 $x=40+224*$i
 Box $s $x 151 208 119 $pale|Out-Null
 Text $s ('0'+($i+1)) ($x+13) 163 185 18 10 $blue $true|Out-Null
 Text $s $titles[$i] ($x+13) 189 185 24 17 $navy $true|Out-Null
 Text $s $descs[$i] ($x+13) 222 185 39 12 $gray|Out-Null
}
Box $s 40 290 432 183 0xFFFFFF|Out-Null
Box $s 488 290 432 183 0xFFFFFF|Out-Null
Picture $s '113406' 53 300 406 144 0.148 0.226 0.01 0.23|Out-Null
Picture $s '113439' 501 300 406 144 0.034 0.663 0.043 0|Out-Null
Text $s 'WORK ORDER / PROCESS OVERVIEW' 54 451 405 17 9 $blue $true|Out-Null
Text $s 'PRODUCTION HISTORY / RESULT RECORDS' 502 451 405 17 9 $blue $true|Out-Null
Text $s 'Need older records? Use MES Archive when available for the selected work order.' 41 486 880 20 12 $gray|Out-Null
$s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text='Open Query by Work Order and search by WO number. Compare process progress for Balance and Insert and select View details. In the results/history view, use the filters available for that page, such as serial, result, shift or time. Select a production record to inspect its details. MES Archive can provide older records when available.'

$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
foreach($n in 5,6,7){$check.Slides.Item($n).Export(('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide'+$n+'.png'),'PNG',1920,1080)}
Write-Output ('Saved in place. Slides: '+$check.Slides.Count)
$check.Close();$ppt.Quit()
