param(
    [string] $GameRoot = 'D:\steam\steamapps\common\Mount & Blade II Bannerlord',
    [string] $TestModule = 'BannerlordAutoTest',
    [string] $Save = 'AT_run',
    [string] $ModuleList = '',
    [string] $Tag = 'run',
    [int] $RunTimeoutMinutes = 25,
    [int] $StallSeconds = 300
)

$ErrorActionPreference = 'Stop'
$workRoot = $PSScriptRoot
$runsRoot = Join-Path $workRoot 'runs'
New-Item -ItemType Directory -Path $runsRoot -Force | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$runDir = Join-Path $runsRoot ($stamp + '_' + $Tag)
New-Item -ItemType Directory -Path $runDir -Force | Out-Null
$log = Join-Path $GameRoot ('Modules\' + $TestModule + '\log\autotest.log')
$ini = Join-Path $GameRoot ('Modules\' + $TestModule + '\ModuleData\autotest.ini')

function Say([string] $m) {
    $line = (Get-Date -Format 'HH:mm:ss') + ' ' + $m
    Write-Host $line
    Add-Content -LiteralPath (Join-Path $runDir 'runner.log') -Value $line
}

if (-not (Test-Path -LiteralPath $GameRoot)) { throw ('game root not found: ' + $GameRoot) }
if (-not (Test-Path -LiteralPath $ini)) { throw ('test module ini not found: ' + $ini) }

if (-not $ModuleList) {
    $ModuleList = '_MODULES_*Bannerlord.Harmony*Bannerlord.ButterLib*Bannerlord.UIExtenderEx*Bannerlord.MBOptionScreen*Native*SandBoxCore*CustomBattle*Sandbox*StoryMode*BirthAndDeath*NavalDLC*' + $TestModule + '*_MODULES_'
}

# suppress the Safe Mode prompt after a hard kill
$cfg = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Mount and Blade II Bannerlord\Configs\engine_config.txt'
if (Test-Path -LiteralPath $cfg) {
    $t = [IO.File]::ReadAllText($cfg)
    if ($t -match 'safely_exited\s*=\s*0') {
        [IO.File]::WriteAllText($cfg, ($t -replace 'safely_exited\s*=\s*0','safely_exited = 1'), (New-Object Text.UTF8Encoding($false)))
        Say 'safely_exited: 0 -> 1'
    }
}

$savePath = Join-Path ([Environment]::GetFolderPath('MyDocuments')) ('Mount and Blade II Bannerlord\Game Saves\' + $Save + '.sav')
if (-not (Test-Path -LiteralPath $savePath)) {
    Say ('WARN: save not found: ' + $savePath + ' (the test module will try to load "' + $Save + '")')
}

if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log -Force -ErrorAction SilentlyContinue }
$exe = Join-Path $GameRoot 'bin\Win64_Shipping_Client\Bannerlord.exe'
$start = Get-Date
Start-Process -FilePath $exe -ArgumentList @('/singleplayer', $ModuleList) -WorkingDirectory (Split-Path -Parent $exe)
Say ('launched: ' + $exe)

# wait for campaign ready
$ready = $false
$deadline = (Get-Date).AddMinutes(8)
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 2
    if (Test-Path -LiteralPath $log) {
        if (Select-String -LiteralPath $log -Pattern 'campaign \| State=Ready' -Quiet) { $ready = $true; break }
    }
}
if (-not $ready) {
    Get-Process -Name Bannerlord -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Say 'RESULT: FAIL (campaign not ready)'
    exit 1
}
Say 'campaign ready'

$finished = $false
$stalled = $false
$lastHour = $null
$stallSince = Get-Date
$deadline = (Get-Date).AddMinutes($RunTimeoutMinutes)
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 2
    if (-not (Test-Path -LiteralPath $log)) { continue }
    $tail = Get-Content -LiteralPath $log -Tail 20 -ErrorAction SilentlyContinue
    if ($tail -match 'run \| State=Finished') { $finished = $true; break }
    $hour = $null
    foreach ($l in $tail) { if ($l -match 'GameHour=(\d+)') { $hour = $matches[1] } }
    if ($null -ne $hour -and $hour -ne $lastHour) { $lastHour = $hour; $stallSince = Get-Date }
    if (((Get-Date) - $stallSince).TotalSeconds -gt $StallSeconds) { $stalled = $true; break }
}

