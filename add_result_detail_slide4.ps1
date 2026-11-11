$ErrorActionPreference='Stop'
$helper=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update_slide5.ps1'))
. ([scriptblock]::Create($helper.Substring(0,$helper.IndexOf('$ppt=New-Object'))))
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$s=$p.Slides.Item(4)
# Keep the user's five screenshot objects and rebuild only their surrounding layout.
$images=@{}
foreach($sh in $s.Shapes){if($sh.Type -eq 13){$images[$sh.Id]=$sh}}
foreach($id in @(14,21,23,47,53)){if(-not $images.ContainsKey($id)){throw 'Expected screen images not found; no changes saved.'}}
for($i=$s.Shapes.Count;$i -ge 1;$i--){if($s.Shapes.Item($i).Type -ne 13){$s.Shapes.Item($i).Delete()}}

function Fit($sh,$x,$y,$w,$h){
 $sh.LockAspectRatio=-1
 $ratio=[double]$sh.Width/$sh.Height
 if($w/$h -gt $ratio){$sh.Height=[single]$h}else{$sh.Width=[single]$w}
 $sh.Left=[single]($x+($w-$sh.Width)/2);$sh.Top=[single]($y+($h-$sh.Height)/2)
 $sh.Line.ForeColor.RGB=$line;$sh.Line.Weight=0.6
 $sh.ZOrder(0)
}
function CardHeader($x,$y,$n,$title,$subtitle,$accent){
 $panel=Box $s $x $y 432 167 $pale
 $panel.ZOrder(1)
 $circle=$s.Shapes.AddShape(9,($x+14),($y+13),25,25)
 $circle.Fill.ForeColor.RGB=$accent;$circle.Line.Visible=0
 $t=Text $s $n ($x+14) ($y+17) 25 16 10 0xFFFFFF $true
 $t.TextFrame.TextRange.ParagraphFormat.Alignment=2
 Text $s $title ($x+49) ($y+11) 368 27 20 $navy $true|Out-Null
 Text $s $subtitle ($x+15) ($y+45) 402 22 12 $gray|Out-Null
}
Text $s 'DASHBOARD & TRACEABILITY VIEWS' 32 21 895 43 29 $blue $true|Out-Null
Text $s 'From production overview to individual serial results.' 32 78 895 25 17 $gray $true|Out-Null
$l=$s.Shapes.AddShape(1,32,119,58,3);$l.Fill.ForeColor.RGB=$blue;$l.Line.Visible=0
CardHeader 40 136 '01' 'Production Overview' 'Check output, quality and machine performance.' $blue
CardHeader 488 136 '02' 'Live Machine & WO Status' 'See machine status and active work orders.' 0x849E16
CardHeader 40 319 '03' 'Work Order History' 'Search a WO. Check progress. Review past results.' $navy
CardHeader 488 319 '04' 'Result Detail' 'Open a production record to inspect one serial.' 0xB25F79

# Show the dashboard as a wide, focused crop of the original screenshot.
$original=$images[14]
$crop=$original.PictureFormat.Crop
$crop.ShapeWidth=402;$crop.ShapeHeight=82
$crop.PictureWidth=402;$crop.PictureHeight=[single](402*913/891)
$crop.PictureOffsetX=0;$crop.PictureOffsetY=[single](($crop.PictureHeight-82)/2-75)
$original.Left=55;$original.Top=207;$original.ZOrder(0)
Fit $images[21] 503 207 194 80
Fit $images[23] 710 207 194 80
Fit $images[47] 55 390 194 81
Fit $images[53] 263 390 194 81

# Editable measurement tiles: an explanatory diagram, without fabricated measurements.
$tileNames=@('Balance Planes','Vibration','Speed Range','Cycle Time')
for($i=0;$i -lt 4;$i++){
 $x=503+102*$i
 Box $s $x 393 96 70 0xFFFFFF|Out-Null
 $accent=0xB25F79
 if($i -eq 0){
  foreach($dx in 0,14){$sh=$s.Shapes.AddShape(9,($x+30+$dx),405,15,15);$sh.Fill.Visible=0;$sh.Line.ForeColor.RGB=$accent;$sh.Line.Weight=1.5}
 }elseif($i -eq 1){
  $points=@(@(25,415,34,415),@(34,415,40,404),@(40,404,48,423),@(48,423,55,410),@(55,410,65,410))
  foreach($v in $points){$sh=$s.Shapes.AddLine(($x+$v[0]),$v[1],($x+$v[2]),$v[3]);$sh.Line.ForeColor.RGB=$accent;$sh.Line.Weight=1.7}
 }elseif($i -eq 2){
  $sh=$s.Shapes.AddShape(9,($x+35),402,23,23);$sh.Fill.Visible=0;$sh.Line.ForeColor.RGB=$accent;$sh.Line.Weight=1.5
  $sh=$s.Shapes.AddLine(($x+46),414,($x+54),406);$sh.Line.ForeColor.RGB=$accent;$sh.Line.Weight=1.7
 }else{
  $sh=$s.Shapes.AddShape(9,($x+35),402,23,23);$sh.Fill.Visible=0;$sh.Line.ForeColor.RGB=$accent;$sh.Line.Weight=1.5
  $sh=$s.Shapes.AddLine(($x+46),407,($x+46),414);$sh.Line.ForeColor.RGB=$accent;$sh.Line.Weight=1.5
  $sh=$s.Shapes.AddLine(($x+46),414,($x+52),418);$sh.Line.ForeColor.RGB=$accent;$sh.Line.Weight=1.5
 }
 $t=Text $s $tileNames[$i] ($x+3) 439 90 19 10 $navy $true
 $t.TextFrame.TextRange.ParagraphFormat.Alignment=2
}
Text $s 'SERIAL-LEVEL MEASUREMENTS' 503 471 401 14 8.5 0xB25F79 $true|Out-Null
$s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text='Four views: Production Overview, Live Machine & Work Order Status, Work Order History, and Result Detail. Result Detail shows serial-level Balance Planes, Vibration, Speed Range and Cycle Time. The fourth panel is an editable explanatory diagram, not an application screenshot.'
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
$check.Slides.Item(4).Export('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide4.png','PNG',1920,1080)
Write-Output ('Saved in place. Slides: '+$check.Slides.Count)
$check.Close();$ppt.Quit()
