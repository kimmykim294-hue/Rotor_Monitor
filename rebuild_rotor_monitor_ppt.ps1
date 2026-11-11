$ErrorActionPreference = 'Stop'
$template = 'D:\Kim\เอกสาร\PP_Rotor_Monitor.pptx'
$output = 'D:\Program_Dev\Rotor_Monitor\PP_Rotor_Monitor_Competition_v3.pptx'
$preview = 'D:\Program_Dev\Rotor_Monitor\ppt_preview_v3'

$blue = 0xD47A00 # RGB(0,122,212) in Office BGR
$navy = 0x5A321F # RGB(31,50,90)
$dark = 0x443424 # RGB(36,52,68)
$muted = 0x786B5D # RGB(93,107,120)
$light = 0xFAF7F3 # RGB(243,247,250)
$line = 0xE5D8CC # RGB(204,216,229)
$green = 0x849E16 # RGB(22,158,132)
$orange = 0x347EF5 # RGB(245,126,52)
$red = 0x4B46D9 # RGB(217,70,75)
$white = 0xFFFFFF

function Add-Text($slide,$text,$x,$y,$w,$h,$size=18,$color=$dark,$bold=$false,$align=1) {
  $sh = $slide.Shapes.AddTextbox(1,$x,$y,$w,$h)
  $sh.Line.Visible = 0; $sh.Fill.Visible = 0
  $sh.TextFrame.MarginLeft=0; $sh.TextFrame.MarginRight=0; $sh.TextFrame.MarginTop=0; $sh.TextFrame.MarginBottom=0
  $sh.TextFrame.WordWrap = -1
  $sh.TextFrame.TextRange.Text = $text
  $sh.TextFrame.TextRange.Font.Name = 'Tahoma'
  $sh.TextFrame.TextRange.Font.NameFarEast = 'Tahoma'
  $sh.TextFrame.TextRange.Font.NameComplexScript = 'Tahoma'
  $sh.TextFrame.TextRange.Font.Size = [single]$size
  $sh.TextFrame.TextRange.Font.Bold = [int]$bold
  $sh.TextFrame.TextRange.Font.Color.RGB = $color
  $sh.TextFrame.TextRange.ParagraphFormat.Alignment = $align
  $sh.TextFrame2.TextRange.Font.Name = 'Tahoma'
  $sh.TextFrame2.TextRange.Font.NameComplexScript = 'Tahoma'
  $sh.TextFrame2.TextRange.Font.Size = [single]$size
  return $sh
}
function Add-Box($slide,$x,$y,$w,$h,$fill=$white,$radius=$true,$border=$line) {
  $kind = 1
  $sh=$slide.Shapes.AddShape($kind,$x,$y,$w,$h)
  $sh.Fill.ForeColor.RGB=$fill; $sh.Fill.Transparency=0
  $sh.Line.ForeColor.RGB=$border; $sh.Line.Weight=1
  return $sh
}
function Add-Title($slide,$title,$sub) {
  Add-Text $slide $title 32 25 720 40 26 $navy $true | Out-Null
  Add-Text $slide $sub 32 76 860 28 15 $muted $false | Out-Null
  $bar=$slide.Shapes.AddShape(1,32,103,58,3);$bar.Line.Visible=0;$bar.Fill.ForeColor.RGB=$blue
}
function Add-Card($slide,$x,$y,$w,$h,$kicker,$title,$body,$accent=$blue) {
  $card=Add-Box $slide $x $y $w $h $white $true $line
  $stripe=$slide.Shapes.AddShape(1,$x,$y,5,$h);$stripe.Line.Visible=0;$stripe.Fill.ForeColor.RGB=$accent
  Add-Text $slide $kicker ($x+18) ($y+14) ($w-30) 18 11 $accent $true | Out-Null
  Add-Text $slide $title ($x+18) ($y+40) ($w-30) 44 18 $navy $true | Out-Null
  Add-Text $slide $body ($x+18) ($y+91) ($w-32) ($h-96) 15 $muted $false | Out-Null
}
function Clear-Slide($slide) {
  for($i=$slide.Shapes.Count;$i -ge 1;$i--){$slide.Shapes.Item($i).Delete()}
}

