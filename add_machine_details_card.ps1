$ErrorActionPreference='Stop'
$deck='D:\Program_Dev\Rotor_Monitor\PP_Rotor_Monitor_Competition_v3.pptx'
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$s=$p.Slides.Item(3)
$ids=@(19,20,21,22,23)
$sources=@()
foreach($sh in $s.Shapes){if($sh.Id -in $ids){$sources+=$sh}}
if($sources.Count -ne 5){throw 'Expected source card not found. No changes saved.'}
foreach($original in $sources){
 $copy=$original.Duplicate().Item(1)
 $copy.Left=[single]($original.Left+464)
 $copy.Top=[single]$original.Top
 switch($original.Id){
  20 {$copy.Fill.ForeColor.RGB=0x347EF5}
  21 {$copy.TextFrame.TextRange.Text='MACHINE DETAILS';$copy.TextFrame.TextRange.Font.Color.RGB=0x347EF5}
  22 {$copy.TextFrame.TextRange.Text='Individual Machine View'}
  23 {$copy.TextFrame.TextRange.Text="Current WO • Output • PASS / FAIL`rStatus Timeline • Production & Result History"}
 }
}
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
$check.Slides.Item(3).Export('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide3.png','PNG',1920,1080)
Write-Output ('Saved. Slides: '+$check.Slides.Count)
$check.Close();$ppt.Quit()
