<#
  Runs the server BO (Mecwise.HR.Labelling.Server.LABELLING_BLZ) outside IIS against the real database,
  the way the platform calls it: DB and ClientSession set, then the public functions called by name.
  It loads the SITE's own platform DLLs (read only), so it also proves the BO - compiled against the
  older References copies - binds to what the site runs.

  Read-only checks run on -Photo (a loaded photo). Write checks run only with -Scratch: a throw-away
  photo (import one with label_import.py --no-ai) that this script switches to the use case ZZTEST,
  whose classes it creates itself - so the real CHILLI classes and photos are never touched.
  Remove the scratch photo afterwards with: label_import.py --remove <RUN_NO>

  Windows PowerShell 5.1 (the BO is .NET Framework):
    powershell -NoProfile -ExecutionPolicy Bypass -File server_harness.ps1 -Photo 2610000001 [-Scratch 2610000003]
#>
param(
    [string]$Photo = "2610000001",
    [string]$Scratch = ""
)
$ErrorActionPreference = "Stop"

$siteBin = "C:\LowCode\MecWiseHRV68_STD\MecWise.Blazor\APIServices\bin"
$uploads = "C:\LowCode\MecWiseHRV68_STD\MecWise.Blazor\Uploads"
$myDll = Join-Path $PSScriptRoot "..\Mecwise.HR.Labelling.Server\bin\Debug\Mecwise.HR.Labelling.Server.dll"
$connection = "Data Source=DESKTOP-9KCFIUQ\SQL2025;Initial Catalog=MecWiseHRV68_STD;Integrated Security=SSPI"

# Native libSkiaSharp.dll is found through PATH; managed DLLs from the site's bin.
$env:PATH = "$siteBin\x64;$siteBin;" + $env:PATH
[AppDomain]::CurrentDomain.add_AssemblyResolve({
    param($sender, $e)
    $name = (New-Object Reflection.AssemblyName($e.Name)).Name
    $path = Join-Path $siteBin ($name + ".dll")
    if (Test-Path $path) { return [Reflection.Assembly]::LoadFrom($path) }
    return $null
})
foreach ($n in "Newtonsoft.Json", "MecWise.Blazor.Common", "MecWise.Blazor.Api.DataAccess", "MecWise.Blazor.Api.Services", "SkiaSharp") {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $siteBin "$n.dll"))
}
[void][Reflection.Assembly]::LoadFrom((Resolve-Path $myDll))

$script:failed = 0
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FAIL  $what" -ForegroundColor Red; $script:failed++ }
}
function J($jobject) { return ($jobject.ToString() | ConvertFrom-Json) }
function Sql([string]$q) { return (sqlcmd -S "DESKTOP-9KCFIUQ\SQL2025" -d MecWiseHRV68_STD -E -C -h -1 -W -f o:65001 -Q "SET NOCOUNT ON; $q") }

function New-Bo([string]$user) {
    $db = New-Object MecWise.Blazor.Api.DataAccess.DBHelper($user, "SDA", 0, $connection, $false)
    $session = New-Object MecWise.Blazor.Common.SessionState
    $session.UserID = $user
    $session.CompCode = "SDA"
    $bo = New-Object Mecwise.HR.Labelling.Server.LABELLING_BLZ
    $bo.DB = $db
    $bo.ClientSession = $session
    return $bo
}
[Mecwise.HR.Labelling.Server.LABELLING_BLZ].GetField("_uploadRootForTests", [Reflection.BindingFlags]"NonPublic,Static").SetValue($null, $uploads)

# ---- read-only, on a loaded photo ------------------------------------------------------------
Write-Host "`nGetLabelling $Photo"
$bo = New-Bo "eplatform"
$t0 = Get-Date
$r = J ($bo.GetLabelling("SDA", "TLB", "GEN", $Photo))
$ms = [int]((Get-Date) - $t0).TotalMilliseconds
Check ($r.found -and -not $r.denied) "found, not denied ($ms ms)"
Check (-not $r.readOnly) "eplatform may edit (readOnly false)"
Check ($r.header.runNo -eq $Photo -and $r.header.useCase -eq "CHILLI") "header: $($r.header.file), $($r.header.useCase), $($r.header.status), '$($r.header.progress)'"
Check ($r.photo.img.StartsWith("data:image/jpeg;base64,") -and $r.photo.w -ge 1000 -and $r.photo.w -le 1600) "overview photo $($r.photo.w)x$($r.photo.h), $([int]($r.photo.img.Length / 1024)) KB as text $($r.photo.error)"
Check ($r.grid.cols * $r.grid.rows -eq $r.tiles.Count) "grid $($r.grid.cols)x$($r.grid.rows) = $($r.tiles.Count) tiles"
$boxes = ($r.tiles | ForEach-Object { $_.boxes.Count } | Measure-Object -Sum).Sum
$dbBoxes = [int](Sql "SELECT COUNT(*) FROM TRN_LABEL_BOX WHERE RUN_NO = N'$Photo'")
Check ($boxes -eq $dbBoxes) "boxes sent = boxes stored ($boxes)"
$tile = $r.tiles | Where-Object { $_.boxes.Count -gt 0 } | Select-Object -First 1
$b = $tile.boxes[0]
Check ($b.box.Count -eq 4 -and $b.box[2] -gt $b.box[0] -and $b.box[2] -le 1) "box as fractions: tile $($tile.no) $($b.cls) [$($b.box -join ', ')] $($b.src)"
Check (($r.classes | ForEach-Object { $_.code }) -join "," -eq "mosaic,yellowing,pest_damage") "classes: $(($r.classes | ForEach-Object { "$($_.code)($($_.used))" }) -join ' ')"

