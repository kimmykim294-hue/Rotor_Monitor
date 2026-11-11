$ErrorActionPreference = 'Stop'

$source = Join-Path $PSScriptRoot 'PP_Rotor_Monitor_Guide.pptx'
$output = Join-Path $PSScriptRoot 'PP_Rotor_Monitor_Competition_Guide.pptx'
$work = Join-Path $PSScriptRoot '.pptx-guide-build'

if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
New-Item -ItemType Directory -Path $work | Out-Null
Copy-Item -LiteralPath $source -Destination (Join-Path $work 'source.zip')
Expand-Archive -LiteralPath (Join-Path $work 'source.zip') -DestinationPath (Join-Path $work 'package') -Force

$slides = @(
  @{ Title='ROTOR MONITOR'; Sub='Production Visibility & Traceability Platform'; Lines=@('ระบบติดตามสถานะเครื่องจักร ผลผลิต และ Work Order แบบ Real-time','สำหรับกระบวนการ Active Balance และ Auto Insert Magnet Rubber','[ใส่ชื่อทีม / แผนก / ผู้จัดทำ]  •  [วันที่นำเสนอ]') },
  @{ Title='ปัญหาที่เราอยากแก้'; Sub='เมื่อข้อมูลกระจาย การตัดสินใจก็ช้าตาม'; Lines=@('• สถานะเครื่องและผลผลิตต้องตรวจจากหลายจุด ทำให้เห็นปัญหาช้า','• การตามหา Serial / Work Order ย้อนหลังใช้เวลา และข้อมูลไม่อยู่ในมุมมองเดียว','• เหตุผิดปกติ เช่น WO เต็ม ปิดแล้ว หรือ Line Lock อาจเกิดซ้ำโดยไม่มีเจ้าของชัดเจน','• หัวหน้างานขาดภาพรวมเพื่อเทียบ Target, Actual, PASS/FAIL และสถานะไลน์','[แนะนำภาพ] Before: โทรถาม + Excel + เดินดูหน้างาน') },
  @{ Title='แนวคิดของ Rotor Monitor'; Sub='รวมข้อมูลการผลิตให้ “เห็นเร็ว หาเจอ และแก้ได้”'; Lines=@('SEE  • Dashboard ภาพรวมผลผลิตและสถานะเครื่องในหน้าเดียว','TRACE  • ค้น Work Order, Serial และประวัติผลตรวจย้อนหลัง','ACT  • แจ้ง Production Issues พร้อมขั้นตอน Acknowledge และ Resolve','CONNECT  • รับข้อมูลจากเครื่อง เชื่อม MES และอัปเดตหน้าเว็บแบบ Real-time','เป้าหมาย: ลดเวลาค้นข้อมูล ลดเวลาตอบสนอง และเพิ่มความน่าเชื่อถือของข้อมูล') },
  @{ Title='System & Data Flow'; Sub='ตั้งแต่หน้างานถึงผู้ตัดสินใจ'; Lines=@('1  Machine / Tester ส่ง Heartbeat และ Production Result','2  ASP.NET Core API ตรวจสอบข้อมูล กฎ Work Order และสถานะการผลิต','3  PostgreSQL เก็บ Event, Summary, Issue และ Audit Trail','4  เชื่อมข้อมูล Work Order / Archive กับ MES ตามความจำเป็น','5  React Web Dashboard รับข้อมูล Real-time ผ่าน SignalR','[แนะนำภาพ] วาง Architecture Diagram: Machine → API → DB/MES → Dashboard') },
  @{ Title='Overview Dashboard'; Sub='ภาพรวมที่ตอบคำถามสำคัญภายในไม่กี่วินาที'; Lines=@('• KPI ผลผลิต: Actual Output, PASS, FAIL และแนวโน้มตามช่วงเวลา','• เลือกช่วง Today / 7 Days / 30 Days','• สถานะ Fleet แบบ Live: Online, Offline, Idle, Maintenance, Alarm','• Production Output ตามเวลา และ Output by Machine','• Running Work Orders เทียบ Actual กับ Target','[วางภาพหน้าจอ] หน้า Overview — ครอปให้เห็น KPI + กราฟ + สถานะเครื่อง') },
  @{ Title='Machine Monitoring'; Sub='เจาะจากภาพรวมไปถึงเครื่องที่ต้องดูแล'; Lines=@('• ดูสถานะปัจจุบัน เครื่อง/ตำแหน่ง Work Order และข้อมูลการทำงาน','• ตรวจ Machine Load / RPM และสถิติสถานะย้อนหลัง','• ดู Production History และ Result History พร้อมตัวกรอง','• Heartbeat เกินเวลาที่กำหนด ระบบแสดง Offline อัตโนมัติ','• Alarm/สถานะสำคัญอัปเดตแบบ Real-time','[วางภาพหน้าจอ] Machine List + Machine Detail') },
  @{ Title='Work Order & Traceability'; Sub='ค้นครั้งเดียว เห็นความคืบหน้าและหลักฐานการผลิต'; Lines=@('• ค้น Work Order เพื่อเปรียบเทียบกระบวนการ Balance และ Insert','• แสดง Target, Actual, Progress, PASS/FAIL และเครื่องที่เกี่ยวข้อง','• กรองผลตาม Serial, Result, Shift และช่วงเวลา','• เปิดดู Result Detail ราย Event เพื่อสืบย้อนกลับ','• เรียกข้อมูลระยะยาวจาก MES Archive เมื่อจำเป็น','[วางภาพหน้าจอ] Query Work Order + Result Detail') },
  @{ Title='Production Issue Management'; Sub='จาก “พบปัญหา” ไปสู่ “ปิดปัญหาอย่างมีหลักฐาน”'; Lines=@('DETECT  ตรวจจับ WO Full / Closed และ Production Line Lock','ACKNOWLEDGE  ระบุว่ามีผู้รับผิดชอบกำลังตรวจสอบ','VERIFY  ยืนยัน Work Order ที่แก้ไขและตรวจผลหลังแก้','RESOLVE  บันทึก Note, เวลา และ Audit Trail ของการดำเนินการ','ผลลัพธ์: ลดเหตุซ้ำ ลดการสื่อสารตกหล่น และตรวจสอบย้อนหลังได้','[วางภาพหน้าจอ] Production Issues — เลือกเคสตัวอย่างที่เข้าใจง่าย') },
  @{ Title='การใช้งานเบื้องต้น'; Sub='Demo flow ที่แนะนำสำหรับวันนำเสนอ'; Lines=@('1  Login และเลือกกระบวนการ Balance / Insert','2  เปิด Overview เพื่อดู KPI, กราฟ และสถานะเครื่อง','3  คลิกเครื่องที่ผิดปกติ เพื่อดู Detail และ History','4  ค้น Work Order หรือ Serial เพื่อ Trace ผลการผลิต','5  เปิด Production Issues → Acknowledge → Verify → Resolve','Tip: ใช้ Demo case เดียวเล่าตั้งแต่แจ้งเตือนจนปิดปัญหา ภายใน 2–3 นาที') },
  @{ Title='คุณค่าต่อธุรกิจและเกณฑ์ประกวด'; Sub='เปลี่ยนจาก Feature ให้เป็นผลลัพธ์ที่วัดได้'; Lines=@('TIME  ลดเวลาตรวจสถานะ/ค้นประวัติ จาก [เดิม __ นาที] เหลือ [__ นาที]','QUALITY  ลดข้อมูลตกหล่น และมี Traceability / Audit Trail','PRODUCTIVITY  ลดการเดินตรวจและการรวบรวม Report แบบ Manual','RESPONSE  ลดเวลารับรู้และตอบสนองต่อเหตุผิดปกติ [__%]','SCALABILITY  รองรับหลายเครื่อง หลาย Work Order และหลาย Process','ก่อนส่งประกวด: เติม Baseline, ผลหลังใช้งาน, จำนวนผู้ใช้/เครื่อง และคำยืนยันจากหน้างาน') },
  @{ Title='SMARTER. GREENER. TOGETHER.'; Sub='Rotor Monitor — See faster. Trace easier. Act sooner.'; Lines=@('ขอบคุณครับ / Thank you','[ชื่อทีม]  •  [ผู้ติดต่อ]','Q&A') }
)

