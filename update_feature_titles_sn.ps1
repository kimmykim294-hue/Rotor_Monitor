$ErrorActionPreference='Stop'
$deck='D:\Program_Dev\Rotor_Monitor\PP_Rotor_Monitor_Competition_v3.pptx'
$helper=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update_slide5.ps1'))
. ([scriptblock]::Create($helper.Substring(0,$helper.IndexOf('$ppt=New-Object'))))
function Card($s,$x,$y,$label,$title,$body,$accent){
 $r=$s.Shapes.AddShape(1,$x,$y,420,120);$r.Fill.ForeColor.RGB=0xFFFFFF;$r.Line.ForeColor.RGB=$line;$r.Line.Weight=0.8
 $a=$s.Shapes.AddShape(1,$x,$y,5,120);$a.Fill.ForeColor.RGB=$accent;$a.Line.Visible=0
 Text $s $label ($x+18) ($y+12) 384 18 10 $accent $true|Out-Null
 Text $s $title ($x+18) ($y+34) 384 28 18 $navy $true|Out-Null
 Text $s $body ($x+18) ($y+76) 386 39 12.5 $gray|Out-Null
}
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$s=$p.Slides.Item(3)
for($i=$s.Shapes.Count;$i -ge 1;$i--){$s.Shapes.Item($i).Delete()}
Text $s 'FEATURES & PRODUCTION DATA' 32 24 895 50 29 $blue $true|Out-Null
Text $s 'From plant-wide monitoring to individual serial results.' 32 82 895 27 17 $gray $true|Out-Null
$l=$s.Shapes.AddShape(1,32,119,58,3);$l.Fill.ForeColor.RGB=$blue;$l.Line.Visible=0
Card $s 38 143 'OVERVIEW' 'Production Dashboard' "Actual Output • PASS / FAIL • Trend`rMachine Status • Output by Machine • Running WO" $blue
Card $s 502 143 'MACHINE' 'Machine Monitoring' "Live Status • Machine Load • RPM • Location`rOnline / Offline / Idle / Alarm / Maintenance / Calculate" 0x849E16
Card $s 38 279 'TRACEABILITY' 'Work Order & Result' "Target vs Actual • Progress • Shift`rSearch Serial • Result Detail • MES Archive" $navy
Card $s 502 279 'MACHINE DETAILS' 'Individual Machine View' "Current WO • Output • PASS / FAIL`rStatus Timeline • Production & Result History" 0x347EF5

# A full-width fifth card makes serial-level data the most detailed view.
$purple=0xB25F79
$r=$s.Shapes.AddShape(1,38,415,884,79);$r.Fill.ForeColor.RGB=$pale;$r.Line.ForeColor.RGB=$line;$r.Line.Weight=0.8
$a=$s.Shapes.AddShape(1,38,415,5,79);$a.Fill.ForeColor.RGB=$purple;$a.Line.Visible=0
Text $s 'SERIAL-LEVEL RESULTS' 56 426 330 17 10 $purple $true|Out-Null
Text $s 'Serial Number Details' 56 450 350 29 20 $navy $true|Out-Null
$divider=$s.Shapes.AddLine(432,431,432,479);$divider.Line.ForeColor.RGB=$line
Text $s "Balance Planes • Vibration`rSpeed Range • Cycle Time" 454 436 445 49 16 $navy|Out-Null

$s=$p.Slides.Item(4)
foreach($sh in $s.Shapes){
 if($sh.HasTextFrame -and $sh.TextFrame.HasText){
  $t=$sh.TextFrame.TextRange.Text
  if($t -eq 'WHAT ROTOR DASHBOARD DOES'){$sh.TextFrame.TextRange.Text='DASHBOARD & TRACEABILITY VIEWS';$sh.TextFrame.TextRange.Font.Size=29}
  elseif($t -eq 'One view. Every machine. Every work order.'){$sh.TextFrame.TextRange.Text='A closer look at production, live status and work order history.';$sh.TextFrame.TextRange.Font.Size=17}
 }
}
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
foreach($n in 3,4){$check.Slides.Item($n).Export(('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide'+$n+'.png'),'PNG',1920,1080)}
Write-Output ('Saved in place. Slides: '+$check.Slides.Count)
$check.Close();$ppt.Quit()