Write-Host "`nGetTile $Photo / tile $($tile.no)"
$g = J ($bo.GetTile("SDA", "TLB", "GEN", $Photo, [string]$tile.no))
Check ($g.ok -and $g.img.StartsWith("data:image/jpeg;base64,") -and $g.w -eq 640) "tile image $($g.w)x$($g.h), $([int]($g.img.Length / 1024)) KB as text $($g.error)"
$g = J ($bo.GetTile("SDA", "TLB", "GEN", $Photo, "999"))
Check (-not $g.ok -and $g.error -eq "Tile not found") "a tile that isn't there: '$($g.error)'"

Write-Host "`nRights"
$nobody = New-Bo "nobody_zz"
$d = J ($nobody.GetLabelling("SDA", "TLB", "GEN", $Photo))
Check ($d.denied) "a user with no rights is denied"
$d = J ($nobody.SaveTiles("SDA", "TLB", "GEN", $Photo, "[]"))
Check (-not $d.ok) "...and can't save: '$($d.message)'"

if (-not $Scratch) { Write-Host "`n(no -Scratch photo given: write checks skipped)"; Write-Host ("`n" + $(if ($failed) { "$failed CHECK(S) FAILED" } else { "ALL CHECKS PASSED" })); exit $failed }

# ---- writes, on the throw-away photo under use case ZZTEST ------------------------------------
Write-Host "`nScratch photo $Scratch (use case ZZTEST)"
[void](Sql "UPDATE TRN_LABEL SET USE_CASE = N'ZZTEST' WHERE COMP_CODE = N'SDA' AND DOC_TYPE = N'TLB' AND RUN_NO = N'$Scratch'; DELETE FROM TRN_LABEL_CLS WHERE COMP_CODE = N'SDA' AND DOC_TYPE = N'LCS' AND RUN_NO = N'ZZTEST';")
$bo = New-Bo "eplatform"

$c = J ($bo.SaveClasses("SDA", "ZZTEST", '[{"code":"aa","name":"Aa","colour":"#112233","active":true,"origCode":""},{"code":"bb","name":"Bb","colour":"not-a-colour","active":true,"origCode":""},{"code":"cc","name":"Cc","colour":"#445566","active":false,"origCode":""}]'))
Check ($c.ok -and $c.classes.Count -eq 3) "SaveClasses creates 3: $(($c.classes | ForEach-Object { "$($_.code) $($_.colour) $($_.active)" }) -join '; ')"
Check ($c.classes[1].colour -eq "#FFE800") "a bad colour falls back to the palette"
$c = J ($bo.SaveClasses("SDA", "ZZTEST", '[{"code":"aa","name":"A","colour":"#112233","active":true},{"code":"AA","name":"dup","colour":"#112233","active":true}]'))
Check (-not $c.ok -and $c.message -match "twice") "duplicate codes refused: '$($c.message)'"
$c = J ($bo.SaveClasses("SDA", "ZZTEST", '[{"code":"has space","name":"x","colour":"#112233","active":true}]'))
Check (-not $c.ok) "bad code refused: '$($c.message)'"