function New-TextShapeXml {
  param([int]$Id,[string]$Name,[long]$X,[long]$Y,[long]$W,[long]$H,[string[]]$Paragraphs,[int]$FontSize=2000,[string]$Color='243447',[bool]$Bold=$false,[string]$Align='l',[string]$Fill='FFFFFF',[int]$Transparency=100000)
  $body = New-Object System.Text.StringBuilder
  foreach ($line in $Paragraphs) {
    $safe = [System.Security.SecurityElement]::Escape([string]$line)
    $isBullet = $line.StartsWith('• ')
    $text = if ($isBullet) { $safe.Substring(2) } else { $safe }
    $bullet = if ($isBullet) { '<a:buChar char="•"/>' } else { '<a:buNone/>' }
    $margin = if ($isBullet) { 342900 } else { 0 }
    $indent = if ($isBullet) { -228600 } else { 0 }
    [void]$body.Append("<a:p><a:pPr algn=`"$Align`" marL=`"$margin`" indent=`"$indent`">$bullet</a:pPr><a:r><a:rPr lang=`"th-TH`" sz=`"$FontSize`" b=`"$([int]$Bold)`" dirty=`"0`"><a:solidFill><a:srgbClr val=`"$Color`"/></a:solidFill><a:latin typeface=`"Leelawadee UI`"/><a:ea typeface=`"Leelawadee UI`"/><a:cs typeface=`"Leelawadee UI`"/></a:rPr><a:t>$text</a:t></a:r><a:endParaRPr lang=`"th-TH`" sz=`"$FontSize`"/></a:p>")
  }
  return "<p:sp><p:nvSpPr><p:cNvPr id=`"$Id`" name=`"$Name`"/><p:cNvSpPr txBox=`"1`"/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=`"$X`" y=`"$Y`"/><a:ext cx=`"$W`" cy=`"$H`"/></a:xfrm><a:prstGeom prst=`"rect`"><a:avLst/></a:prstGeom><a:solidFill><a:srgbClr val=`"$Fill`"><a:alpha val=`"$Transparency`"/></a:srgbClr></a:solidFill><a:ln><a:noFill/></a:ln></p:spPr><p:txBody><a:bodyPr wrap=`"square`" lIns=`"90000`" tIns=`"50000`" rIns=`"90000`" bIns=`"50000`" anchor=`"t`"/><a:lstStyle/>$body</p:txBody></p:sp>"
}

for ($i=1; $i -le $slides.Count; $i++) {
  $path = Join-Path $work "package\ppt\slides\slide$i.xml"
  [xml]$xml = Get-Content -LiteralPath $path -Raw
  $ns = New-Object System.Xml.XmlNamespaceManager($xml.NameTable)
  $ns.AddNamespace('p','http://schemas.openxmlformats.org/presentationml/2006/main')
  $spTree = $xml.SelectSingleNode('//p:spTree',$ns)
  $textShapes = @($xml.SelectNodes('//p:sp[p:txBody]',$ns))
  foreach ($shape in $textShapes) { [void]$shape.ParentNode.RemoveChild($shape) }

  $s = $slides[$i-1]
  $cover = ($i -eq 1 -or $i -eq 11)
  if ($cover) {
    $items = @(
      (New-TextShapeXml 8001 'Guide Title' 850000 1700000 10500000 900000 @($s.Title) 3200 '005E9E' $true 'ctr'),
      (New-TextShapeXml 8002 'Guide Subtitle' 1250000 2750000 9700000 600000 @($s.Sub) 1900 '41566F' $false 'ctr'),
      (New-TextShapeXml 8003 'Guide Lines' 1600000 3650000 9000000 1500000 $s.Lines 1500 '5D6B78' $false 'ctr')
    )
  } else {
    $items = @(
      (New-TextShapeXml 8001 'Guide Title' 650000 420000 10500000 650000 @($s.Title) 2600 '005E9E' $true 'l'),
      (New-TextShapeXml 8002 'Guide Subtitle' 650000 1050000 10800000 500000 @($s.Sub) 1450 '5D6B78' $false 'l'),
      (New-TextShapeXml 8003 'Guide Body' 820000 1750000 10600000 4100000 $s.Lines 1750 '243447' $false 'l'),
      (New-TextShapeXml 8004 'Draft Label' 10000000 350000 1400000 320000 @('EDITABLE GUIDE') 900 'FFFFFF' $true 'ctr' '0078D4' 100000)
    )
  }
  foreach ($item in $items) {
    [xml]$wrapper = "<root xmlns:p=`"http://schemas.openxmlformats.org/presentationml/2006/main`" xmlns:a=`"http://schemas.openxmlformats.org/drawingml/2006/main`">$item</root>"
    $node = $xml.ImportNode($wrapper.DocumentElement.FirstChild,$true)
    [void]$spTree.AppendChild($node)
  }
  $settings = New-Object System.Xml.XmlWriterSettings
  $settings.Encoding = New-Object System.Text.UTF8Encoding($false)
  $settings.Indent = $false
  $writer = [System.Xml.XmlWriter]::Create($path,$settings); $xml.Save($writer); $writer.Close()
}

if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.GC]::Collect(); [System.GC]::WaitForPendingFinalizers()
$packageRoot = Join-Path $work 'package'
$outStream = [System.IO.File]::Open($output,[System.IO.FileMode]::CreateNew)
$archive = New-Object System.IO.Compression.ZipArchive($outStream,[System.IO.Compression.ZipArchiveMode]::Create,$false)
foreach ($file in [System.IO.Directory]::GetFiles($packageRoot,'*',[System.IO.SearchOption]::AllDirectories)) {
  $entryName = $file.Substring($packageRoot.Length + 1).Replace('\','/')
  $entry = $archive.CreateEntry($entryName,[System.IO.Compression.CompressionLevel]::Optimal)
  $entryStream = $entry.Open()
  $fileStream = [System.IO.File]::OpenRead($file)
  $fileStream.CopyTo($entryStream)
  $fileStream.Dispose(); $entryStream.Dispose()
}
$archive.Dispose(); $outStream.Dispose()
Remove-Item -LiteralPath $work -Recurse -Force
Write-Output $output
