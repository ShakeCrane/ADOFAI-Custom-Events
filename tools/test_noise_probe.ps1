#requires -Version 7.0
<#
Runs the PEV NoiseProbe acceptance matrix in a disposable GUID-named copy of the game.
The real installation is only read with robocopy; Mods, trusted-modules.json, charts,
screenshots and reports are written to the temporary copy and -Output. No registry value
is changed. The final game run is intentionally left to the Lead; this script never
touches a real Mods directory. rc.1 compatibility is intentionally not implemented.

Example:
  pwsh -NoProfile -File tools/test_noise_probe.ps1 `
    -GameDir 'D:\Program Files\Steam\steamapps\common\A Dance of Fire and Ice' `
    -CoreZip 'D:\Project\ADOFAI-Custom-Events\dist\release-3.0.0\PEV.Core-3.0.0.zip' `
    -Output 'D:\Project\pev-noise-acceptance-<new>'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $GameDir,
    [Parameter(Mandatory)][string] $CoreZip,
    [string] $EventDir = '',
    [Parameter(Mandatory)][string] $Output,
    [string[]] $Modes = @(
        'all-loaded', 'all-roundtrip', 'native-families', 'native-e2e', 'trust-revoke',
        'legacy-v20', 'legacy-v21',
        'star-mask-inside', 'star-mask-outside', 'star-mask-inside-invert',
        'text-mask-inside', 'text-mask-outside', 'text-mask-inside-invert',
        'star-normal-flat', 'star-invert-flat', 'text-normal-flat',
        'rect-contact-inside', 'rect-contact-outside', 'rect-contact-normal'
    ),
    [int] $TimeoutSeconds = 90,
    [string] $Legacy20Dir = '',
    [string] $Legacy21Dir = '',
    [switch] $KeepCopy,
    [switch] $VisibleWindow
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$gameTitle = 'A Dance of Fire and Ice'
$supportedModes = @(
    'all-loaded', 'all-roundtrip', 'native-families', 'native-e2e', 'trust-revoke', 'legacy-packages',
    'legacy-v20', 'legacy-v21',
    'star-target', 'text-target', 'star-normal', 'star-normal-flat', 'star-invert', 'star-invert-flat',
    'text-normal', 'text-normal-flat', 'text-invert', 'text-invert-flat',
    'star-mask-inside', 'star-mask-outside', 'star-mask-inside-invert', 'star-mask-outside-invert',
    'text-mask-inside', 'text-mask-outside', 'text-mask-inside-invert', 'text-mask-outside-invert',
    'rect-contact-inside', 'rect-contact-outside', 'rect-contact-normal'
)
foreach ($mode in $Modes) {
    if ($supportedModes -notcontains $mode) {
        throw "Unsupported mode '$mode'. Supported: $($supportedModes -join ', '). rc.1 compatibility is withdrawn and intentionally unsupported."
    }
}
if (Get-Process -Name $gameTitle -ErrorAction SilentlyContinue) { throw 'Close the real game before starting the isolated probe.' }
$GameDir = (Resolve-Path -LiteralPath $GameDir).Path
$CoreZip = (Resolve-Path -LiteralPath $CoreZip).Path
if ([string]::IsNullOrWhiteSpace($EventDir)) { $EventDir = Split-Path -Parent $CoreZip }
$EventDir = (Resolve-Path -LiteralPath $EventDir).Path
$manager = "${gameTitle}_Data\Managed\UnityModManager"
if (!(Test-Path -LiteralPath (Join-Path $GameDir "$manager\UnityModManager.dll"))) { throw 'UnityModManager is required in GameDir.' }
if ($TimeoutSeconds -lt 10) { throw 'TimeoutSeconds must be at least 10.' }
if (Test-Path -LiteralPath $Output) { throw 'Use a new report directory; -Output must not exist.' }
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if ($Output.StartsWith($GameDir + '\', [StringComparison]::OrdinalIgnoreCase) -or
    $Output.Equals($GameDir, [StringComparison]::OrdinalIgnoreCase)) { throw 'Choose -Output outside the game directory.' }
$expectedEvents = @('BlackHole.event','CameraWarp.event','ColorGrading.event','NoiseField.event','Pulse.event','ScreenShake.event','Video.event')
$official = @(Get-ChildItem -LiteralPath $EventDir -Filter '*.event' -File)
foreach ($name in $expectedEvents) {
    if (!($official.Name -contains $name)) { throw "Missing official event package '$name' in $EventDir." }
}
if ($official.Count -ne 7) { throw "Expected exactly seven official .event packages in $EventDir, found $($official.Count)." }
if (!(Get-Command python -ErrorAction SilentlyContinue)) { throw 'python is required (used by pack_event.py and probe_fixture.py).' }
if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet is required to build PEV.NoiseProbe.' }
if ([string]::IsNullOrWhiteSpace($Legacy20Dir)) { $Legacy20Dir = Join-Path $repo 'dist/release-2.0.0' }
if ([string]::IsNullOrWhiteSpace($Legacy21Dir)) { $Legacy21Dir = Join-Path $repo 'dist/release-2.1.0' }
if ($Modes -contains 'legacy-v20') { $Legacy20Dir = (Resolve-Path -LiteralPath $Legacy20Dir).Path }
if ($Modes -contains 'legacy-v21') { $Legacy21Dir = (Resolve-Path -LiteralPath $Legacy21Dir).Path }

New-Item -ItemType Directory -Path $Output | Out-Null
New-Item -ItemType File -Path (Join-Path $Output '.isolated') | Out-Null
$summaryPath = Join-Path $Output 'run-summary.txt'
$tempRoot = [IO.Path]::GetTempPath()
$copy = Join-Path $tempRoot ('PEV-NoiseProbe-' + [Guid]::NewGuid().ToString('N'))
$mods = Join-Path $copy 'Mods'
$seal = Join-Path $Output 'frozen'
$fixtureDir = Join-Path $repo 'tests/PEV.NoiseProbe'
$fixtureHelper = Join-Path $fixtureDir 'probe_fixture.py'
$script:activeProc = $null
$script:forcedStop = $false

function Stop-ProbeProcess([System.Diagnostics.Process] $process) {
    if ($null -eq $process) { return }
    try {
        if (!$process.HasExited) {
            Stop-Process -Id $process.Id -Force -ErrorAction Stop
            [void]$process.WaitForExit(3000)
            $script:forcedStop = $true
        }
    } catch {
        Write-Warning ("Could not stop probe process: " + $_.Exception.Message)
    }
}

function Run-ProbeMode([string] $mode) {
    $report = Join-Path $Output "$mode.txt"
    $log = Join-Path $Output "$mode.log"
    $env:PEV_NOISE_PROBE_DIR = $Output
    $env:PEV_NOISE_PROBE_MODE = $mode
    $env:PEV_NOISE_PROBE_TRUST_STORE = Join-Path $mods 'PEV.Core/trusted-modules.json'
    Write-Host "Starting $mode ..."
    $argLine = '-screen-fullscreen 0 -screen-width 960 -screen-height 540 -logFile "' + $log + '"'
    $script:forcedStop = $false
    $windowStyle = if ($VisibleWindow) { 'Normal' } else { 'Hidden' }
    $script:activeProc = Start-Process -FilePath (Join-Path $copy "$gameTitle.exe") -ArgumentList $argLine `
        -WorkingDirectory $copy -PassThru -WindowStyle $windowStyle
    $process = $script:activeProc
    $terminal = $false
    $timedOut = $false
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        while ([DateTime]::UtcNow -lt $deadline) {
            if (Test-Path -LiteralPath $report) {
                $last = Get-Content -LiteralPath $report -Tail 1 -ErrorAction SilentlyContinue
                if ($last -eq 'DONE') { $terminal = $true; break }
            }
            if ($process.HasExited) {
                Start-Sleep -Milliseconds 200
                if (Test-Path -LiteralPath $report) {
                    $last = Get-Content -LiteralPath $report -Tail 1 -ErrorAction SilentlyContinue
                    if ($last -eq 'DONE') { $terminal = $true }
                }
                break
            }
            Start-Sleep -Milliseconds 200
        }
        if (!$terminal -and [DateTime]::UtcNow -ge $deadline) { $timedOut = $true }
        if ($terminal) {
            # The probe calls Environment.Exit(0) right after DONE. Give it a short grace period,
            # then kill only our own process if Unity is still unwinding.
            if (!$process.WaitForExit(2500)) { Stop-ProbeProcess $process }
        }
    } finally {
        if ($null -ne $process -and !$process.HasExited) { Stop-ProbeProcess $process }
        $coreLog = Join-Path $mods 'PEV.Core/pev-core.log'
        if (Test-Path -LiteralPath $coreLog) {
            Copy-Item -LiteralPath $coreLog -Destination (Join-Path $Output "$mode-pev-core.log") -Force -ErrorAction SilentlyContinue
        }
        $script:activeProc = $null
    }
    if (!$terminal) {
        $detail = if ($timedOut) { "timed out after $TimeoutSeconds seconds waiting for DONE" } else { 'process exited before DONE' }
        $tail = ''
        if (Test-Path -LiteralPath $report) { $tail = (Get-Content -LiteralPath $report -Tail 8) -join ' | ' }
        throw "Probe $mode failed: $detail. Report tail: $tail. See $report and $log"
    }
    if (!(Test-Path -LiteralPath $log)) { throw "Probe $mode produced no Unity log: $log" }
    if (!(Test-Path -LiteralPath $report)) { throw "Probe $mode produced no report: $report" }
    $reportLines = @(Get-Content -LiteralPath $report -Encoding UTF8)
    $failedLines = @($reportLines | Where-Object { $_ -match '^FAIL ' })
    if ($failedLines.Count -gt 0) { throw "Probe $mode reported FAIL: $($failedLines[0]). See $report" }
    $logLines = @(Get-Content -LiteralPath $log -Encoding UTF8)
    # Unexpected managed/unhandled exceptions are fatal. The only allowed exception line is
    # the intentionally injected migration-backup failure inside legacy-v20/legacy-v21;
    # the probe itself asserts the old chart stayed byte-identical.
    $allowedBackupFailure = 'PEV migration backup failed; chart was not written'
    $knownHostNoise = 'Discord was not initialized: Discord.ResultException: InternalError'
    # Isolated copies do not guarantee a running Steam client; ADOFAI logs this at startup
    # and continues offline. The probe's DONE/PASS report remains the acceptance signal.
    $knownSteamNoise = 'Failed to initialize steamworks: System.Exception: SteamApi_Init failed with NoSteamClient'
    $fatalPattern = '(^|\]\s*)FAIL\b|NullReferenceException|MissingReferenceException|MissingMethodException|TypeLoadException|HarmonyException|Unhandled exception|DOTWEEN .*NULL target|Exception:'
    $fatal = @()
    $expected = @()
    $hostNoise = @()
    foreach ($line in $logLines) {
        if ($line -match $fatalPattern) {
            if ($line.Contains($knownHostNoise) -or $line.Contains($knownSteamNoise)) {
                $hostNoise += $line
            } elseif (($mode -eq 'legacy-v20' -or $mode -eq 'legacy-v21') -and $line.Contains($allowedBackupFailure)) {
                $expected += $line
            } else {
                $fatal += $line
            }
        }
    }
    if ($fatal.Count -gt 0) {
        throw "Runtime exception/FAIL in $mode log: $($fatal[0]). See $log"
    }
    if (($mode -eq 'legacy-v20' -or $mode -eq 'legacy-v21') -and $expected.Count -eq 0) {
        throw "Legacy backup-failure exception was not observed in $mode log; the negative path may not have executed. See $log"
    }
    $warnPattern = '(?i)\bWARN(?:ING)?\b'
    $warningLines = @($logLines | Where-Object { $_ -match $warnPattern })
    $shaderWarn = @($warningLines | Where-Object { $_ -match '(?i)(shader|bundle|NoiseField compute)' })
    $shaderMissing = @($logLines | Where-Object {
        $_ -match '(?i)(shader|bundle|NoiseField compute).*(missing|not found|failed)|NoiseField compute or shaders missing|Shader error'
    })
    if ($shaderWarn.Count -gt 0 -or $shaderMissing.Count -gt 0) {
        $first = if ($shaderWarn.Count -gt 0) { $shaderWarn[0] } else { $shaderMissing[0] }
        throw "Shader/bundle WARN or missing provider in $mode log: $first. See $log"
    }
    if ($warningLines.Count -gt 0) {
        Set-Content -LiteralPath (Join-Path $Output "$mode-warnings.txt") -Value $warningLines -Encoding utf8
    }
    $exit = 'terminated'
    try { if ($process.HasExited) { $exit = $process.ExitCode } } catch { }
    $summary = "PASS mode=$mode terminal=DONE exit=$exit killedAfterDone=$($script:forcedStop) expectedBackupExceptions=$($expected.Count) benignHostNoise=$($hostNoise.Count) shaderBundleWarnings=0 otherWarnings=$($warningLines.Count)"
    Add-Content -LiteralPath $summaryPath -Value $summary -Encoding utf8
    Write-Host $summary
}