$s = J ($bo.GetLabelling("SDA", "TLB", "GEN", $Scratch))
$plants = $s.tiles | Where-Object { $_.status -eq "TO_DO" }
$ground = $s.tiles | Where-Object { $_.status -eq "NO_PLANTS" } | Select-Object -First 1
$t1 = $plants[0].no; $t2 = $plants[1].no; $t3 = $plants[2].no; $t4 = $plants[3].no; $t5 = $plants[4].no
$remark = "50%s off, it's ""quoted"" and %s twice; line2"
$payload = @(
    @{ no = $t1; status = "HAS_BOXES"; remark = $remark; boxes = @(
        @{ cls = "aa"; box = @(0.1, 0.1, 0.3, 0.3); src = "PERSON" },
        @{ cls = "bb"; box = @(0.5, 0.5, 0.503, 0.9); src = "PERSON" },
        @{ cls = "zz"; box = @(0.2, 0.2, 0.4, 0.4); src = "PERSON" },
        @{ cls = "bb"; box = @(0.9, 0.95, 0.6, 0.55); src = "AI_EDIT" }) },
    @{ no = $t2; status = "NO_OBJECTS"; remark = ""; boxes = @() },
    @{ no = $t3; status = "TO_DO"; remark = ""; boxes = @(@{ cls = "aa"; box = @(0, 0, 1, 1); src = "AI" }) },
    @{ no = $t4; status = "HAS_BOXES"; remark = ""; boxes = @() },
    @{ no = 999; status = "HAS_BOXES"; remark = "not a tile"; boxes = @() }
)
if ($ground) { $payload += @{ no = $ground.no; status = "NO_PLANTS"; remark = ""; boxes = @() } }
$json = ConvertTo-Json -InputObject $payload -Depth 6 -Compress
$w = J ($bo.SaveTiles("SDA", "TLB", "GEN", $Scratch, $json))
$st = @{}; $w.tiles | ForEach-Object { $st[[int]$_.no] = $_.status }
Check ($w.ok) "SaveTiles ok: saved $($w.saved), status $($w.status), '$($w.progress)', message '$($w.message)'"
Check ($w.message -match "zz") "an unknown class is reported, not stored"
Check ($st[$t1] -eq "HAS_BOXES" -and $st[$t2] -eq "NO_OBJECTS" -and $st[$t3] -eq "TO_DO" -and $st[$t4] -eq "NO_OBJECTS") "statuses settle: HAS_BOXES / NO_OBJECTS / TO_DO kept with a box / HAS_BOXES with no box -> NO_OBJECTS"
Check (-not $st.ContainsKey(999)) "a tile number that isn't this photo's is ignored"
if ($ground) { Check ($st[[int]$ground.no] -eq "NO_PLANTS") "an empty NO_PLANTS tile stays NO_PLANTS" }
Check ($w.status -eq "IN_PROGRESS") "photo is IN_PROGRESS"
$stored = Sql "SELECT STRING_AGG(BOX + ' ' + CLS_CODE + ' ' + SRC + ' L' + CAST(LINE_NO AS VARCHAR(9)), ' | ') FROM TRN_LABEL_BOX WHERE RUN_NO = N'$Scratch' AND TILE_NO = $t1"
Check ($stored -eq "100,100,300,300 aa PERSON L$($t1 * 1000 + 1) | 600,550,900,950 bb AI_EDIT L$($t1 * 1000 + 2)") "tile $t1 boxes stored: $stored (thin one dropped, corners put in order)"
$back = Sql "SELECT REMARKS FROM TRN_LABEL_DETL WHERE RUN_NO = N'$Scratch' AND LINE_NO = $t1"
Check ($back -eq $remark) "remark with %s and quotes stored exactly: $back"
$chk = Sql "SELECT CHK_BY + ' ' + CASE WHEN CHK_DATE IS NULL THEN 'no date' ELSE 'dated' END FROM TRN_LABEL_DETL WHERE RUN_NO = N'$Scratch' AND LINE_NO = $t1"
Check ($chk -eq "eplatform dated") "checked by/on recorded: $chk"

$w2 = J ($bo.SaveTiles("SDA", "TLB", "GEN", $Scratch, $json))
Check ($w2.ok -and $w2.saved -eq 0) "saving the same again changes nothing (saved $($w2.saved))"

$w3 = J ($bo.SaveTiles("SDA", "TLB", "GEN", $Scratch, (ConvertTo-Json -InputObject @(@{ no = $t5; status = "HAS_BOXES"; remark = ""; boxes = @(@{ cls = "cc"; box = @(0.1, 0.1, 0.2, 0.2); src = "PERSON" }) }) -Depth 6 -Compress)))
Check ($w3.message -match "cc" -and $w3.tiles[0].status -eq "NO_OBJECTS") "an inactive class can't be newly used: '$($w3.message)'"

Check ((Sql "SELECT LBL_STS + '|' + ISNULL(SUBMIT_ID, '') FROM TRN_LABEL WHERE RUN_NO = N'$Scratch'") -eq "IN_PROGRESS|") "not done while tiles are still to do (no one has completed it)"

