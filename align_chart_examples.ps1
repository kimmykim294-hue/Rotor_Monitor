$ErrorActionPreference='Stop'
$deck='D:\Program_Dev\Rotor_Monitor\PP_Rotor_Monitor_Competition_v3.pptx'
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
$s=$p.Slides.Item(11)
$g=$s.Shapes.Item('UserScreen_Annotated')
$range=$g.Ungroup()
$parts=@();for($i=1;$i -le $range.Count;$i++){$parts+=$range.Item($i)}
$targets=@(
 @('Picture 4','6',42,157,245,91),
 @('Picture 48','8',301,157,245,91),
 @('Picture 28','7',42,256,245,91),
 @('Picture 60','9',301,256,245,91),
 @('Picture 67','10',170,355,245,91)
)
$groups=@()
foreach($target in $targets){
 $pic=$parts|Where-Object {$_.Name -eq $target[0]}|Select-Object -First 1
 $label=$parts|Where-Object {$_.HasTextFrame -and $_.TextFrame.HasText -and $_.TextFrame.TextRange.Text -eq $target[1]}|Select-Object -First 1
 if(-not $pic -or -not $label){throw 'Expected chart/number not found.'}
 $dot=$parts|Where-Object {$_.Type -eq 1 -and $_.AutoShapeType -eq 9}|Sort-Object {[math]::Abs($_.Left-$label.Left)+[math]::Abs($_.Top-($label.Top-6))}|Select-Object -First 1
 $groups+=@{Names=@($pic.Name,$label.Name,$dot.Name);Target=$target}
}
foreach($item in $groups){
 $target=$item.Target
 $part=$s.Shapes.Range([object[]]$item.Names).Group()
 $part.Name='ChartExample_'+$target[1]
 $part.LockAspectRatio=-1;$ratio=[double]$part.Width/$part.Height
 if($target[4]/$target[5] -gt $ratio){$part.Height=[single]$target[5]}else{$part.Width=[single]$target[4]}
 $part.Left=[single]($target[2]+($target[4]-$part.Width)/2)
 $part.Top=[single]($target[3]+($target[5]-$part.Height)/2)
}
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
$check.Slides.Item(11).Export('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide11.png','PNG',1920,1080)
Write-Output ('Chart examples aligned. Total slides='+$check.Slides.Count)
$check.Close();$ppt.Quit()
