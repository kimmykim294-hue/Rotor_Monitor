$ErrorActionPreference='Stop'
$deck=Join-Path $PSScriptRoot 'PP_Rotor_Monitor_Competition_v3.pptx'
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$s=$p.Slides.Item(19)
function Edit($id,$value,$size,$top,$height){
 foreach($a in $s.Shapes){if($a.Id -eq $id){
  $a.TextFrame.TextRange.Text=$value
  $a.TextFrame.TextRange.Font.Size=[single]$size
  $a.TextFrame.TextRange.ParagraphFormat.SpaceAfter=0
  $a.Top=[single]$top;$a.TextFrame.AutoSize=0;$a.TextFrame2.AutoSize=0;$a.Height=[single]$height
  return
 }}
 throw ('Missing shape '+$id)
}
Edit 2 'VALUE FOR OPERATIONS & BUSINESS' 29 26 38
Edit 3 'Less routine work. Fewer entry errors. Faster machine checks. MES-backed data.' 17 84 24
Edit 29 '01  STREAMLINE OPERATOR WORK' 10 167 15
Edit 30 'Eliminate Manual Recording' 21 198 28
Edit 31 'Production results are recorded automatically from connected machines. Operators no longer need paper logs or manual entry for these results.' 14 235 60
Edit 39 '02  IMPROVE DATA ACCURACY' 10 167 15
Edit 40 'Reduce Human Error' 21 198 28
Edit 41 'Results go directly from machines to the system, avoiding errors from manually entering, copying or calculating these results.' 14 235 60
Edit 46 '03  REDUCE TIME LOST ON MACHINE CHECKS' 10 332 15
Edit 47 'Find & Check Machines Faster' 21 363 28
Edit 48 'Live status shows which machines need attention. Locations saved by an Admin show where to go, so technicians spend less time searching and can check sooner.' 14 400 63
Edit 54 '04  USE MES AS A TRUSTED REFERENCE' 10 332 15
Edit 55 'Reliable Data Backed by MES' 21 363 28
Edit 56 'Check production quantities and historical results linked to MES. Use these records as a trusted reference when reviewing production.' 14 400 63
Edit 61 'No manual result logs. Fewer entry errors. Faster checks. MES-backed records.' 13 484 20
$notes=$s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange
$notes.Text+=[char]13+'Business value wording: no paper/manual entry is required for production results sent automatically by connected machines; this does not remove every operator task. Avoided human entry/copy/calculation errors are not a guarantee of error-free machine source data. Live status and saved location descriptions help reduce time spent finding and checking machines; no measured downtime reduction is claimed. Locations are entered by Admin or authorised users, not GPS. MES linkage provides an enterprise reference, not independent validation of every value.'
$p.Save();$p.Close()
$p=$ppt.Presentations.Open($deck,$true,$false,$false)
$s=$p.Slides.Item(19)
$s.Export((Join-Path $PSScriptRoot 'ppt_preview_v3/business_value19.png'),'PNG',1600,900)
foreach($a in $s.Shapes){if($a.Type -eq 17 -and $a.HasTextFrame -and $a.TextFrame.HasText -and $a.TextFrame2.TextRange.BoundHeight -gt $a.Height+1){Write-Output ('OVERFLOW '+$a.Id+' '+$a.TextFrame2.TextRange.BoundHeight+'/'+$a.Height)}}
Write-Output ('Saved page 19; total slides: '+$p.Slides.Count)
$p.Close();$ppt.Quit()
