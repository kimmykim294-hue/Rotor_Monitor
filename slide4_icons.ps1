$ErrorActionPreference='Stop'
$helper=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update_slide5.ps1'))
. ([scriptblock]::Create($helper.Substring(0,$helper.IndexOf('$ppt=New-Object'))))
function Stroke($s,$x1,$y1,$x2,$y2,$color){$z=$s.Shapes.AddLine($x1,$y1,$x2,$y2);$z.Line.ForeColor.RGB=$color;$z.Line.Weight=1.7}
function Outline($s,$type,$x,$y,$w,$h,$color){$z=$s.Shapes.AddShape($type,$x,$y,$w,$h);$z.Fill.Visible=0;$z.Line.ForeColor.RGB=$color;$z.Line.Weight=1.6;return $z}
function Icon($s,$kind,$x,$y,$color){
 switch($kind){
  'bars' {foreach($v in @(@(0,15,8),@(11,6,17),@(22,0,23))){$z=$s.Shapes.AddShape(1,($x+$v[0]),($y+$v[1]),6,$v[2]);$z.Line.Visible=0;$z.Fill.ForeColor.RGB=$color};Stroke $s ($x-2) ($y+27) ($x+32) ($y+27) $color}
  'check' {Outline $s 9 $x $y 28 28 $color|Out-Null;Stroke $s ($x+7) ($y+14) ($x+12) ($y+19) $color;Stroke $s ($x+12) ($y+19) ($x+22) ($y+9) $color}
  'trend' {Stroke $s $x ($y+26) $x $y $color;Stroke $s $x ($y+26) ($x+31) ($y+26) $color;Stroke $s ($x+4) ($y+21) ($x+12) ($y+13) $color;Stroke $s ($x+12) ($y+13) ($x+20) ($y+17) $color;Stroke $s ($x+20) ($y+17) ($x+30) ($y+4) $color}
  'monitor' {Outline $s 1 $x $y 32 23 $color|Out-Null;Stroke $s ($x+16) ($y+23) ($x+16) ($y+30) $color;Stroke $s ($x+7) ($y+30) ($x+25) ($y+30) $color;Stroke $s ($x+6) ($y+16) ($x+13) ($y+8) $color;Stroke $s ($x+13) ($y+8) ($x+19) ($y+16) $color;Stroke $s ($x+19) ($y+16) ($x+26) ($y+10) $color}
  'status' {Outline $s 9 $x ($y+5) 22 22 $color|Out-Null;Outline $s 9 ($x+6) ($y+11) 10 10 $color|Out-Null;Stroke $s ($x+28) ($y+8) ($x+35) ($y+8) $color;Stroke $s ($x+28) ($y+16) ($x+35) ($y+16) $color;Stroke $s ($x+28) ($y+24) ($x+35) ($y+24) $color}
  'document' {Outline $s 1 ($x+3) $y 25 31 $color|Out-Null;foreach($dy in @(8,15,22)){Stroke $s ($x+9) ($y+$dy) ($x+23) ($y+$dy) $color}}
  'gauge' {Outline $s 9 ($x+1) $y 29 29 $color|Out-Null;Stroke $s ($x+15) ($y+15) ($x+25) ($y+6) $color}
  'speed' {Outline $s 9 ($x+8) $y 26 26 $color|Out-Null;Stroke $s ($x+21) ($y+13) ($x+29) ($y+5) $color;Stroke $s $x ($y+8) ($x+5) ($y+8) $color;Stroke $s ($x-3) ($y+16) ($x+5) ($y+16) $color;Stroke $s $x ($y+24) ($x+8) ($y+24) $color}
  'search' {Outline $s 9 $x $y 23 23 $color|Out-Null;Stroke $s ($x+20) ($y+20) ($x+31) ($y+31) $color}
  'progress' {Outline $s 1 $x ($y+8) 34 15 $color|Out-Null;$z=$s.Shapes.AddShape(1,($x+3),($y+11),20,9);$z.Line.Visible=0;$z.Fill.ForeColor.RGB=$color}
  'serial' {foreach($v in @(@(0,2),@(5,1),@(9,3),@(16,1),@(20,2),@(25,3),@(31,1))){$z=$s.Shapes.AddShape(1,($x+$v[0]),$y,$v[1],28);$z.Line.Visible=0;$z.Fill.ForeColor.RGB=$color}}
  'history' {Outline $s 9 ($x+2) $y 28 28 $color|Out-Null;Stroke $s ($x+16) ($y+5) ($x+16) ($y+14) $color;Stroke $s ($x+16) ($y+14) ($x+23) ($y+18) $color;Stroke $s $x ($y+2) $x ($y+10) $color;Stroke $s $x ($y+10) ($x+8) ($y+10) $color}
  'planes' {Outline $s 9 ($x-3) ($y+4) 22 22 $color|Out-Null;Outline $s 9 ($x+14) ($y+4) 22 22 $color|Out-Null}
  'wave' {foreach($v in @(@(-4,16,6,16),@(6,16,13,3),@(13,3,23,27),@(23,27,32,10),@(32,10,42,10))){Stroke $s ($x+$v[0]) ($y+$v[1]) ($x+$v[2]) ($y+$v[3]) $color}}
  'clock' {Outline $s 9 ($x+1) $y 29 29 $color|Out-Null;Stroke $s ($x+15) ($y+5) ($x+15) ($y+15) $color;Stroke $s ($x+15) ($y+15) ($x+23) ($y+21) $color}
 }
}
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$s=$p.Slides.Item(4)
for($i=$s.Shapes.Count;$i -ge 1;$i--){$s.Shapes.Item($i).Delete()}
Text $s 'DASHBOARD & TRACEABILITY VIEWS' 32 21 895 43 29 $blue $true|Out-Null
Text $s 'From production overview to individual serial results.' 32 78 895 25 17 $gray $true|Out-Null
$l=$s.Shapes.AddShape(1,32,119,58,3);$l.Fill.ForeColor.RGB=$blue;$l.Line.Visible=0
$cards=@(
 @{X=40;Y=136;N='01';Title='Production Overview';Sub='Check output, quality and machine performance.';Color=$blue;Labels=@('Output','PASS / FAIL','Trends','Machine Status');Icons=@('bars','check','trend','monitor')},
 @{X=488;Y=136;N='02';Title='Live Machine & WO Status';Sub='See machine status and active work orders.';Color=0x849E16;Labels=@('Live Status','Active WOs','Machine Load','RPM');Icons=@('status','document','gauge','speed')},
 @{X=40;Y=319;N='03';Title='Work Order History';Sub='Search a WO. Check progress. Review past results.';Color=$navy;Labels=@('Search WO','WO Progress','Search Serial','Past Results');Icons=@('search','progress','serial','history')},
 @{X=488;Y=319;N='04';Title='Result Detail';Sub='Open a production record to inspect one serial.';Color=0xB25F79;Labels=@('Balance Planes','Vibration','Speed Range','Cycle Time');Icons=@('planes','wave','gauge','clock')}
)
foreach($c in $cards){
 $x=$c.X;$y=$c.Y;$accent=$c.Color
 Box $s $x $y 432 167 $pale|Out-Null
 $circle=$s.Shapes.AddShape(9,($x+14),($y+13),25,25);$circle.Fill.ForeColor.RGB=$accent;$circle.Line.Visible=0
 $t=Text $s $c.N ($x+14) ($y+17) 25 16 10 0xFFFFFF $true;$t.TextFrame.TextRange.ParagraphFormat.Alignment=2
 Text $s $c.Title ($x+49) ($y+11) 368 27 20 $navy $true|Out-Null
 Text $s $c.Sub ($x+15) ($y+46) 404 24 12 $gray|Out-Null
 for($i=0;$i -lt 4;$i++){
  $tx=$x+15+102*$i
  Box $s $tx ($y+78) 96 74 0xFFFFFF|Out-Null
  Icon $s $c.Icons[$i] ($tx+32) ($y+88) $accent
  $t=Text $s $c.Labels[$i] ($tx+2) ($y+131) 92 17 9.7 $navy $true
  $t.TextFrame.TextRange.ParagraphFormat.Alignment=2
 }
}
$s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text='Icon overview of the four main views: production KPIs, live machine and work order status, work order history, and serial-level result detail. All icons and labels are editable PowerPoint shapes.'
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
$check.Slides.Item(4).Export('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide4.png','PNG',1920,1080)
$pics=0;foreach($sh in $check.Slides.Item(4).Shapes){if($sh.Type -eq 13){$pics++}}
Write-Output ('Saved in place. Slide 4 screenshot objects: '+$pics)
$check.Close();$ppt.Quit()