$ppt=New-Object -ComObject PowerPoint.Application
$ppt.Visible = -1
$pres=$ppt.Presentations.Open($template,$false,$false,$false)
# Remove inherited sample placeholders as well as slide-level placeholders.
foreach($design in $pres.Designs){
  foreach($layout in $design.SlideMaster.CustomLayouts){
    for($i=$layout.Shapes.Count;$i -ge 1;$i--){
      $shape=$layout.Shapes.Item($i)
      if($shape.Type -eq 14 -and $shape.PlaceholderFormat.Type -notin @(13,14,15,16)){$shape.Delete()}
      elseif($shape.HasTextFrame -and $shape.TextFrame.HasText -and $shape.TextFrame.TextRange.Text -match 'Page Title|Content goes here'){$shape.Delete()}
    }
  }
  for($i=$design.SlideMaster.Shapes.Count;$i -ge 1;$i--){
    $shape=$design.SlideMaster.Shapes.Item($i)
    if($shape.HasTextFrame -and $shape.TextFrame.HasText -and $shape.TextFrame.TextRange.Text -match 'Page Title|Content goes here'){$shape.Delete()}
  }
}
while($pres.Slides.Count -gt 10){$pres.Slides.Item($pres.Slides.Count).Delete()}
foreach($slideIndex in 2..9){$pres.Slides.Item($slideIndex).CustomLayout=$pres.Slides.Item(2).CustomLayout}

# Cover
$s=$pres.Slides.Item(1)
foreach($sh in $s.Shapes){if($sh.HasTextFrame){if($sh.Name -like '*1'){ $sh.TextFrame.TextRange.Text='ROTOR MONITOR' } else { $sh.TextFrame.TextRange.Text='Production Visibility & Traceability Platform  |  [ชื่อทีม / แผนก]  |  2026' };$sh.TextFrame.TextRange.Font.Name='Leelawadee UI'}}

# 2: Problem
$s=$pres.Slides.Item(2);Clear-Slide $s;Add-Title $s 'ทำไมต้องมี Rotor Monitor' 'จากข้อมูลที่กระจาย สู่การตัดสินใจที่เร็วและมีหลักฐาน'
Add-Card $s 38 132 270 260 'PAIN POINT 01' 'เห็นปัญหาช้า' "ต้องเดินดูเครื่องหรือถามหลายคน`r`nสถานะและผลผลิตไม่อยู่ในหน้าเดียว" $red
Add-Card $s 345 132 270 260 'PAIN POINT 02' 'ค้นย้อนหลังยาก' "การตาม Work Order / Serial ใช้เวลา`r`nข้อมูลกระจายและเทียบกันลำบาก" $orange
Add-Card $s 652 132 270 260 'PAIN POINT 03' 'แก้แล้วไม่มีร่องรอย' "เหตุ WO เต็ม ปิดแล้ว หรือ Line Lock`r`nไม่มี workflow และ audit trail ชัดเจน" $blue
$call=Add-Box $s 38 414 884 52 $light $true $line;Add-Text $s 'โจทย์ของเรา  →  ทำอย่างไรให้หน้างาน “เห็นเร็ว • หาเจอ • แก้ได้” จากจุดเดียว' 58 430 840 23 15 $navy $true 2 | Out-Null

# 3: Solution
$s=$pres.Slides.Item(3);Clear-Slide $s;Add-Title $s 'Rotor Monitor ทำอะไร' 'Web platform สำหรับติดตามการผลิตแบบ Real-time และสืบย้อนกลับได้'
Add-Card $s 38 132 205 255 '01  SEE' 'เห็นภาพรวม' "KPI ผลผลิต`r`nสถานะเครื่องแบบ Live`r`nกราฟและ Running WO" $blue
Add-Card $s 264 132 205 255 '02  TRACE' 'ค้นและสืบย้อน' "Work Order / Serial`r`nประวัติ PASS–FAIL`r`nผลรายเครื่องและราย Event" $green
Add-Card $s 490 132 205 255 '03  ACT' 'จัดการปัญหา' "ตรวจจับ Production Issue`r`nAcknowledge / Verify`r`nResolve พร้อม Audit Trail" $orange
Add-Card $s 716 132 205 255 '04  CONNECT' 'เชื่อมข้อมูล' "Machine Heartbeat`r`nProduction Result`r`nMES และ SignalR Real-time" $navy
Add-Text $s 'รองรับ 2 กระบวนการ:  ACTIVE BALANCE  +  AUTO INSERT MAGNET RUBBER' 38 420 884 30 14 $blue $true 2 | Out-Null

