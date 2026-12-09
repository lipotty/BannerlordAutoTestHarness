param(
    [string] $SuitePath = '',
    [string] $GameRoot = 'D:\steam\steamapps\common\Mount & Blade II Bannerlord',
    [string] $TestModule = 'BannerlordAutoTest',
    [int] $WindowMinutes = 480,
    [int] $RunTimeoutMinutes = 25,
    [switch] $Apply,
    [switch] $Plan
)

$ErrorActionPreference = 'Stop'
$scriptRoot = $PSScriptRoot
if (-not $SuitePath) { $SuitePath = Join-Path $scriptRoot 'suite.json' }
if (-not (Test-Path -LiteralPath $SuitePath)) { throw ('suite not found: ' + $SuitePath) }
$suite = Get-Content -LiteralPath $SuitePath -Raw -Encoding UTF8 | ConvertFrom-Json
$scenarios = @($suite.scenarios)
if ($scenarios.Count -eq 0) { throw 'suite has no scenarios' }

$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$suiteDir = Join-Path $scriptRoot ('runs\suite_' + $stamp)
New-Item -ItemType Directory -Path $suiteDir -Force | Out-Null
$suiteLog = Join-Path $suiteDir 'suite.log'
$ini = Join-Path $GameRoot ('Modules\' + $TestModule + '\ModuleData\autotest.ini')
$runner = Join-Path $scriptRoot 'run_autotest.ps1'

function Say([string] $m) {
    $line = (Get-Date -Format 'HH:mm:ss') + ' ' + $m
    Write-Host $line
    Add-Content -LiteralPath $suiteLog -Value $line
}

function Set-IniOverrides([string] $text, $overrides) {
    foreach ($p in $overrides.PSObject.Properties) {
        $key = [regex]::Escape($p.Name)
        $value = [string]$p.Value
        if ($text -match ('(?m)^' + $key + '=')) {
            $text = [regex]::Replace($text, ('(?m)^' + $key + '=.*$'), ($p.Name + '=' + $value))
        } else {
            $text = $text + "`r`n" + $p.Name + '=' + $value
        }
    }
    return $text
}

function Set-IniAsserts([string] $text, $asserts) {
    if ($null -eq $asserts -or @($asserts).Count -eq 0) { return $text }
    $block = "[assert]`r`n" + ((@($asserts) | ForEach-Object { [string]$_ }) -join "`r`n") + "`r`n"
    if ($text -match '(?m)^\[assert\]') {
        $text = [regex]::Replace($text, '(?ms)^\[assert\].*?(?=\r?\n\[|\z)', $block)
    } else {
        $text = $text + "`r`n" + $block
    }
    return $text
}

Say ('suite start ' + $stamp + ' scenarios=' + $scenarios.Count + ' window=' + $WindowMinutes + 'min')
Say ('ini: ' + $ini)

if ($Plan -or -not $Apply) {
    foreach ($sc in $scenarios) {
        Say ('PLAN ' + $sc.name + ' tag=' + $sc.tag)
        foreach ($p in $sc.overrides.PSObject.Properties) { Say ('  ' + $p.Name + '=' + [string]$p.Value) }
        if ($sc.asserts) { Say ('  asserts: ' + (@($sc.asserts) -join ' | ')) }
    }
    Say 'PLAN only; nothing written or run. Use -Apply to execute.'
    exit 0
}

$baseBackup = Join-Path $suiteDir 'autotest.base.ini'
Copy-Item -LiteralPath $ini -Destination $baseBackup -Force
$start = Get-Date
$deadline = $start.AddMinutes($WindowMinutes)
$results = @()
$index = 0

try {
    foreach ($sc in $scenarios) {
        $index++
        if ((Get-Date) -gt $deadline) { Say 'window exhausted'; break }

        $name = [string]$sc.name
        $tag = [string]$sc.tag
        $text = Get-Content -LiteralPath $baseBackup -Raw -Encoding UTF8
        $text = Set-IniOverrides $text $sc.overrides
        $text = Set-IniAsserts $text $sc.asserts
        [IO.File]::WriteAllText($ini, $text, (New-Object Text.UTF8Encoding($false)))
        Say ('[' + $index + '/' + $scenarios.Count + '] ' + $name + ' tag=' + $tag + ' ini applied')

        Get-Process -Name Bannerlord -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 1

        & powershell -NoProfile -ExecutionPolicy Bypass -File $runner -GameRoot $GameRoot -TestModule $TestModule -Tag $tag -RunTimeoutMinutes $RunTimeoutMinutes 2>&1 |
            ForEach-Object { Add-Content -LiteralPath $suiteLog -Value $_ }
        $rc = $LASTEXITCODE

        $result = 'FAIL'
        if ($rc -eq 0) { $result = 'OK' } elseif ($rc -eq 2) { $result = 'VOID' }
        $runDir = Get-ChildItem -LiteralPath (Join-Path $scriptRoot 'runs') -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -like ('*_' + $tag) } |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        $conclusion = ''
        if ($runDir -and (Test-Path -LiteralPath (Join-Path $runDir.FullName 'conclusion.md'))) {
            $conclusion = Join-Path $runDir.FullName 'conclusion.md'
        }
        Say ($name + ' -> ' + $result + ' (exit=' + $rc + ')')
        $results += [pscustomobject]@{ name = $name; tag = $tag; result = $result; code = $rc; runDir = $(if ($runDir) { $runDir.FullName } else { '' }); conclusion = $conclusion }
    }
}
finally {
    Copy-Item -LiteralPath $baseBackup -Destination $ini -Force
    Say 'base ini restored'
    Get-Process -Name Bannerlord -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

$ok = @($results | Where-Object { $_.result -eq 'OK' }).Count
$void = @($results | Where-Object { $_.result -eq 'VOID' }).Count
$fail = @($results | Where-Object { $_.result -eq 'FAIL' }).Count
$summary = New-Object System.Text.StringBuilder
[void]$summary.AppendLine('# Autotest suite ' + $stamp)
[void]$summary.AppendLine('')
[void]$summary.AppendLine('- scenarios: ' + $scenarios.Count + ' -> OK=' + $ok + ' VOID=' + $void + ' FAIL=' + $fail)
[void]$summary.AppendLine('- elapsed: ' + [int]((Get-Date) - $start).TotalMinutes + ' min')
[void]$summary.AppendLine('')
[void]$summary.AppendLine('| # | name | tag | result | run dir | conclusion |')
[void]$summary.AppendLine('|---|---|---|---|---|---|')
$i = 0
foreach ($r in $results) {
    $i++
    [void]$summary.AppendLine('| ' + $i + ' | ' + $r.name + ' | ' + $r.tag + ' | ' + $r.result + ' | `' + $r.runDir + '` | ' + $(if ($r.conclusion) { '`conclusion.md`' } else { '-' }) + ' |')
}
[void]$summary.AppendLine('')
[void]$summary.AppendLine('- VOID/FAIL 不自动重试；`conclusion.md` 留给人工/AI 分析后处理一次。')
[void]$summary.AppendLine('- 结束后已恢复原始 ini。')
[IO.File]::WriteAllText((Join-Path $suiteDir 'summary.md'), $summary.ToString(), (New-Object Text.UTF8Encoding($false)))
Say ('summary: ' + (Join-Path $suiteDir 'summary.md'))
if ($fail -gt 0) { exit 1 }
if ($void -gt 0) { exit 2 }
exit 0
