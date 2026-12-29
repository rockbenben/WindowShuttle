#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Candidate,
    [ValidateRange(1, 1000)][int]$Rounds = 7,
    [ValidateRange(2, 10000)][int]$Count = 500,
    [switch]$FullBatch
)

$ErrorActionPreference = 'Stop'
$Baseline = (Resolve-Path -LiteralPath $Baseline).ProviderPath
$Candidate = (Resolve-Path -LiteralPath $Candidate).ProviderPath
$timeout = [TimeSpan]::FromSeconds(30)

function Measure-ListProcess([string]$Exe, [switch]$Session) {
    $process = [Diagnostics.Process]::new()
    $info = $process.StartInfo
    $info.FileName = $Exe
    $info.Arguments = if ($Session) { 'serve --stdio' } else { 'list' }
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $info.RedirectStandardInput = $info.RedirectStandardError = $true
    $info.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    foreach ($key in 'TEMP', 'TMP', 'APPDATA', 'LOCALAPPDATA') { $info.Environment[$key] = $sandbox }
    $responses = [string[]]::new($Session ? $Count : 1)
    $times = [double[]]::new($Count - 1)
    $first = $null
    $started = $false
    $timer = [Diagnostics.Stopwatch]::new()
    $total = [Diagnostics.Stopwatch]::StartNew()
    try {
        $started = $process.Start()
        $errors = $process.StandardError.ReadToEndAsync()
        if ($Session) {
            for ($i = 0; $i -lt $Count; $i++) {
                $timer.Restart()
                $process.StandardInput.WriteLine('list')
                $responses[$i] = $process.StandardOutput.ReadLineAsync().WaitAsync($timeout).GetAwaiter().GetResult()
                if ($i -eq 0) { $first = $total.Elapsed.TotalMilliseconds }
                else { $times[$i - 1] = $timer.Elapsed.TotalMilliseconds }
                if (!$responses[$i]) { throw "Missing response at request $i" }
            }
        }
        $process.StandardInput.Close()
        $tail = $process.StandardOutput.ReadToEndAsync().WaitAsync($timeout).GetAwaiter().GetResult()
        if (!$process.WaitForExit(30000)) { throw 'List process timed out' }
        $total.Stop()
        if ($process.ExitCode -or $errors.WaitAsync($timeout).GetAwaiter().GetResult() -or ($Session -and $tail)) {
            throw "Unexpected output or exit code $($process.ExitCode) from $($info.Arguments)"
        }
        if (!$Session) { $responses[0] = $tail }
        [pscustomobject]@{ Total = $total.Elapsed.TotalMilliseconds; First = $first; Times = $times; Responses = $responses }
    } finally {
        if ($started -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}

function ConvertTo-ListReference([string]$Text) {
    try { $data = $Text | ConvertFrom-Json }
    catch { throw 'Invalid list JSON' }
    if ($data.monitors -isnot [array] -or !$data.monitors.Count -or $data.windows -isnot [array]) {
        throw 'Invalid list structure'
    }
    $data | ConvertTo-Json -Depth 10 -Compress
}

$sandbox = [IO.Directory]::CreateTempSubdirectory('windowshuttle-list-').FullName
try {
    # Exclude first single-file extraction for both builds. Each measured session still starts a new process.
    foreach ($exe in $Baseline, $Candidate) {
        $null = ConvertTo-ListReference (Measure-ListProcess $exe).Responses[0]
    }
    for ($round = 1; $round -le $Rounds; $round++) {
        $baselineBatch = $null
        if ($FullBatch) {
            $baselineBatch = 0.0
            for ($i = 0; $i -lt $Count; $i++) {
                $sample = Measure-ListProcess $Baseline
                $baselineBatch += $sample.Total
                $null = ConvertTo-ListReference $sample.Responses[0]
            }
        }
        # Keep references adjacent even when the full baseline takes several minutes.
        if ($round % 2) { $one = Measure-ListProcess $Candidate }
        $before = Measure-ListProcess $Baseline
        $batch = Measure-ListProcess $Candidate -Session
        $after = Measure-ListProcess $Baseline
        if (!($round % 2)) { $one = Measure-ListProcess $Candidate }

        # Keep JSON parsing outside the timed batch. Never emit window titles.
        $a = ConvertTo-ListReference $before.Responses[0]
        $b = ConvertTo-ListReference $after.Responses[0]
        $single = ConvertTo-ListReference $one.Responses[0]
        $unmatched = 0
        $differences = [Collections.Generic.HashSet[string]]::new()
        $references = @(($a | ConvertFrom-Json), ($b | ConvertFrom-Json))
        foreach ($line in $batch.Responses) {
            $value = ConvertTo-ListReference $line
            if ($value -ceq $a -or $value -ceq $b) { continue }
            $unmatched++
            # Report field names only. Titles can contain private documents and messages.
            $current = $value | ConvertFrom-Json
            foreach ($ref in $references) {
                if ((ConvertTo-Json -InputObject $current.monitors -Depth 5 -Compress) -cne
                    (ConvertTo-Json -InputObject $ref.monitors -Depth 5 -Compress)) {
                    [void]$differences.Add('monitors')
                }
                if (($current.windows.hwnd -join ',') -cne ($ref.windows.hwnd -join ',')) {
                    [void]$differences.Add('window set or Z order')
                    continue
                }
                foreach ($field in 'title','className','position','monitor','state') {
                    if (($current.windows.$field -join "`0") -cne ($ref.windows.$field -join "`0")) {
                        [void]$differences.Add($field)
                    }
                }
            }
        }
        $sorted = @($batch.Times | Sort-Object)
        [pscustomobject]@{
            Round = $round
            BaselineMs = ($round % 2) ? $before.Total : $after.Total
            CandidateMs = $one.Total
            Count = $Count
            FirstMs = $batch.First
            BaselineBatchMs = $baselineBatch
            BatchMs = $batch.Total
            WarmP50Ms = $sorted[[math]::Ceiling(($Count - 1) * 0.50) - 1]
            WarmP95Ms = $sorted[[math]::Ceiling(($Count - 1) * 0.95) - 1]
            DesktopChanged = $a -cne $b
            OneShotUnmatched = $single -cne $a -and $single -cne $b
            BatchUnmatched = $unmatched
            ChangedFields = @($differences | Sort-Object)
        }
    }
} finally {
    $resolved = [IO.Path]::GetFullPath($sandbox)
    if ([IO.Path]::GetDirectoryName($resolved) -ne [IO.Path]::GetTempPath().TrimEnd('\')) { throw 'Unexpected benchmark cleanup directory' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