# 4: Architecture
$s=$pres.Slides.Item(4);Clear-Slide $s;Add-Title $s 'System & Data Flow' 'ข้อมูลเดินทางจากเครื่องจักร ไปยังฐานข้อมูลและผู้ใช้งานอย่างไร'
$labels=@(@('MACHINE / TESTER','Heartbeat + Result',$blue),@('ASP.NET CORE API','Validate + Business Rules',$navy),@('POSTGRESQL','Events + Summary + Audit',$green),@('WEB DASHBOARD','React + SignalR',$orange))
$xs=@(38,270,502,734)
for($i=0;$i -lt 4;$i++){Add-Card $s $xs[$i] 170 188 145 ('STEP 0'+($i+1)) $labels[$i][0] $labels[$i][1] $labels[$i][2];if($i -lt 3){$a=$s.Shapes.AddShape(33,($xs[$i]+193),220,34,34);$a.Fill.ForeColor.RGB=$light;$a.Line.ForeColor.RGB=$line}}
Add-Text $s 'MES / Work Order Service' 315 360 330 28 14 $navy $true 2 | Out-Null
Add-Text $s 'ดึงข้อมูล WO เมื่อจำเป็น  •  เรียก Archive ระยะยาว  •  ลดการกรอกข้อมูลซ้ำ' 215 397 530 28 12 $muted $false 2 | Out-Null
$v=$s.Shapes.AddLine(480,320,480,355);$v.Line.ForeColor.RGB=$blue;$v.Line.Weight=2;$v.Line.EndArrowheadStyle=3

# 5: Screens/features
$s=$pres.Slides.Item(5);Clear-Slide $s;Add-Title $s 'สิ่งที่เว็บแสดงได้' 'จากภาพรวมโรงงาน ไปถึงข้อมูลรายเครื่องและรายชิ้นงาน'
Add-Card $s 38 132 420 140 'OVERVIEW' 'Production Dashboard' "Actual Output • PASS / FAIL • Trend`r`nFleet Status • Output by Machine • Running WO" $blue
Add-Card $s 502 132 420 140 'MACHINE' 'Machine Monitoring' "Online / Offline / Idle / Alarm`r`nMachine Load • RPM • History • Location" $green
Add-Card $s 38 295 420 140 'TRACEABILITY' 'Work Order & Result' "Target vs Actual • Progress • Shift`r`nค้น Serial • Result Detail • MES Archive" $navy
Add-Card $s 502 295 420 140 'ACTION' 'Production Issues' "WO Full / Closed • Line Lock`r`nAcknowledge • Verify • Resolve • Audit" $orange

# 6: Usage
$s=$pres.Slides.Item(6);Clear-Slide $s;Add-Title $s 'การใช้งานเบื้องต้น' 'Demo flow 2–3 นาที ที่เล่าได้ครบตั้งแต่เห็นปัญหาจนปิดงาน'
$steps=@(@('1','LOGIN','เข้าสู่ระบบและเลือก Process'),@('2','OVERVIEW','ดู KPI กราฟ และสถานะเครื่อง'),@('3','DRILL DOWN','คลิกเครื่องเพื่อดู Detail / History'),@('4','TRACE','ค้น Work Order หรือ Serial'),@('5','RESOLVE','จัดการ Issue และบันทึกผล'))
for($i=0;$i -lt 5;$i++){$x=38+($i*177);$c=Add-Box $s $x 165 150 185 $white $true $line;$num=$s.Shapes.AddShape(9,$x+49,142,52,52);$num.Fill.ForeColor.RGB=$blue;$num.Line.Visible=0;Add-Text $s $steps[$i][0] ($x+49) 153 52 24 17 $white $true 2|Out-Null;Add-Text $s $steps[$i][1] ($x+12) 222 126 24 12 $blue $true 2|Out-Null;Add-Text $s $steps[$i][2] ($x+16) 260 118 55 11.5 $muted $false 2|Out-Null;if($i -lt 4){$l=$s.Shapes.AddLine($x+151,234,$x+176,234);$l.Line.ForeColor.RGB=$line;$l.Line.Weight=2;$l.Line.EndArrowheadStyle=3}}
Add-Text $s 'Demo tip: ใช้เคสเดียวต่อเนื่อง เช่น Alarm → Machine Detail → Trace WO → Resolve Issue' 75 405 810 30 13 $navy $true 2|Out-Null

