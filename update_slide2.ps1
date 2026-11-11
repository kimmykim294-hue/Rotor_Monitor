$ErrorActionPreference='Stop'
$deck='D:\Program_Dev\Rotor_Monitor\PP_Rotor_Monitor_Competition_v3.pptx'
$preview='D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide2.png'
$navy=0x4D301A
$blue=0xCE8700
$teal=0x929300
$gray=0x7A6B60
$pale=0xFAF7F3
$line=0xEDE4DB
$white=0xFFFFFF

function Text($s,$value,$x,$y,$w,$h,$size,$color,$bold=$false){
  $sh=$s.Shapes.AddTextbox(1,$x,$y,$w,$h)
  $sh.Fill.Visible=0;$sh.Line.Visible=0
  $sh.TextFrame.MarginLeft=0;$sh.TextFrame.MarginRight=0;$sh.TextFrame.MarginTop=0;$sh.TextFrame.MarginBottom=0
  $sh.TextFrame.WordWrap=-1
  $sh.TextFrame.TextRange.Text=$value
  $sh.TextFrame.TextRange.Font.Name='Aptos'
  $sh.TextFrame.TextRange.Font.Size=[single]$size
  $sh.TextFrame.TextRange.Font.Bold= $(if($bold){-1}else{0})
  $sh.TextFrame.TextRange.Font.Color.RGB=$color
  $sh.TextFrame.TextRange.ParagraphFormat.SpaceAfter=8
  return $sh
}
function Box($s,$x,$y,$w,$h,$fill,$stroke=-1){
  $sh=$s.Shapes.AddShape(1,$x,$y,$w,$h)
  $sh.Fill.ForeColor.RGB=$fill
  if($stroke -lt 0){$sh.Line.Visible=0}else{$sh.Line.ForeColor.RGB=$stroke;$sh.Line.Weight=1}
  return $sh
}
function Line($s,$x1,$y1,$x2,$y2,$color,$weight=2){
  $sh=$s.Shapes.AddLine($x1,$y1,$x2,$y2)
  $sh.Line.ForeColor.RGB=$color;$sh.Line.Weight=[single]$weight
  return $sh
}
function Outline($s,$kind,$x,$y,$w,$h,$color){
  $sh=$s.Shapes.AddShape($kind,$x,$y,$w,$h)
  $sh.Fill.Visible=0;$sh.Line.ForeColor.RGB=$color;$sh.Line.Weight=2
  return $sh
}

$ppt=New-Object -ComObject PowerPoint.Application
$pres=$ppt.Presentations.Open($deck,$false,$false,$false)
if($pres.ReadOnly){throw 'The presentation is read-only. Close the open file before editing.'}
$s=$pres.Slides.Item(2)
for($i=$s.Shapes.Count;$i -ge 1;$i--){$s.Shapes.Item($i).Delete()}

Text $s 'PROJECT OBJECTIVE' 40 28 600 18 10 $blue $true|Out-Null
Text $s 'Rotor Dashboard' 40 54 850 53 34 $navy $true|Out-Null
Text $s 'One view. Every machine. Every work order.' 41 114 850 26 18 $gray|Out-Null
Box $s 40 154 880 1 $line|Out-Null

$xs=@(40,343,646)
for($i=0;$i -lt 3;$i++){
  $x=$xs[$i]
  Box $s $x 180 274 210 $pale|Out-Null
  Text $s ('0'+($i+1)) ($x+220) 198 36 20 11 $gray $true|Out-Null
}

# Live machine icon: monitor with a status pulse.
$x=60
Outline $s 1 $x 202 44 30 $blue|Out-Null
Line $s ($x+22) 232 ($x+22) 240 $blue|Out-Null
Line $s ($x+11) 241 ($x+33) 241 $blue|Out-Null
Line $s ($x+7) 219 ($x+15) 219 $blue|Out-Null
Line $s ($x+15) 219 ($x+20) 210 $blue|Out-Null
Line $s ($x+20) 210 ($x+26) 225 $blue|Out-Null
Line $s ($x+26) 225 ($x+31) 217 $blue|Out-Null
Line $s ($x+31) 217 ($x+37) 217 $blue|Out-Null
Text $s 'Live Machine Status' 60 267 239 30 20 $navy $true|Out-Null
Text $s "See Balance Rotor and`rInsert Magnet machines`rin real time." 60 310 235 72 16 $gray|Out-Null

# Output icon: paired result columns.
$x=363
Line $s $x 240 ($x+47) 240 $teal|Out-Null
Box $s ($x+4) 222 8 14 $blue|Out-Null
Box $s ($x+18) 209 8 27 $blue|Out-Null
Box $s ($x+32) 217 8 19 $teal|Out-Null
Text $s 'Output & Quality' 363 267 239 30 20 $navy $true|Out-Null
Text $s "Track output, PASS and FAIL`rfor each machine`ras production runs." 363 310 235 72 16 $gray|Out-Null

# Work-order history icon: document plus clock.
$x=666
Outline $s 1 $x 202 29 38 $blue|Out-Null
Line $s ($x+7) 212 ($x+22) 212 $blue 1.5|Out-Null
Line $s ($x+7) 219 ($x+19) 219 $blue 1.5|Out-Null
$clock=$s.Shapes.AddShape(9,($x+19),219,25,25);$clock.Fill.ForeColor.RGB=$pale;$clock.Line.ForeColor.RGB=$blue;$clock.Line.Weight=2
Line $s ($x+31.5) 224 ($x+31.5) 231.5 $blue 1.5|Out-Null
Line $s ($x+31.5) 231.5 ($x+37) 234 $blue 1.5|Out-Null
Text $s 'WO Progress & History' 666 267 242 30 20 $navy $true|Out-Null
Text $s "Check output by work order.`rReview past records across`rBalance and Insert stations." 666 310 235 72 16 $gray|Out-Null

Box $s 40 414 880 63 $navy|Out-Null
Text $s 'OUR GOAL' 58 429 97 17 10 0xF4CD90 $true|Out-Null
Text $s 'Monitor production live. Trace every work order.' 167 431 730 29 21 $white $true|Out-Null

$pres.Save()
$s.Export($preview,'PNG',1920,1080)
$pres.Close()
# Reopen the saved artifact to verify the actual file, not only the in-memory slide.
$verify=$ppt.Presentations.Open($deck,$true,$false,$false)
$verify.Slides.Item(2).Export($preview,'PNG',1920,1080)
Write-Output ('Saved in place. Slides: '+$verify.Slides.Count)
$verify.Close();$ppt.Quit()
