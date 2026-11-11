$ErrorActionPreference='Stop'
$helper=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update_slide5.ps1'))
. ([scriptblock]::Create($helper.Substring(0,$helper.IndexOf('$ppt=New-Object'))))
function ById($s,$id){foreach($a in $s.Shapes){if($a.Id -eq $id){return $a}};throw 'Missing shape'}
function Fit($a,$x,$y,$w,$h){$a.LockAspectRatio=-1;$r=$a.Width/$a.Height;if($w/$h -gt $r){$a.Height=[single]$h}else{$a.Width=[single]$w};$a.Left=[single]($x+($w-$a.Width)/2);$a.Top=[single]($y+($h-$a.Height)/2)}
function SetText($s,$id,$value,$x,$y,$w,$h,$size){$a=ById $s $id;$a.TextFrame.TextRange.Text=$value;$a.Left=[single]$x;$a.Top=[single]$y;$a.Width=[single]$w;$a.TextFrame.TextRange.Font.Size=[single]$size;$a.TextFrame.AutoSize=0;$a.Height=[single]$h}
function KeepNotes($s){$full=($s.Shapes|Where-Object {$_.HasTextFrame -and $_.TextFrame.HasText}|ForEach-Object {$_.TextFrame.TextRange.Text}) -join [char]13;foreach($a in $s.NotesPage.Shapes){if($a.Type -eq 14 -and $a.PlaceholderFormat.Type -eq 2){$a.TextFrame.TextRange.Text+=[char]13+'Full explanation before readability edit:'+[char]13+$full;break}}}
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Read-only deck'}
foreach($s in $p.Slides){foreach($a in $s.Shapes){if($a.HasTextFrame -and $a.TextFrame.HasText){$t=$a.TextFrame.TextRange.Text;if($t -match 'Continued from page (\d+)'){$a.TextFrame.TextRange.Text=$t.Replace($Matches[0],('Continued from page '+($s.SlideIndex-1)))};if($t -match 'Page 13: search machine history'){$a.TextFrame.TextRange.Text='Page 12: search machine history. Page 13: open the details of one test.'};if($t -match 'breakdown on page 16'){$a.TextFrame.TextRange.Text=$t.Replace('page 16','page 15')}}}}
foreach($n in 12,13){$s=$p.Slides.Item($n);KeepNotes $s
 $photoIds=if($n -eq 12){@(2,19)}else{@(2,4)}
 $panelIds=if($n -eq 12){@(24,26)}else{@(14,15)}
 for($j=0;$j -lt 2;$j++){$x=32+456*$j;$b=ById $s $panelIds[$j];$b.Height=252;Fit (ById $s $photoIds[$j]) ($x+12) 181 416 208}
 $bottomIds=if($n -eq 12){@(29,37)}else{@(20,34)}
 foreach($id in $bottomIds){$b=ById $s $id;$b.Top=410;$b.Height=59}
 if($n -eq 12){foreach($id in 30,34,35,38,39,40){$a=ById $s $id;$a.Top+=30};SetText $s 36 'Latest 5 tests in the selected period.' 45 444 414 20 14;SetText $s 41 'Choose a period. Search the full serial or WO. Use Previous / Next.' 501 443 414 32 14}
 else{foreach($id in 22,24,27,36,37,38){$a=ById $s $id;$a.Top+=30};SetText $s 29 'Click a row or arrow to open that specific test.' 45 444 414 20 14;SetText $s 39 'Check identity, PASS / FAIL and measurements. Failure details appear when available.' 501 443 414 32 14}
}
$s=$p.Slides.Item(10);KeepNotes $s
$g1=ById $s 3;$g2=ById $s 9
$preserve=@(4,6,7,11,13,3,9,55,56,58)
for($i=$s.Shapes.Count;$i -ge 1;$i--){if($s.Shapes.Item($i).Id -notin $preserve){$s.Shapes.Item($i).Delete()}}
foreach($x in 32,488){Box $s $x 148 440 187 $pale|Out-Null}
Fit $g1 44 179 416 146;Fit $g2 500 179 416 146;$g1.ZOrder(0);$g2.ZOrder(0)
Text $s '6  RESULT - PASS / FAIL OVER TIME' 46 156 410 20 15 $blue $true|Out-Null
Text $s '7  PARAMETER - MEASUREMENT TRENDS' 502 156 410 20 15 $blue $true|Out-Null
$cards=@(@('8  CALCULATE','Counts entries into CALCULATE mode. Not completed calibrations.',0xB25F79),@('9  ALARM','Counts entries into Alarm mode. A continuing alarm counts once.',0x6060D9),@('10  MAINTENANCE','Counts entries into Maintenance mode, not repair time.',0x347EF5))
for($j=0;$j -lt 3;$j++){$x=32+304*$j;Box $s $x 347 288 116 0xFFFFFF|Out-Null;Text $s $cards[$j][0] ($x+14) 361 260 23 17 $cards[$j][2] $true|Out-Null;Text $s $cards[$j][1] ($x+14) 396 260 56 15 $gray|Out-Null}
$s=$p.Slides.Item(15);KeepNotes $s;Fit (ById $s 2) 40 149 488 315
$titles=@(21,26,34,39,44,50);$bodies=@(23,27,35,40,46,51)
$copy=@('See progress, results, shifts and machines for this WO.','Target, finished, remaining and pass rate. Finished quantity uses MES when available.','Each serial uses its latest result. Repeat Tests counts extra checks.','See tests and passed tests by shift. UNASSIGNED is outside shift hours.','See all machines used for this WO, including past assignments.','Search serial or machine ID. Filter PASS / FAIL. Click a result for details.')
for($j=0;$j -lt 6;$j++){$a=ById $s $titles[$j];$a.TextFrame.TextRange.Font.Size=[single]15;SetText $s $bodies[$j] $copy[$j] 609 (170+52*$j) 317 38 13}
$p.Save();$p.Close();$ppt.Quit()
$ppt=New-Object -ComObject PowerPoint.Application;$p=$ppt.Presentations.Open($deck,$true,$false,$false)
foreach($n in 10,12,13,15){$p.Slides.Item($n).Export((Join-Path $PSScriptRoot ('ppt_preview_v3/readability'+$n+'.png')),'PNG',1280,720)}
Write-Output ('Saved and reopened: '+$p.Slides.Count+' slides')
$p.Close();$ppt.Quit()