# 7: Realtime/trace
$s=$pres.Slides.Item(7);Clear-Slide $s;Add-Title $s 'จุดเด่นเชิงระบบ' 'ออกแบบเพื่อการใช้งานจริง ไม่ใช่แค่หน้าจอรายงาน'
Add-Card $s 38 132 270 260 'REAL-TIME' 'รู้ทันสถานการณ์' "SignalR ส่งสถานะและผลผลิตทันที`r`nHeartbeat หาย ระบบเปลี่ยนเป็น Offline`r`nลดการ Refresh และการเดินตรวจ" $blue
Add-Card $s 345 132 270 260 'RELIABLE DATA' 'ข้อมูลมีความหมาย' "แยก Attempt, Successful Output และ Issue`r`nคำนวณ Shift ตามเวลาโรงงาน`r`nเก็บ Summary รองรับข้อมูลระยะยาว" $green
Add-Card $s 652 132 270 260 'TRACEABLE ACTION' 'ตรวจสอบย้อนหลัง' "ทุก Result มี Event Detail`r`nIssue มีสถานะและผู้ดำเนินการ`r`nบันทึก Action เป็น Audit Trail" $orange

# 8: Value
$s=$pres.Slides.Item(8);Clear-Slide $s;Add-Title $s 'คุณค่าที่เกิดกับหน้างานและธุรกิจ' 'ก่อนส่งประกวด ให้แทนค่าช่อง [ ] ด้วยผลวัดจริง'
Add-Card $s 38 132 420 140 'TIME' 'ค้นข้อมูลเร็วขึ้น' "จาก [  __ นาที  ]  →  [  __ นาที  ]`r`nวัดจากการค้น WO / Serial เคสเดียวกัน" $blue
Add-Card $s 502 132 420 140 'RESPONSE' 'ตอบสนองปัญหาเร็วขึ้น' "เวลารับรู้เหตุผิดปกติลดลง [ __% ]`r`nมี Owner และ workflow ชัดเจน" $orange
Add-Card $s 38 295 420 140 'PRODUCTIVITY' 'ลดงาน Manual' "ลดการเดินตรวจ / รวม Excel / ทำ Report`r`nประหยัด [ __ ชั่วโมง/เดือน ]" $green
Add-Card $s 502 295 420 140 'QUALITY' 'ข้อมูลน่าเชื่อถือขึ้น' "Traceability และ Audit Trail`r`nลดข้อมูลตกหล่นหรือค้นไม่พบ [ __% ]" $navy

# 9: Competition close
$s=$pres.Slides.Item(9);Clear-Slide $s;Add-Title $s 'เรื่องที่ควรเติมก่อนขึ้นเวที' 'หลักฐานเล็กน้อย จะทำให้โครงการดูแข็งแรงกว่าการเล่า Feature อย่างเดียว'
Add-Card $s 38 140 270 245 'EVIDENCE 01' 'Before / After' "ภาพวิธีทำงานเดิมเทียบกับเว็บ`r`nเวลาเดิม vs เวลาใหม่`r`nปัญหาที่ลดลงจริง" $blue
Add-Card $s 345 140 270 245 'EVIDENCE 02' 'Adoption' "จำนวนเครื่องที่เชื่อมต่อ`r`nจำนวนผู้ใช้งาน / แผนก`r`nจำนวน Result ต่อวัน" $green
Add-Card $s 652 140 270 245 'EVIDENCE 03' 'Next Step' "ขยาย Process / Line`r`nNotification และ Analytics`r`nมาตรฐานข้อมูลร่วมกับ MES" $orange
Add-Text $s 'ประโยคปิด: Rotor Monitor เปลี่ยนข้อมูลจากเครื่องจักร ให้กลายเป็นการตัดสินใจที่เร็วและตรวจสอบได้' 55 420 850 34 14 $navy $true 2|Out-Null

# Ending
$s=$pres.Slides.Item(10)
for($i=$s.Shapes.Count;$i -ge 1;$i--){$sh=$s.Shapes.Item($i);if($sh.HasTextFrame){if($sh.TextFrame.HasText){$sh.Delete()}}}
Add-Text $s 'SMARTER. GREENER. TOGETHER.' 120 150 720 65 30 $blue $true 2|Out-Null
Add-Text $s 'Rotor Monitor  —  See faster. Trace easier. Act sooner.' 150 235 660 35 17 $navy $false 2|Out-Null
Add-Text $s 'THANK YOU  •  Q&A' 250 320 460 30 14 $muted $true 2|Out-Null

if(Test-Path $output){Remove-Item $output -Force}
$pres.SaveAs($output,24)
if(Test-Path $preview){Remove-Item $preview -Recurse -Force};New-Item -ItemType Directory $preview|Out-Null
foreach($n in 1..10){$pres.Slides.Item($n).Export((Join-Path $preview ("slide$n.png")),'PNG',1920,1080)}
$pres.Close();$ppt.Quit()
Write-Output $output
