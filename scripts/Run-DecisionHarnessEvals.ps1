param(
    [string]$Models,
    [string]$Model = 'default',
    [ValidateRange(1,100)][int]$Iterations = 2,
    [ValidateRange(512,100000)][int]$MemoryCharacters = 2048,
    [ValidateRange(512,100000)][int]$GraphCharacters = 2048
)
$ErrorActionPreference = 'Stop'
$project = 'src/FabrCore.Services.GraphRag.EvalConsole'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    & dotnet build $project --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Harness evaluation build failed.' }
    $assembly = "$project/bin/Debug/net10.0/FabrCore.Services.GraphRag.EvalConsole.dll"
    $output = Join-Path 'artifacts/combined-eval' ([Guid]::NewGuid().ToString('N'))
    $arguments = @('harness','--model',$Model,'--iterations',"$Iterations",
        '--memory-chars',"$MemoryCharacters",'--graph-chars',"$GraphCharacters")
    if ($Models) { $arguments += @('--models',$Models) }
    $rows = @()
    # Check the candidate first so an absent alias costs no baseline calls.
    foreach ($mode in @('required','off')) {
        $directory = Join-Path $output $mode
        & dotnet $assembly @arguments --decisions $mode --output $directory
        if ($LASTEXITCODE -notin @(0,2)) { exit $LASTEXITCODE }
        $file = Get-ChildItem -LiteralPath $directory -Filter report.json -Recurse | Select-Object -First 1
        $report = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
        if ($report.Status -ne 'complete' -or $report.Decisions.Mode -ne $mode) { throw 'Incomplete harness report.' }
        $summary = $report.Summary
        $rows += [pscustomobject]@{
            Mode = $mode
            Passed = $report.Passed
            Cases = "$($summary.PassedCases)/$($summary.TotalCases)"
            ChatCalls = $summary.Chat.Calls
            RoutingChatCalls = ($report.Cases | Measure-Object RoutingChatCalls -Sum).Sum
            DecisionCalls = $summary.Decision.Calls
            ChatInput = $summary.Chat.InputTokens
            ChatOutput = $summary.Chat.OutputTokens
            DecisionInput = $summary.Decision.InputTokens
            DecisionOutput = $summary.Decision.OutputTokens
            WallMs = $summary.WallMs
            Failed = @($report.Cases | Where-Object { -not $_.Passed } | ForEach-Object { "$($_.Iteration)/$($_.Id)" })
            Report = $file.FullName
        }
    }
    $rows | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output 'comparison.json')
    $rows | Format-Table Mode,Cases,ChatCalls,RoutingChatCalls,DecisionCalls,WallMs
    Write-Host "Comparison saved in $output"
    if ($rows.Passed -contains $false) { exit 2 }
} finally { Pop-Location }