$conclusion = ''
if ($stalled) {
    $bmp = Join-Path $runDir ('stall_' + (Get-Date -Format 'HHmmss') + '.bmp')
    try { Add-Type -AssemblyName System.Drawing; Add-Type -AssemblyName System.Windows.Forms; $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmpObj = New-Object System.Drawing.Bitmap $b.Width, $b.Height; $g = [System.Drawing.Graphics]::FromImage($bmpObj); $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size); $bmpObj.Save($bmp, [System.Drawing.Imaging.ImageFormat]::Bmp); $g.Dispose(); $bmpObj.Dispose() } catch { }
    $tail50 = if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 50 } else { @() }
    $phase = ''
    foreach ($l in (Get-Content -LiteralPath $log -ErrorAction SilentlyContinue)) { if ($l -match 'phase \| Tag=(\S+) \| State=Start') { $phase = $matches[1] } }
    $hourText = if ($null -ne $lastHour) { [string]$lastHour } else { '?' }
    $lines = @(
        '# Autotest stall conclusion ' + $stamp,
        '',
        '- phase: ' + $phase,
        '- last GameHour: ' + $hourText,
        '- stall threshold: ' + $StallSeconds + 's',
        '- screenshot: ' + $bmp,
        '- result: VOID (stalled)',
        '',
        '## last log lines',
        '```',
        ($tail50 -join [Environment]::NewLine),
        '```',
        '',
        '## classification (fill by agent)',
        '- config / code / environment / unknown:',
        '- root cause:',
        '- proposed fix:',
        '- retry: not attempted',
        ''
    )
    $conclusion = Join-Path $runDir 'conclusion.md'
    [IO.File]::WriteAllText($conclusion, ($lines -join [Environment]::NewLine), (New-Object Text.UTF8Encoding($false)))
    Say ('STALL: hour=' + $hourText + ' -> conclusion.md')
}

Get-Process -Name Bannerlord -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
if (Test-Path -LiteralPath $log) { Copy-Item -LiteralPath $log -Destination (Join-Path $runDir 'autotest.log') -Force }
Copy-Item -LiteralPath $ini -Destination (Join-Path $runDir 'autotest.ini') -Force

$phaseLines = @()
if (Test-Path -LiteralPath $log) { $phaseLines = @(Select-String -LiteralPath $log -Pattern 'phase \|' | ForEach-Object { $_.Line }) }
$assertLines = @()
if (Test-Path -LiteralPath $log) { $assertLines = @(Select-String -LiteralPath $log -Pattern 'assert \|' | ForEach-Object { $_.Line }) }
$assertFail = @($assertLines | Where-Object { $_ -match 'Result=FAIL' }).Count
$assertPass = @($assertLines | Where-Object { $_ -match 'Result=PASS' }).Count

$result = 'OK'
if ($stalled) { $result = 'VOID' } elseif (-not $finished) { $result = 'FAIL' } elseif ($assertFail -gt 0) { $result = 'FAIL' }

$report = New-Object System.Text.StringBuilder
[void]$report.AppendLine('# Autotest run ' + $stamp + ' (' + $Tag + ')')
[void]$report.AppendLine('')
[void]$report.AppendLine('- save: `' + $Save + '`')
[void]$report.AppendLine('- test module: `' + $TestModule + '`')
[void]$report.AppendLine('- finished: ' + $finished + ', stalled: ' + $stalled)
[void]$report.AppendLine('- conclusion: ' + $(if ($conclusion) { '`conclusion.md`' } else { '-' }))
[void]$report.AppendLine('- asserts: PASS=' + $assertPass + ' FAIL=' + $assertFail)
[void]$report.AppendLine('- started: ' + $start.ToString('yyyy-MM-dd HH:mm:ss') + '; elapsed: ' + [int]((Get-Date) - $start).TotalMinutes + ' min')
[void]$report.AppendLine('')
[void]$report.AppendLine('## phases')
[void]$report.AppendLine('')
[void]$report.AppendLine('```')
foreach ($l in $phaseLines) { [void]$report.AppendLine($l) }
[void]$report.AppendLine('```')
[void]$report.AppendLine('')
[void]$report.AppendLine('## asserts')
[void]$report.AppendLine('')
[void]$report.AppendLine('```')
foreach ($l in $assertLines) { [void]$report.AppendLine($l) }
[void]$report.AppendLine('```')
[void]$report.AppendLine('')
[void]$report.AppendLine('## raw')
[void]$report.AppendLine('')
[void]$report.AppendLine('- `autotest.log`')
[void]$report.AppendLine('- `autotest.ini`')
[void]$report.AppendLine('- `runner.log`')
if ($conclusion) { [void]$report.AppendLine('- `conclusion.md`') }
[void]$report.AppendLine('')
[void]$report.AppendLine('## 未验')
[void]$report.AppendLine('')
[void]$report.AppendLine('- UI 观感/手感')
[void]$report.AppendLine('- 帧率（本 harness 不采集 ETL；需要时另行接入 PresentMon）')
[void]$report.AppendLine('')
$reportPath = Join-Path $runDir 'report.md'
[IO.File]::WriteAllText($reportPath, $report.ToString(), (New-Object Text.UTF8Encoding($false)))

Say ('report: ' + $reportPath)
Say ('RESULT: ' + $result + ' (asserts PASS=' + $assertPass + ' FAIL=' + $assertFail + ', stalled=' + $stalled + ')')
if ($result -eq 'OK') { exit 0 }
if ($result -eq 'VOID') { exit 2 }
exit 1