$rest = J ($bo.GetLabelling("SDA", "TLB", "GEN", $Scratch))
$todo = @($rest.tiles | Where-Object { $_.status -eq "TO_DO" } | ForEach-Object { @{ no = $_.no; status = "NO_OBJECTS"; remark = ""; boxes = @($_.boxes | ForEach-Object { @{ cls = $_.cls; box = $_.box; src = $_.src } }) } })
$w4 = J ($bo.SaveTiles("SDA", "TLB", "GEN", $Scratch, (ConvertTo-Json -InputObject $todo -Depth 6 -Compress)))
Check ($w4.ok -and $w4.status -eq "DONE") "every tile checked: the photo is DONE by itself ('$($w4.progress)')"
Check ((Sql "SELECT LBL_STS + ' ' + SUBMIT_ID FROM TRN_LABEL WHERE RUN_NO = N'$Scratch'") -eq "DONE eplatform") "header: DONE, completed by eplatform"
$w5 = J ($bo.SaveTiles("SDA", "TLB", "GEN", $Scratch, (ConvertTo-Json -InputObject @(@{ no = $t2; status = "HAS_BOXES"; remark = "late fix"; boxes = @(@{ cls = "aa"; box = @(0.4, 0.4, 0.6, 0.6); src = "PERSON" }) }) -Depth 6 -Compress)))
Check ($w5.ok -and $w5.status -eq "DONE") "editing a done photo keeps it DONE"
$w6 = J ($bo.SaveTiles("SDA", "TLB", "GEN", $Scratch, (ConvertTo-Json -InputObject @(@{ no = $t4; status = "TO_DO"; remark = ""; boxes = @() }) -Depth 6 -Compress)))
Check ($w6.ok -and $w6.status -eq "IN_PROGRESS") "a tile put back to 'to do' makes it IN_PROGRESS again"
Check ((Sql "SELECT LBL_STS + '|' + ISNULL(SUBMIT_ID, '') FROM TRN_LABEL WHERE RUN_NO = N'$Scratch'") -eq "IN_PROGRESS|") "...and clears who completed it"
$w7 = J ($bo.SaveTiles("SDA", "TLB", "GEN", $Scratch, (ConvertTo-Json -InputObject @(@{ no = $t4; status = "NO_OBJECTS"; remark = ""; boxes = @() }) -Depth 6 -Compress)))
Check ($w7.ok -and $w7.status -eq "DONE") "checked again: DONE again"

$c = J ($bo.SaveClasses("SDA", "ZZTEST", '[{"code":"bb","name":"Bb","colour":"#112233","active":true,"origCode":"bb"}]'))
Check (-not $c.ok -and $c.message -match "'aa' is used") "removing a used class is refused: '$($c.message)'"
$c = J ($bo.SaveClasses("SDA", "ZZTEST", '[{"code":"aa2","name":"Aa","colour":"#112233","active":true,"origCode":"aa"},{"code":"bb","name":"Bb","colour":"#112233","active":true,"origCode":"bb"},{"code":"cc","name":"Cc","colour":"#445566","active":false,"origCode":"cc"}]'))
Check (-not $c.ok) "recoding a used class is refused"
$c = J ($bo.SaveClasses("SDA", "ZZTEST", '[{"code":"bb","name":"Bee","colour":"#123456","active":true,"origCode":"bb"},{"code":"aa","name":"Aa (old)","colour":"#112233","active":false,"origCode":"aa"},{"code":"cc","name":"Cc","colour":"#445566","active":false,"origCode":"cc"}]'))
Check ($c.ok -and $c.classes[0].code -eq "bb" -and -not $c.classes[1].active -and $c.classes[1].used -gt 0) "reorder, rename, deactivate a used class: ok ($(($c.classes | ForEach-Object { "$($_.code):$($_.used)" }) -join ' '))"
$c = J ($bo.SaveClasses("SDA", "ZZTEST", '[{"code":"bb","name":"Bee","colour":"#123456","active":false},{"code":"aa","name":"Aa","colour":"#112233","active":false}]'))
Check (-not $c.ok -and $c.message -match "active") "at least one class must stay active: '$($c.message)'"

[void](Sql "DELETE FROM TRN_LABEL_CLS WHERE COMP_CODE = N'SDA' AND DOC_TYPE = N'LCS' AND RUN_NO = N'ZZTEST';")
Write-Host "`nZZTEST classes removed. Remove the scratch photo with: label_import.py --remove $Scratch"
Write-Host ("`n" + $(if ($failed) { "$failed CHECK(S) FAILED" } else { "ALL CHECKS PASSED" }))
exit $failed
