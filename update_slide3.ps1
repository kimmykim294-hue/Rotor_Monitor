$ErrorActionPreference='Stop'
$deck='D:\Program_Dev\Rotor_Monitor\PP_Rotor_Monitor_Competition_v3.pptx'
$src='C:\Users\yaosriou\Pictures\Screenshots'
$navy=0x4D301A;$blue=0xCE8700;$gray=0x7A6B60;$line=0xEDE4DB;$pale=0xFAF7F3
function Text($s,$value,$x,$y,$w,$h,$size,$color,$bold=$false){
 $sh=$s.Shapes.AddTextbox(1,$x,$y,$w,$h);$sh.Line.Visible=0;$sh.Fill.Visible=0
 $sh.TextFrame.MarginLeft=0;$sh.TextFrame.MarginRight=0;$sh.TextFrame.MarginTop=0;$sh.TextFrame.MarginBottom=0
 $sh.TextFrame.TextRange.Text=$value;$sh.TextFrame.TextRange.Font.Name='Aptos'
 $sh.TextFrame.TextRange.Font.Size=[single]$size;$sh.TextFrame.TextRange.Font.Color.RGB=$color
 $sh.TextFrame.TextRange.Font.Bold=$(if($bold){-1}else{0})
 return $sh
}
function Rule($s,$x,$y,$w){$sh=$s.Shapes.AddLine($x,$y,($x+$w),$y);$sh.Line.ForeColor.RGB=$line;return $sh}
function Panel($s,$x,$y,$w,$h,$fill){
 $sh=$s.Shapes.AddShape(5,$x,$y,$w,$h)
 $sh.Adjustments.Item(1)=0.04
 $sh.Fill.ForeColor.RGB=$fill;$sh.Line.ForeColor.RGB=$line;$sh.Line.Weight=0.7
 return $sh
}
function Badge($s,$n,$x,$y){
 $sh=$s.Shapes.AddShape(9,$x,$y,24,24);$sh.Line.Visible=0;$sh.Fill.ForeColor.RGB=$blue
 $t=Text $s $n $x ($y+4) 24 16 11 0xFFFFFF $true
 $t.TextFrame.TextRange.ParagraphFormat.Alignment=2
}
function Picture($s,$name,$x,$y,$w,$h,$cropLeft=0,$cropTop=0,$cropRight=0,$cropBottom=0){
 $path=Join-Path $src ('Screenshot 2026-11-10 '+$name+'.png')
 $sh=$s.Shapes.AddPicture($path,0,-1,$x,$y,-1,-1)
 $ow=$sh.Width;$oh=$sh.Height
 $sh.PictureFormat.CropLeft=[single]($ow*$cropLeft)
 $sh.PictureFormat.CropRight=[single]($ow*$cropRight)
 $sh.PictureFormat.CropTop=[single]($oh*$cropTop)
 $sh.PictureFormat.CropBottom=[single]($oh*$cropBottom)
 $sh.LockAspectRatio=-1
 $ratio=[double]$sh.Width/$sh.Height
 if($w/$h -gt $ratio){$sh.Height=[single]$h}else{$sh.Width=[single]$w}
 $sh.Left=[single]($x+($w-$sh.Width)/2);$sh.Top=[single]($y+($h-$sh.Height)/2)
 $sh.Line.Visible=-1;$sh.Line.ForeColor.RGB=$line;$sh.Line.Weight=0.65
 return $sh
}
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$s=$p.Slides.Item(3)
for($i=$s.Shapes.Count;$i -ge 1;$i--){$s.Shapes.Item($i).Delete()}
Text $s 'WHAT ROTOR MONITOR DOES' 40 24 700 17 9.5 $blue $true|Out-Null
Text $s 'Production, at a glance.' 40 46 850 45 32 $navy $true|Out-Null
Text $s 'One dashboard. Live updates. Full work order history.' 41 94 850 24 15 $gray|Out-Null

# Asymmetric composition: one hero screen, two supporting feature groups.
Panel $s 40 136 408 350 0xFFFFFF|Out-Null
Badge $s '01' 56 153
Text $s 'Production Overview' 91 152 330 28 21 $navy $true|Out-Null
Text $s 'See output, quality and machine performance.' 57 186 370 21 12 $gray|Out-Null
Picture $s '112444' 56 217 376 251 0 0 0 0.35|Out-Null

Panel $s 468 136 452 167 $pale|Out-Null
Badge $s '02' 484 150
Text $s 'Live Machine & WO Status' 519 149 380 27 20 $navy $true|Out-Null
Text $s 'Know what is running, right now.' 485 180 408 20 12 $gray|Out-Null
Picture $s '113245' 484 208 202 67 0.158 0.395 0.518 0.355|Out-Null
Picture $s '113312' 702 208 202 67 0.158 0.31 0.437 0.46|Out-Null
Text $s 'MACHINE STATUS' 484 281 202 14 8.5 $gray $true|Out-Null
Text $s 'ACTIVE WORK ORDERS' 702 281 202 14 8.5 $gray $true|Out-Null

Panel $s 468 319 452 167 $pale|Out-Null
Badge $s '03' 484 333
Text $s 'Work Order History' 519 332 380 27 20 $navy $true|Out-Null
Text $s 'Search a WO. Check progress. Review past results.' 485 363 408 20 12 $gray|Out-Null
Picture $s '113406' 484 391 202 67 0.148 0.37 0.437 0.24|Out-Null
Picture $s '113439' 702 391 202 67 0.034 0.785 0.043 0|Out-Null
Text $s 'WO PROGRESS' 484 464 202 14 8.5 $gray $true|Out-Null
Text $s 'PRODUCTION RECORDS' 702 464 202 14 8.5 $gray $true|Out-Null

$s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text='1. Production Overview: view overall production performance in one dashboard. 2. Live Machine & WO Status: follow machine status, output and active work orders in real time. 3. Work Order History: search a work order and review past production records. Screenshot examples supplied by the user; the five images remain embedded and editable in PowerPoint.'
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
$check.Slides.Item(3).Export('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide3.png','PNG',1920,1080)
$pics=0;foreach($sh in $check.Slides.Item(3).Shapes){if($sh.Type -eq 13){$pics++}}
Write-Output ('Saved in place. Slide count: '+$check.Slides.Count+'; images on slide 3: '+$pics)
$check.Close();$ppt.Quit()
