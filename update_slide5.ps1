$ErrorActionPreference='Stop'
$deck='D:\Program_Dev\Rotor_Monitor\PP_Rotor_Monitor_Competition_v3.pptx'
$navy=0x4D301A;$blue=0xCE8700;$gray=0x7A6B60;$line=0xEDE4DB;$pale=0xFAF7F3;$teal=0x929300
function Text($s,$value,$x,$y,$w,$h,$size,$color,$bold=$false){
 $sh=$s.Shapes.AddTextbox(1,$x,$y,$w,$h);$sh.Line.Visible=0;$sh.Fill.Visible=0
 $sh.TextFrame.MarginLeft=0;$sh.TextFrame.MarginRight=0;$sh.TextFrame.MarginTop=0;$sh.TextFrame.MarginBottom=0
 $sh.TextFrame.WordWrap=-1;$sh.TextFrame.TextRange.Text=$value
 $sh.TextFrame.TextRange.Font.Name='Aptos';$sh.TextFrame.TextRange.Font.Size=[single]$size
 $sh.TextFrame.TextRange.Font.Color.RGB=$color;$sh.TextFrame.TextRange.Font.Bold=$(if($bold){-1}else{0})
 return $sh
}
function Box($s,$x,$y,$w,$h,$fill,$stroke=$line){
 $sh=$s.Shapes.AddShape(5,$x,$y,$w,$h);$sh.Adjustments.Item(1)=0.035
 $sh.Fill.ForeColor.RGB=$fill;$sh.Line.ForeColor.RGB=$stroke;$sh.Line.Weight=0.7
 return $sh
}
function Picture($s,$file,$x,$y,$w,$h,$cl=0,$ct=0,$cr=0,$cb=0){
 $path='C:\Users\yaosriou\Pictures\Screenshots\Screenshot 2026-11-10 '+$file+'.png'
 $sh=$s.Shapes.AddPicture($path,0,-1,$x,$y,-1,-1);$ow=$sh.Width;$oh=$sh.Height
 $sh.PictureFormat.CropLeft=[single]($ow*$cl);$sh.PictureFormat.CropTop=[single]($oh*$ct)
 $sh.PictureFormat.CropRight=[single]($ow*$cr);$sh.PictureFormat.CropBottom=[single]($oh*$cb)
 $sh.LockAspectRatio=-1;$ratio=[double]$sh.Width/$sh.Height
 if($w/$h -gt $ratio){$sh.Height=[single]$h}else{$sh.Width=[single]$w}
 $sh.Left=[single]($x+($w-$sh.Width)/2);$sh.Top=[single]($y+($h-$sh.Height)/2)
 $sh.Line.Visible=-1;$sh.Line.ForeColor.RGB=$line
 return $sh
}
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$s=$p.Slides.Item(5)
for($i=$s.Shapes.Count;$i -ge 1;$i--){$s.Shapes.Item($i).Delete()}
Text $s 'BASIC USER GUIDE' 40 27 800 18 10 $blue $true|Out-Null
Text $s 'Getting Started' 40 51 850 47 32 $navy $true|Out-Null
Text $s 'Four simple steps from live production to historical records.' 41 105 870 26 17 $gray|Out-Null

$titles=@('Sign In & Select','View Overview','Open a Machine','Trace a Work Order')
$descriptions=@("Log in and choose`rBalance or Insert.","Check output, PASS / FAIL`rand live machine status.","Select a machine to see`rits WO, results and history.","Search a WO to review`rprogress and past results.")
$labels=@('ACCESS','MONITOR','EXPLORE','TRACE')
for($i=0;$i -lt 4;$i++){
 $x=40+224*$i
 Box $s $x 180 208 284 0xFFFFFF|Out-Null
 Box $s ($x+1) 317 206 146 $pale $pale|Out-Null
 $circle=$s.Shapes.AddShape(9,($x+15),157,40,40);$circle.Line.Visible=0;$circle.Fill.ForeColor.RGB=$blue
 $num=Text $s ('0'+($i+1)) ($x+15) 166 40 22 16 0xFFFFFF $true
 $num.TextFrame.TextRange.ParagraphFormat.Alignment=2
 Text $s $labels[$i] ($x+68) 174 126 18 9.5 $blue $true|Out-Null
 Text $s $titles[$i] ($x+15) 217 185 32 18 $navy $true|Out-Null
 Text $s $descriptions[$i] ($x+15) 260 180 49 13 $gray|Out-Null
 if($i -lt 3){$arrow=$s.Shapes.AddShape(33,($x+209),173,14,12);$arrow.Fill.ForeColor.RGB=0xD8C9BB;$arrow.Line.Visible=0}
}

# Editable sign-in illustration, avoiding an invented screenshot of the login page.
Box $s 68 337 151 75 0xFFFFFF $line|Out-Null
$user=$s.Shapes.AddShape(9,80,350,21,21);$user.Fill.ForeColor.RGB=$blue;$user.Line.Visible=0
Text $s 'SIGN IN' 111 350 90 21 13 $navy $true|Out-Null
Box $s 81 382 124 7 0xEDE4DB 0xEDE4DB|Out-Null
Box $s 83 425 121 23 $navy $navy|Out-Null
$t=Text $s 'BALANCE  /  INSERT' 83 429 121 16 9 0xFFFFFF $true;$t.TextFrame.TextRange.ParagraphFormat.Alignment=2

Picture $s '112444' 278 333 180 111 0 0.05 0 0.57|Out-Null
Picture $s '113245' 502 333 180 111 0.158 0.395 0.518 0.355|Out-Null
Picture $s '113406' 726 333 180 111 0.148 0.37 0.437 0.24|Out-Null

Text $s 'START BROAD. DRILL DOWN.' 41 481 230 17 10 $blue $true|Out-Null
Text $s 'Overview  /  Machine details  /  Work order history' 284 478 635 23 13 $gray|Out-Null

$s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text='1. Sign in and select the Balance or Insert process. 2. Check the Overview for production output, PASS/FAIL and live fleet status. 3. Open a machine to review its current work order, results and history. 4. Search a work order to check production progress and historical records. The previous fifth Resolve step has been removed.'
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
$check.Slides.Item(5).Export('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide5.png','PNG',1920,1080)
Write-Output ('Saved in place. Slides: '+$check.Slides.Count)
$check.Close();$ppt.Quit()