try {
    foreach ($folder in @("${gameTitle}_Data", 'Bundles', 'D3D12', 'FeaturedLevels', 'MonoBleedingEdge')) {
        $source = Join-Path $GameDir $folder
        if (!(Test-Path -LiteralPath $source)) { continue }
        robocopy $source (Join-Path $copy $folder) /E /XJ /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XF Params.xml Log.txt | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Could not copy $folder into the disposable game copy." }
    }
    New-Item -ItemType Directory -Path $copy -Force | Out-Null
    foreach ($binary in @("$gameTitle.exe", 'doorstop_config.ini', 'UnityCrashHandler64.exe', 'UnityPlayer.dll', 'winhttp.dll')) {
        Copy-Item -LiteralPath (Join-Path $GameDir $binary) -Destination $copy
    }
    $params = '<Param><Hotkey><keyCode>None</keyCode><modifiers>0</modifiers></Hotkey><CheckUpdates>0</CheckUpdates><ShowOnStart>0</ShowOnStart><UIScale>1</UIScale><UIFont>Arial</UIFont><ModParams/></Param>'
$paramsPath = Join-Path $copy "$manager\Params.xml"
    New-Item -ItemType Directory -Path (Split-Path -Parent $paramsPath) -Force | Out-Null
    Set-Content -LiteralPath $paramsPath -Value $params -Encoding utf8
    New-Item -ItemType Directory -Path $mods -Force | Out-Null
    $env:PEV_NOISE_PROBE_DIR = $null
    $env:PEV_NOISE_PROBE_MODE = $null

    # Build the probe against the disposable copy, never against the live Mods folder.
    Write-Host 'Building PEV.NoiseProbe ...'
    dotnet build (Join-Path $repo 'tests/PEV.NoiseProbe') -c Release --no-incremental "-p:GameDir=$copy" -p:NuGetAudit=false -v:q
    if ($LASTEXITCODE) { throw 'dotnet build tests/PEV.NoiseProbe failed.' }
    $probeMod = Join-Path $mods 'PEV.NoiseProbe'
    New-Item -ItemType Directory -Path $probeMod -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $fixtureDir 'Info.json'), (Join-Path $fixtureDir 'bin/Release/PEV.NoiseProbe.dll'), (Join-Path $fixtureDir 'star.png') -Destination $probeMod

    # Install the candidate Core ZIP into the copy's Mods folder.
    Expand-Archive -LiteralPath $CoreZip -DestinationPath $seal
    if (!(Test-Path -LiteralPath (Join-Path $seal 'PEV.Core/PEV.Core.dll'))) { throw 'CoreZip does not contain PEV.Core/PEV.Core.dll.' }
    Copy-Item -LiteralPath (Join-Path $seal 'PEV.Core') -Destination $mods -Recurse

    # Pack NativeFamilyFixture.event (script tier, no trust entry needed).
    $packages = Join-Path $Output 'packages'
    New-Item -ItemType Directory -Path $packages -Force | Out-Null
    # Enum:Ease is validated against an explicit local catalog derived from this game copy;
    # no host-enum catalog is stored in the repository or shipped in the candidate.
    $enumCatalog = Join-Path $Output 'host-enum-catalog.local.json'
