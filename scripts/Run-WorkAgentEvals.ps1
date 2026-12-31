[CmdletBinding()]
param(
    [ValidateSet('scripted','harness','workflows','recovery','soak')]
    [string[]] $Mode = @('scripted'),
    [ValidateRange(1,1000)] [int] $Iterations = 1,
    [ValidateSet('auto','off','required')] [string] $Decisions = 'auto',
    [ValidateSet('auto','off','required')] [string] $TaskWorking = 'auto',
    [string] $Models,
    [string] $Manifest,
    [string] $Output,
    [string] $Baseline,
    [int] $TimeoutSeconds,
    [int] $DurationSeconds,
    [switch] $RoleMatrix,
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/FabrCore.WorkAgent.EvalConsole'
$dll = Join-Path $project 'bin/Debug/net10.0/FabrCore.WorkAgent.EvalConsole.dll'
if (!$Output) { $Output = Join-Path $root ("artifacts/workagent-evals/" + [DateTime]::UtcNow.ToString("yyyyMMdd-HHmmss-ffff")) }
$baselines = Get-Content -LiteralPath (Join-Path $project 'baselines.json') -Raw | ConvertFrom-Json
$null = New-Item -Path $Output -ItemType Directory -Force
$matrix = @()
$code = 0
if (!$NoBuild) {
    dotnet build $project --verbosity quiet
    if ($LASTEXITCODE -ne 0) { exit 1 }
}
foreach ($item in $Mode) {
    $roles = @(@{ Decision = $Decisions; Plan = $TaskWorking })
    if ($RoleMatrix -and $item -in @('scripted','harness','workflows')) {
        $roles = foreach ($d in 'off','required') {
            foreach ($p in 'off','required') { @{ Decision = $d; Plan = $p } }
        }
    }
    foreach ($role in $roles) {
        $key = "$item-$($role.Decision)-$($role.Plan)"
        $dir = Join-Path $Output $key
        $report = Join-Path $dir 'report.json'
        if (Test-Path -LiteralPath $report) { throw "A report already exists at $report" }
        $arguments = @('run','--mode',$item,'--iterations',$Iterations,'--output',$dir,
            '--decisions',$role.Decision,'--taskworking',$role.Plan)
        if ($Manifest) { $arguments += @('--manifest',$Manifest) }
        if ($Models) { $arguments += @('--models',$Models) }
        if ($TimeoutSeconds) { $arguments += @('--timeout-seconds',$TimeoutSeconds) }
        if ($DurationSeconds) { $arguments += @('--duration-seconds',$DurationSeconds) }
        dotnet $dll @arguments
        $runCode = $LASTEXITCODE
        $status = 'incomplete'
        $comparison = $null
        if (Test-Path -LiteralPath $report) { $status = (Get-Content -LiteralPath $report -Raw | ConvertFrom-Json).status }
        $reference = $Baseline
        if (!$reference -and $baselines.$key) { $reference = Join-Path $root $baselines.$key }
        if ($reference -and (Test-Path -LiteralPath $reference) -and $runCode -in @(0,2)) {
            dotnet $dll compare --baseline $reference --candidate $report
            $comparison = $LASTEXITCODE
        } elseif (!$reference -or !(Test-Path -LiteralPath $reference)) {
            Write-Warning "No baseline for $key. The evaluation checks still apply."
        }
        $matrix += [ordered]@{ mode=$key; status=$status; exitCode=$runCode; comparison=$comparison; report=$report }
        ConvertTo-Json -InputObject $matrix -Depth 6 | Set-Content -LiteralPath (Join-Path $Output 'matrix.json') -Encoding utf8
        if ($runCode -eq 130) { exit 130 }
        if ($runCode -notin @(0,2) -or $comparison -eq 1) { $code = 1 }
        elseif ($code -eq 0 -and ($runCode -eq 2 -or $comparison -eq 2)) { $code = 2 }
    }
}
exit $code
