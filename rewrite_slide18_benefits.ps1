$ErrorActionPreference='Stop'
$helper=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update_slide5.ps1'))
. ([scriptblock]::Create($helper.Substring(0,$helper.IndexOf('$ppt=New-Object'))))
function Stroke($s,$x1,$y1,$x2,$y2,$color){$z=$s.Shapes.AddLine($x1,$y1,$x2,$y2);$z.Line.ForeColor.RGB=$color;$z.Line.Weight=2}
function Outline($s,$kind,$x,$y,$w,$h,$color){$z=$s.Shapes.AddShape($kind,$x,$y,$w,$h);$z.Fill.Visible=0;$z.Line.ForeColor.RGB=$color;$z.Line.Weight=2;return $z}
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$s=$p.Slides.Item(18)
for($i=$s.Shapes.Count;$i -ge 1;$i--){$s.Shapes.Item($i).Delete()}
Text $s 'WHY ROTOR MONITOR HELPS' 32 26 896 43 29 $blue $true|Out-Null
Text $s 'Live production. Clear machine status. History in one place.' 33 84 895 28 17 $gray|Out-Null
$z=$s.Shapes.AddShape(1,32,121,58,3);$z.Fill.ForeColor.RGB=$blue;$z.Line.Visible=0
$cards=@(
 @{X=32;C=$blue;Label='LIVE VIEW';Title="See Production`rLive";Body="Check output and machine status as updates arrive.`r`rUse charts to spot changes over time.";Tag='OUTPUT + TRENDS'},
 @{X=339;C=0x849E16;Label='MACHINE ATTENTION';Title="Know When`rto Check";Body="Alarm and CALCULATE statuses stand out clearly.`r`rTechnicians can find the machine and check it promptly.";Tag='ALARM + CALCULATE'},
 @{X=646;C=0x347EF5;Label='EASY LOOKUP';Title="Find Records`rin One Place";Body="Search by work order or serial number.`r`rReview past results and use MES Archive for older records.";Tag='WORK ORDER + SERIAL'}
)
foreach($card in $cards){
 $x=$card.X;$c=$card.C
 Box $s $x 154 282 286 0xFFFFFF|Out-Null
 $bar=$s.Shapes.AddShape(1,$x,154,4,286);$bar.Fill.ForeColor.RGB=$c;$bar.Line.Visible=0
 Text $s $card.Label ($x+21) 229 241 18 10 $c $true|Out-Null
 Text $s $card.Title ($x+21) 255 242 57 23 $navy $true|Out-Null
 $body=Text $s $card.Body ($x+21) 323 241 82 14 $gray
 $body.TextFrame.AutoSize=0;$body.TextFrame2.AutoSize=0
 Text $s $card.Tag ($x+21) 415 241 16 9 $c $true|Out-Null
}
# Production monitor and trend line.
Outline $s 1 54 175 45 31 $blue|Out-Null
Stroke $s 76 206 76 214 $blue;Stroke $s 64 215 89 215 $blue
Stroke $s 61 198 70 190 $blue;Stroke $s 70 190 78 195 $blue;Stroke $s 78 195 92 182 $blue
# Machine attention: warning symbol, with a small status dot.
Outline $s 7 361 174 43 38 0x849E16|Out-Null
Stroke $s 382 185 382 196 0x849E16
$dot=$s.Shapes.AddShape(9,380.5,201,3,3);$dot.Fill.ForeColor.RGB=0x849E16;$dot.Line.Visible=0
# Document and magnifying glass.
Outline $s 1 668 174 29 37 0x347EF5|Out-Null
Stroke $s 675 184 690 184 0x347EF5;Stroke $s 675 191 685 191 0x347EF5
Outline $s 9 688 190 22 22 0x347EF5|Out-Null
Stroke $s 706 208 716 218 0x347EF5

Box $s 32 460 896 38 $navy $navy|Out-Null
$t=Text $s 'See clearly. Respond sooner. Find records faster.' 47 469 866 25 17 0xFFFFFF $true
$t.TextFrame.TextRange.ParagraphFormat.Alignment=2
$s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text='User-facing benefits, based on the user draft and implemented features. 1. Overview and machine views display production/status updates and historical charts; charts help users spot trends, not predictive analytics. SignalR updates arrive periodically/as events and connections permit, so no zero-latency promise. 2. ALARM and CALCULATE are reported machine states shown with clear colours/messages. The system enables technicians to identify a machine needing inspection; it does not automatically dispatch technicians or prove completed repair/calibration. 3. Search by WO or serial, local result history and central MES Archive are available in the web app. Local measurement detail depends on retention; MES Archive requires recorded scopes, valid session and available MES records. Source: pages/Overview.jsx, pages/Machines.jsx, pages/MachineDetail.jsx, pages/QueryWorkOrder.jsx, pages/MachineResultHistory.jsx, components/MesArchivePanel.jsx, utils/machineStatus.js, Services/DashboardQueryService.cs, Services/MesArchiveService.cs. No measured savings or productivity percentages claimed.'
$bad=@()
foreach($sh in $s.Shapes){if($sh.Type -eq 17 -and $sh.HasTextFrame -and $sh.TextFrame.HasText){if($sh.TextFrame2.TextRange.BoundHeight -gt $sh.Height+1){$bad+=$sh.Name}}}
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
$check.Slides.Item(18).Export('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide18.png','PNG',1920,1080)
Write-Output ('Slide 18 saved in place. Overflow='+$bad.Count+'; total slides='+$check.Slides.Count)
$check.Close();$ppt.Quit()