$managedDir = Join-Path $copy "${gameTitle}_Data\Managed"
    dotnet run --project (Join-Path $repo 'tools/HostEnumCatalog') -c Release -- $managedDir $enumCatalog 'isolated-probe-runtime'
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath $enumCatalog)) { throw 'Could not generate the local host enum catalog for packing NativeFamilyFixture.' }
    & python -B (Join-Path $repo 'tools/pack_event.py') --host-enums $enumCatalog (Join-Path $fixtureDir 'NativeFamilyFixture') (Join-Path $packages 'NativeFamilyFixture.event')
    if ($LASTEXITCODE) { throw 'Could not pack NativeFamilyFixture.event.' }

    # Each mode gets a chart directory containing the same installed packages. The probe
    # writes only under -Output. Official packages are copied (not linked) from EventDir.
    $packageDirs = @('scenario', 'all-roundtrip', 'native-e2e', 'trust-revoke', 'legacy-v20', 'legacy-v21')
    foreach ($dirName in $packageDirs) {
        $dir = Join-Path $Output $dirName
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        Copy-Item -LiteralPath $official.FullName -Destination $dir
        Copy-Item -LiteralPath (Join-Path $packages 'NativeFamilyFixture.event') -Destination $dir
    }

    # Pre-trust exactly the four candidate native .event packages in this disposable copy.
    $trustedInput = Join-Path $Output 'trusted-input.json'
    & python -B $fixtureHelper trusted --packages (Join-Path $Output 'native-e2e') --out $trustedInput
    if ($LASTEXITCODE) { throw 'Could not derive candidate trusted-modules.json.' }
    Copy-Item -LiteralPath $trustedInput -Destination (Join-Path $mods 'PEV.Core/trusted-modules.json')
    $trustedDoc = Get-Content -LiteralPath $trustedInput -Raw | ConvertFrom-Json
    if (@($trustedDoc.trusted.PSObject.Properties).Count -ne 4) {
        throw 'trusted-modules.json must contain exactly four native package records.'
    }

    # Legacy fixtures are synthetic carriers in old formats, explicitly labeled as derived
    # from the actual release package fingerprints (never claimed as old-runtime chart saves).
    if ($Modes -contains 'legacy-v20') {
        & python -B $fixtureHelper legacy --release-dir $Legacy20Dir --version 2.0.0 --out (Join-Path $Output 'legacy-v20.json')
        if ($LASTEXITCODE) { throw 'Could not derive legacy-v20 fixture.' }
    }
    if ($Modes -contains 'legacy-v21') {
        & python -B $fixtureHelper legacy --release-dir $Legacy21Dir --version 2.1.0 --out (Join-Path $Output 'legacy-v21.json')
        if ($LASTEXITCODE) { throw 'Could not derive legacy-v21 fixture.' }
    }

    Write-Host ("Isolated copy: " + $copy)
    Write-Host ("Output: " + $Output)
    Write-Host ("Modes: " + ($Modes -join ', '))
    foreach ($mode in $Modes) { Run-ProbeMode $mode }
    Write-Host "PASS. All $($Modes.Count) mode(s) reached DONE with clean logs. Reports: $Output"
} finally {
    if ($null -ne $script:activeProc) { Stop-ProbeProcess $script:activeProc }
    if (!$KeepCopy -and (Test-Path -LiteralPath $copy)) {
        $resolvedCopy = [IO.Path]::GetFullPath($copy)
        $resolvedTemp = [IO.Path]::GetFullPath($tempRoot).TrimEnd('\')
        $leaf = Split-Path -Leaf $resolvedCopy
        if ((Split-Path -Parent $resolvedCopy) -eq $resolvedTemp -and $leaf -match '^PEV-NoiseProbe-[0-9a-f]{32}$') {
            for ($attempt = 0; $attempt -lt 5; $attempt++) {
                try { Remove-Item -LiteralPath $resolvedCopy -Recurse -Force -ErrorAction Stop; break }
                catch { Start-Sleep -Milliseconds 300 }
            }
            if (Test-Path -LiteralPath $resolvedCopy) { Write-Warning "Could not fully remove disposable copy: $resolvedCopy" }
        } else {
            Write-Warning "Refusing to remove unexpected path: $resolvedCopy"
        }
    } elseif ($KeepCopy) {
        Write-Host "Kept disposable copy for inspection: $copy"
    }
}
