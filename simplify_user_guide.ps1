$ErrorActionPreference='Stop'
$deck='D:\Program_Dev\Rotor_Monitor\PP_Rotor_Monitor_Competition_v3.pptx'
# Keep screenshots, numbered references, layout and source-backed speaker notes.
# Replace visible copy only, using the current user-edited slide shape IDs.
$copy=@{
6=@{
13='Overview — Production at a Glance';15='Choose a time period to see production results. Machine status always shows the latest update.'
26='Production Summary';29='See passed tests, failed tests, total tests, online machines, pass rate and average time per test. Testing the same serial again adds another test.'
36='Production Over Time';38='Green shows passed tests, red shows failed tests and orange shows the total. Today shows results by hour; 7 / 30 days shows results by day.'
44='Machine Status Now';46='Green: Online. Blue: Idle. Orange: Maintenance. Purple: CALCULATE. Red: Alarm. Grey: Offline. A machine also becomes Offline if it sends no update for over 2 minutes.'
48='NEXT';49='Choose Today / 7 / 30 days. The next page explains machine output and work orders.'
}
7=@{
9='Overview — Output, Speed & Work Orders';15='Continued from page 6 • see what each machine is producing and which work orders are running.'
34='Output by Machine';36='Compare the quantity produced by the 5 most recently updated machines. Click a machine to see more. The list is not a ranking of the highest producers.'
42='Machine Load — Speed';43='Shows average speed compared with 5,000 RPM. For example, 90% means about 4,500 RPM. This shows speed, not how much or how long the machine has worked.'
46='Running Work Orders';47='See up to 5 unfinished work orders, their targets and completed quantities. The bar shows progress towards the target. M/C shows how many machines are assigned to that WO.'
49='TRY IT';50='Click a machine for its details, or click a work order to check its progress.'
}
8=@{
11='Machines — Find & Check a Machine';14='Use the machine list to see what each machine is doing now.'
27='Choose How to View';28='Choose Machines to see each machine, or Work Orders to see machines grouped by job. Use Search or a status button to find what you need.'
35='Read a Machine Card';36='See the machine name and ID, location, status, today''s output, average time per test and current WO. Calibration requests shows how often CALCULATE mode was entered. Click the card for more.'
50='No update from the machine for over 2 minutes → Offline.'
52='NEXT';53='The next page shows the Work Orders tab and the machines working on each job.'
}
9=@{
18='Work Orders — See Each Job & Its Machines';21='Continued from page 8 • choose Work Orders to group machines by their current job.'
37='View Machines by Job';39='See the work orders currently assigned to machines. Search by WO number, model or machine. Machines can still appear here when they are Offline.'
45='Check the Job Summary';47='See the WO number, model, machine count, machine statuses and quantity against the target. Pending means the MES quantity is not fully available yet.'
52='Group Total from MES';53='Each group shows its passed quantity from MES and the last update time. Expand the group to see the machines that worked on this job.'
56='Quantity from Each Machine';57='Local PASS shows passed serials recorded by this dashboard for each machine. It can differ from the MES group total. Rechecking the same serial does not add another piece.'
59='TRY IT';60='Expand a group to see its machines. Click a machine name to open its details.'
}
10=@{
11='Machine Details — Check One Machine';14='Click a machine card to see its performance and the work order assigned to it.'
25='Which Machine Am I Viewing?';26='The name and ID confirm the selected machine. Use Back to return to the previous page.'
35='Where Is the Machine?';37='See its saved location. An administrator or another authorised user can add or change it.'
43='How Is It Performing?';45='See its status, production area, program, output, average speed, pass rate, average test time and number of tests.'
51='What Job Is It Working On?';52='See the WO, model, part, operator, target, completed quantity and latest serial. The job total can include work done by other machines.'
55='Choose What to Check';57='Use the tabs to view test results, measurements, CALCULATE, alarms or maintenance. The next page explains each tab.'
61='TRY IT';63='Choose Today / 7 / 30 days to review production. Machine status stays up to date.'
}
11=@{
7='Machine Details — What Each Tab Shows';11='Continued from page 10 • choose a tab based on what you want to check.'
18='Result — Passed & Failed Tests';22='See passed and failed tests over time. The orange line is the total. Rechecking the same serial counts as another test.'
35='Parameter — Measurement Changes';36='Choose a measurement, such as vibration or speed, to see how its average changes over time. Point at the chart for more detail.'
40='CALCULATE — Times Entered';42='See how many times the machine entered CALCULATE mode. This does not mean calibration was completed.'
46='Alarm — Times Reported';47='See how many times the machine entered Alarm mode. The same continuing alarm is counted once, not once for every update.'
51='Maintenance — Times Entered';53='See how many times the machine entered Maintenance mode. This is a count, not the time spent repairing the machine.'
56='TIP';58='Each CALCULATE / Alarm / Maintenance tab has its own time-period buttons and Refresh.'
}
12=@{
6='Machine Details — Recent Test Results';11='Continued from page 11 • check the latest tests from the selected machine.'
21='The Latest 5 Tests';22='This table shows the 5 newest tests in the time period you selected. To see older tests, choose a longer period or open View Full History.'
23='What Does Each Row Tell Me?';24='See the time, operator, serial, WO, model, shift and PASS / FAIL result. The same serial can appear more than once if it was tested again.'
25='Where Can I See More?';26='Click a row or its arrow for that test''s details. Choose View Full History to search more results from this machine.'
28='NEXT';29='Page 13: search machine history. Page 14: open the details of one test.'
}
13=@{
17='Machine History — Find More Test Results';20='Continued from page 12 • View Full History opens a searchable list for this machine.'
27='11  Recent tests on the machine page';28='12  Searchable machine history'
35='A Quick Look';36='The machine page shows the latest 5 tests in your selected period.'
40='Search More Results';41='Choose a period, enter the full serial or WO number, and press Search. Use Previous / Next for more results. Only records still kept in the dashboard are available.'
43='TIP';44='Full History starts with Today. Choose 7 or 30 days if you need older results.'
}
14=@{
7='Result Detail — Understand One Test';11='Continued from page 13 • open a test result to see its serial and measurements.'
18='13  Click a result row';19='14  See the selected test'
27='Open the Test You Want';29='Click a row or its arrow. If a serial was tested several times, you will see the details of the test you selected.'
38='Check the Result & Measurements';39='See the serial, PASS / FAIL, machine, WO, operator and time. Review Balance Planes, Vibration, Speed Range and Cycle Time. Failure information appears when available.'
41='TRY IT';42='Open machine history → choose a test → check its details → Back to the list.'
}
15=@{
11='Work Order Search — Balance & Insert';14='Enter one WO number to check its progress through both processes.'
37='Find Your Work Order';39='Enter the WO number and press Search WO. Balance and Insert are shown side by side.'
45='Check Balance Progress';47='See completed quantity against the target, progress, latest PASS / FAIL serial counts, last result time and job status.'
53='Check Insert Progress';55='The Insert card shows the same information. No production data means no production record was found for this process.'
59='Open Details or Close a Job';60='View details opens that process. Authorised users can use Close process with a reason. Closing one process does not close the other.'
62='NEXT';63='Choose View details to see the work order breakdown on page 16.'
}
16=@{
7='Work Order Details — Progress & Test Results';9='Continued from page 15 • this example shows an Insert work order.'
21='One Job, One Process';23='Check this WO''s progress, results, shifts, machines and test history in one place.'
26='How Much Is Finished?';27='See target, completed quantity, quantity remaining and test pass rate. Completed quantity uses MES when available, otherwise machine records.'
34='Passed Serials & Rechecks';35='Latest PASS / FAIL shows each serial once, using its newest result. Repeat Tests shows extra tests of serials already checked.'
39='Which Shift Produced It?';40='See tests and passed tests for each shift. UNASSIGNED means the test was outside the set shift hours.'
44='Which Machines Worked on It?';46='See the names and IDs of machines that produced this WO, including those no longer assigned to it.'
50='Find an Individual Test';51='Search the full serial or machine ID, choose PASS / FAIL, or change the sort order. Click a row for its details.'
58='TIP';60='Balance and Insert use the same page layout. Back returns to the side-by-side view.'
}
17=@{
7='MES Archive — Find Older Records';9='Continued from page 16 • return to the WO search page to open older MES records.'
20='Open MES Archive';21='Select Load records from MES Archive to see the available production areas, machines and dates for this WO.'
22='Choose Where to Search';25='Select the group, station, line and machine that produced the job. The available dates help you search the right period.'
27='Why Might Details Be Missing?';28='Finishing a WO does not remove its details straight away. After the storage period ends, the dashboard keeps the job summary. Use MES Archive to look for older test records.'
34='NEXT';35='Load records from MES Archive → choose the production area and dates → Search MES.'
}
18=@{
14='MES Archive — Search & Read the Results';15='Continued from page 17 • these results come from the central MES system.'
21='Set Your Search';22='Choose the production area and a From / To time within the available dates. Search up to 60 minutes at a time with the current setting. Add a serial, log or operator if needed.'
25='Read the Results';27='See the test time, operator, serial, machine, model, PASS / FAIL and Log ID. Use Previous / Next to see more records.'
28='Can I Open Measurement Details?';29='This MES list shows test results, but does not open Balance Planes, Vibration, Speed Range or Cycle Time. Those details can be viewed from the dashboard while its test records are still available.'
34='TRY IT';35='Choose where and when to search → Search MES → review the returned records.'
}
}
$ppt=New-Object -ComObject PowerPoint.Application
$p=$ppt.Presentations.Open($deck,$false,$false,$false)
if($p.ReadOnly){throw 'Presentation is read-only.'}
$failures=@();$changed=0
foreach($n in 6..18){
 $s=$p.Slides.Item($n)
 foreach($id in $copy[$n].Keys){
  $sh=$null
  foreach($candidate in $s.Shapes){if($candidate.Id -eq $id){$sh=$candidate;break}}
  if(-not $sh -or -not $sh.HasTextFrame){throw "Missing expected text box on slide $n id $id"}
  $sh.TextFrame.AutoSize=0;$sh.TextFrame2.AutoSize=0;$sh.TextFrame.WordWrap=-1
  $sh.TextFrame.TextRange.Text=$copy[$n][$id]
  # Preserve the user layout; fit only where new wording needs a little more room.
  while(($sh.TextFrame2.TextRange.BoundHeight -gt $sh.Height+0.6 -or $sh.TextFrame2.TextRange.BoundWidth -gt $sh.Width+0.6) -and $sh.TextFrame.TextRange.Font.Size -gt 9.5){
   $sh.TextFrame.TextRange.Font.Size=[single]($sh.TextFrame.TextRange.Font.Size-0.2)
  }
  if($sh.TextFrame2.TextRange.BoundHeight -gt $sh.Height+1){$failures+="Slide $n / ID $id"}
  $changed++
 }
 $notes=$s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange
 $notes.Text='AUDIENCE: End users. Visible text uses plain English. Source-verified counting rules and technical qualifications are retained below for the presenter.'+"`r`n`r`n"+$notes.Text
}
$p.Save();$p.Close()
$check=$ppt.Presentations.Open($deck,$true,$false,$false)
foreach($n in 6..18){$check.Slides.Item($n).Export(('D:\Program_Dev\Rotor_Monitor\ppt_preview_v3\slide'+$n+'.png'),'PNG',1920,1080)}
Write-Output ('Updated text boxes='+$changed+'; layout issues='+$failures.Count+'; total slides='+$check.Slides.Count)
$failures|ForEach-Object{Write-Output $_}
$check.Close();$ppt.Quit()
