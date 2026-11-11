$ErrorActionPreference='Stop'
$helper=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update_slide5.ps1'))
. ([scriptblock]::Create($helper.Substring(0,$helper.IndexOf('$ppt=New-Object'))))
function Stroke($s,$x1,$y1,$x2,$y2,$color){$z=$s.Shapes.AddLine($x1,$y1,$x2,$y2);$z.Line.ForeColor.RGB=$color;$z.Line.Weight=1.8}
function Outline($s,$kind,$x,$y,$w,$h,$color){$z=$s.Shapes.AddShape($kind,$x,$y,$w,$h);$z.Fill.Visible=0;$z.Line.ForeColor.RGB=$color;$z.Line.Weight=1.8;return $z}
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$s=$p.Slides.Item(19)
for($i=$s.Shapes.Count;$i -ge 1;$i--){$s.Shapes.Item($i).Delete()}
Text $s 'AUTOMATIC RECORDS. EASIER CHECKS.' 32 26 896 43 29 $blue $true|Out-Null
Text $s 'Machine results, machine locations and MES records in one website.' 33 84 895 28 17 $gray|Out-Null
$z=$s.Shapes.AddShape(1,32,121,58,3);$z.Fill.ForeColor.RGB=$blue;$z.Line.Visible=0
$cards=@(
 @{X=32;Y=150;C=$blue;Fill=0xFDF8F2;Label='01  AUTOMATIC RECORDING';Title='No Manual Result Recording';Body="Results are saved automatically from connected machines.`rNo paper logs or manual entry for these results.";Icon='paper'},
 @{X=496;Y=150;C=0x849E16;Fill=0xF6FAF1;Label='02  FEWER COPYING MISTAKES';Title='No Retyping or Copying';Body="Machine results go straight to the system.`rThis avoids mistakes from retyping or copying results.";Icon='check'},
 @{X=32;Y=315;C=0x347EF5;Fill=0xF3F8FE;Label='03  SAVED MACHINE LOCATIONS';Title='Find the Right Machine';Body="See the location entered by an Admin on the website.`rTechnicians know where to go when a machine needs checking.";Icon='location'},
 @{X=496;Y=315;C=0xB25F79;Fill=0xFCF7FA;Label='04  MES IN THE SAME WEBSITE';Title='View MES Data Here';Body="Check work orders, production quantities and older MES results directly on this website.";Icon='link'}
)
foreach($card in $cards){
 $x=$card.X;$y=$card.Y;$c=$card.C
 Box $s $x $y 432 147 $card.Fill $card.Fill|Out-Null
 Text $s $card.Label ($x+20) ($y+17) 340 20 10 $c $true|Out-Null
 Text $s $card.Title ($x+20) ($y+52) 393 31 21 $navy $true|Out-Null
 $body=Text $s $card.Body ($x+20) ($y+92) 393 48 13 $gray
 $body.TextFrame.AutoSize=0;$body.TextFrame2.AutoSize=0
 $body.TextFrame.TextRange.ParagraphFormat.SpaceAfter=3
 $body.TextFrame.AutoSize=0;$body.Height=48
 while($body.TextFrame2.TextRange.BoundHeight -gt 48.5 -and $body.TextFrame.TextRange.Font.Size -gt 12){$body.TextFrame.TextRange.Font.Size=[single]($body.TextFrame.TextRange.Font.Size-0.2);$body.TextFrame.AutoSize=0;$body.Height=48}
 $ix=$x+376;$iy=$y+14
 switch($card.Icon){
  'paper' {
   Outline $s 1 $ix $iy 23 29 $c|Out-Null
   Stroke $s ($ix+5) ($iy+7) ($ix+17) ($iy+7) $c
   Stroke $s ($ix+5) ($iy+14) ($ix+13) ($iy+14) $c
   Stroke $s ($ix+17) ($iy+23) ($ix+33) ($iy+23) $c
   Stroke $s ($ix+28) ($iy+18) ($ix+33) ($iy+23) $c
   Stroke $s ($ix+28) ($iy+28) ($ix+33) ($iy+23) $c
  }
  'check' {
   Outline $s 9 $ix $iy 30 30 $c|Out-Null
   Stroke $s ($ix+7) ($iy+15) ($ix+13) ($iy+21) $c
   Stroke $s ($ix+13) ($iy+21) ($ix+24) ($iy+9) $c
  }
  'location' {
   Outline $s 9 ($ix+3) $iy 23 23 $c|Out-Null
   Outline $s 9 ($ix+11) ($iy+8) 7 7 $c|Out-Null
   Stroke $s ($ix+3) ($iy+13) ($ix+15) ($iy+33) $c
   Stroke $s ($ix+26) ($iy+13) ($ix+15) ($iy+33) $c
  }
  'link' {
   Outline $s 5 ($ix-2) ($iy+7) 23 15 $c|Out-Null
   Outline $s 5 ($ix+13) ($iy+7) 23 15 $c|Out-Null
   Stroke $s ($ix+10) ($iy+14.5) ($ix+24) ($iy+14.5) $c
  }
 }
}
Box $s 32 479 896 25 $navy $navy|Out-Null
$t=Text $s 'Recorded automatically. Located easily. Checked in one place.' 47 484 866 18 13 0xFFFFFF $true
$t.TextFrame.TextRange.ParagraphFormat.Alignment=2
$s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text='User clarification: there is NO manual recording for the production results automatically sent by connected machines. Avoid wording merely less manual recording for that flow. This is scoped to these results, not every operator activity. No retyping/copying is required in this flow; no claim that all possible source-data errors disappear. Machine location is manually entered by Admin (or other authorised users allowed by the implementation), then displayed on the website so technicians can find the physical machine. This is a saved location description, not GPS coordinates or live tracking. MES work orders, quantities and archive results can be checked directly through this website; the website provides access to MES records, not an independent guarantee that every value is correct. Source: Services/ProductionResultService.cs, Services/DashboardQueryService.cs, Services/MesProductionSyncService.cs, Services/MesArchiveService.cs, components/MachineLocation.jsx, pages/QueryWorkOrder.jsx. No invented numeric savings or downtime results.'
$bad=@()
foreach($sh in $s.Shapes){if($sh.Type -eq 17 -and $sh.HasTextFrame -and $sh.TextFrame.HasText){if($sh.TextFrame2.TextRange.BoundHeight -gt $sh.Height+1){$bad+=$sh.Name}}}
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
$check.Slides.Item(19).Export('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide19.png','PNG',1920,1080)
Write-Output ('Slide 19 saved in place. Overflow='+$bad.Count+'; total slides='+$check.Slides.Count)
$check.Close();$ppt.Quit()
