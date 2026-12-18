#requires -Version 7.0
# Runs on Windows against a disposable copy of a locally installed, UMM-enabled game.
param(
    [Parameter(Mandatory)][string] $GameDir,
    [Parameter(Mandatory)][string] $CoreZip,
    [Parameter(Mandatory)][string] $LegacyDir,
    [Parameter(Mandatory)][string] $Output,
    [switch] $Diagnostics
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$gameTitle = 'A Dance of Fire and Ice'
if (Get-Process -Name $gameTitle -ErrorAction SilentlyContinue) { throw 'Close the game before starting.' }
$GameDir = (Resolve-Path -LiteralPath $GameDir).Path
$CoreZip = (Resolve-Path -LiteralPath $CoreZip).Path
$LegacyDir = (Resolve-Path -LiteralPath $LegacyDir).Path
$legacy = @(Get-ChildItem -Path "$LegacyDir/*.event" -File)
if ($legacy.Count -ne 7) { throw 'Expected all seven original binary .event packages.' }
$manager = $gameTitle + '_Data/Managed/UnityModManager'
if (!(Test-Path -LiteralPath "$GameDir/$manager/UnityModManager.dll")) { throw 'UnityModManager is required.' }
if (Test-Path -LiteralPath $Output) { throw 'Use a new report directory.' }
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if ($Output.StartsWith($GameDir + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Choose an output outside the game.' }
New-Item -ItemType Directory -Path $Output | Out-Null
New-Item -ItemType File -Path "$Output/.isolated" | Out-Null
$tempRoot = [IO.Path]::GetTempPath()
$copy = Join-Path $tempRoot ('PEV-Probe-' + [Guid]::NewGuid().ToString('N'))
$mods = "$copy/Mods"
$seal = "$Output/frozen"
$assembly = 'PEV.Core/PEV.Core.dll','PEV.Core/PEV.Contracts.dll'
function Snapshot([string] $folder) {
    foreach ($file in $assembly) { (Get-FileHash -LiteralPath "$folder/$file").Hash + ' ' + $file }
    foreach ($file in $legacy) { (Get-FileHash -LiteralPath $file.FullName).Hash + ' ' + $file.Name }
}
function Build-Probe([string] $name) {
    $project = "$repo/tests/$name"
    dotnet build $project -c Release --no-incremental "-p:GameDir=$copy" "-p:ContractsDir=$seal/PEV.Core" -p:NuGetAudit=false -v:q
    if ($LASTEXITCODE) { throw "Build failed: $name" }
    New-Item -ItemType Directory -Path "$mods/$name" -Force | Out-Null
    Copy-Item -LiteralPath "$project/Info.json", "$project/bin/Release/$name.dll" -Destination "$mods/$name"
}
function Run-Game([string] $mode) {
    Write-Host "Starting $mode"
    $env:PEV_GAME_PROBE_DIR = $Output
    $env:PEV_GAME_PROBE_MODE = $mode
    $arguments = '-screen-fullscreen 0 -screen-width 960 -screen-height 540 -logFile "' + "$Output/$mode.log" + '"'
    $proc = Start-Process -FilePath "$copy/$gameTitle.exe" -ArgumentList $arguments -WorkingDirectory $copy -PassThru -WindowStyle Hidden
    if (!$proc.WaitForExit(55000)) {
        Stop-Process -InputObject $proc -Force
        $proc.WaitForExit()
        throw "Timed out in $mode"
    }
    $fatal = 'NullReferenceException|MissingReferenceException|MissingMethodException|TypeLoadException|HarmonyException|Unhandled exception|DOTWEEN .*NULL target'
    if (Select-String -LiteralPath "$Output/$mode.log" -Pattern $fatal -Quiet) {
        throw "Runtime exception in $mode. Check $Output/$mode.log"
    }
    if ($mode -eq 'diagnostics') {
        $summary = Get-Content -LiteralPath $env:PEV_V2_HARNESS_OUT -TotalCount 1
        $minimum = if ($env:PEV_V2_LEGACY -eq '1') { 37 } else { 36 }
        if ($summary -notmatch '^SUMMARY pass=([0-9]+) fail=0 ' -or [int]$Matches[1] -lt $minimum) { throw $summary }
        Write-Host $summary
    } elseif ($proc.ExitCode -ne 0 -or (Get-Content -LiteralPath "$Output/$mode.txt" -Tail 1) -ne 'DONE') {
        throw "Failed: $mode. Check $Output/$mode.txt and $Output/$mode.log"
    }
}
function Compare-Control([string] $before, [string] $after) {
    $samples = '^(files=|edit |play |back )'
    $expected = @(Get-Content "$Output/$before.txt" | Where-Object { $_ -match $samples })
    $observed = @(Get-Content "$Output/$after.txt" | Where-Object { $_ -match $samples })
    if ($expected.Count -ne 7 -or (Compare-Object $expected $observed)) { throw "Changed host samples: $before => $after" }
    foreach ($suffix in '-saved.adofai','-unpack-plain/main.adofai') {
        if ((Get-FileHash "$Output/$before$suffix").Hash -ne (Get-FileHash "$Output/$after$suffix").Hash) {
            throw "Changed native document: $before => $after$suffix"
        }
    }
}

# Unity's per-user preferences are shared even when the game installation is copied.
$registry = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\7th Beat Games\A Dance of Fire and Ice', $true)
if (!$registry) { throw 'Run and exit ADOFAI normally once before testing.' }
$screenKeys = '^(Screenmanager |lastUsedFolder_|lastOpenedLevel_)'
$settings = @{}
foreach ($key in ($registry.GetValueNames() -match $screenKeys)) {
    $settings[$key] = @{Value=$registry.GetValue($key); Kind=$registry.GetValueKind($key)}
}
try {
    foreach ($folder in "${gameTitle}_Data",'Bundles','D3D12','FeaturedLevels','MonoBleedingEdge') {
        if (!(Test-Path -LiteralPath "$GameDir/$folder")) { continue }
        robocopy "$GameDir/$folder" "$copy/$folder" /E /XJ /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XF Params.xml Log.txt | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Could not isolate $folder." }
    }
    foreach ($binary in "$gameTitle.exe",'doorstop_config.ini','UnityCrashHandler64.exe','UnityPlayer.dll','winhttp.dll') {
        Copy-Item -LiteralPath "$GameDir/$binary" -Destination $copy
    }
    '<Param><Hotkey><keyCode>None</keyCode><modifiers>0</modifiers></Hotkey><CheckUpdates>0</CheckUpdates><ShowOnStart>0</ShowOnStart><UIScale>1</UIScale><UIFont>Arial</UIFont><ModParams/></Param>' |
        Set-Content -LiteralPath "$copy/$manager/Params.xml" -Encoding utf8
    Remove-Item Env:PEV_V2_HARNESS_CHART, Env:PEV_V2_HARNESS_OUT, Env:PEV_V2_LEGACY -ErrorAction SilentlyContinue
    Build-Probe 'PEV.GameProbe'
    Run-Game 'vanilla'
    Run-Game 'vanilla-return'
    Expand-Archive -LiteralPath $CoreZip -DestinationPath $seal
    $before = Snapshot $seal
    $before | Set-Content "$Output/before.sha256"
    Copy-Item -LiteralPath "$seal/PEV.Core" -Destination $mods -Recurse
    Run-Game 'core'
    foreach ($name in 'ScreenShake','Pulse') { Copy-Item -LiteralPath "$LegacyDir/$name.event" -Destination "$Output/packages" }
    python -B "$PSScriptRoot/pack_event.py" "$repo/tests/PEV.GameProbe/TracePackage" "$Output/packages/Trace.event"
    if ($LASTEXITCODE) { throw 'Cannot pack the new script.' }
    Run-Game 'return'
    Compare-Control 'vanilla' 'core'
    Compare-Control 'vanilla-return' 'return'
    if (!(Select-String -LiteralPath "$Output/return.log" -Pattern 'LENS-START:1.25' -SimpleMatch)) { throw 'New script did not run.' }
    Run-Game 'save'
    Run-Game 'world'
    # The provider is first compiled here against the already extracted contracts.
    Build-Probe 'PEV.Proof'
    # Resolve every old call against the candidate at runtime; do not copy the old contracts into Mods.
    Expand-Archive -LiteralPath "$LegacyDir/PEV.Core-2.0.0.zip" -DestinationPath "$copy/reference"
    $reference = "$copy/reference/PEV.Core/PEV.Contracts.dll"
    if ((Get-FileHash $reference).Hash -ne '9D2FCA427361E7E6A65B305D4661D83395719673E64D462EB25DA278952176F0') { throw 'Not the v2.0.0 reference.' }
    $callSite = (Resolve-Path -LiteralPath "$PSScriptRoot/abi/LegacyCallSite.cs").Path
    $consumer = [IO.Path]::GetFullPath("$mods/PEV.Proof/LegacyCallSite.dll")
    $reference = (Resolve-Path -LiteralPath $reference).Path
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /utf8output /target:library "/r:$reference" "/out:$consumer" $callSite
    if ($LASTEXITCODE) { throw 'Could not compile the v2.0.0 call site.' }
    Run-Game 'create'
    if ((Resolve-Path "$mods/PEV.Proof").Path -ne [IO.Path]::GetFullPath("$copy/Mods/PEV.Proof")) { throw 'Unexpected path' }
    Move-Item -LiteralPath "$mods/PEV.Proof" -Destination "$copy/PEV.Proof"
    Run-Game 'absent'
    if ((Resolve-Path "$copy/PEV.Proof").Path -ne [IO.Path]::GetFullPath("$copy/PEV.Proof")) { throw 'Unexpected path' }
    Move-Item -LiteralPath "$copy/PEV.Proof" -Destination $mods
    Run-Game 'restore'
    $after = Snapshot $mods
    $after | Set-Content "$Output/after.sha256"
    if (Compare-Object $before $after) { throw 'A binary changed during the independent object proof.' }
    if ($Diagnostics) {
        Move-Item -LiteralPath "$mods/PEV.Proof" -Destination "$copy/PEV.Proof"
        dotnet build "$repo/src/PEV.Core" -c Release "-p:GameDir=$copy" -p:IncludeDiagnostics=true -p:NuGetAudit=false -v:q
        if ($LASTEXITCODE) { throw 'Diagnostics build failed' }
        Copy-Item -Path "$repo/src/PEV.Core/bin/Release-diagnostics/PEV.*.dll" -Destination "$mods/PEV.Core" -Force
        New-Item -ItemType Directory -Path "$Output/all" | Out-Null
        Copy-Item -LiteralPath "$Output/empty.adofai" -Destination "$Output/all/level.adofai"
        $packDir = Split-Path -Parent $CoreZip
        Copy-Item -Path "$packDir/*.event" -Destination "$Output/all"
        $env:PEV_V2_HARNESS_CHART = "$Output/all/level.adofai"
        $env:PEV_V2_HARNESS_OUT = "$Output/suite.txt"
        Run-Game 'diagnostics'
        Move-Item -LiteralPath "$Output/diagnostics.log" -Destination "$Output/current.log"
        New-Item -ItemType Directory -Path "$Output/legacy" | Out-Null
        Copy-Item -LiteralPath "$Output/empty.adofai" -Destination "$Output/legacy/level.adofai"
        Copy-Item -Path "$LegacyDir/*.event" -Destination "$Output/legacy"
        python -B "$PSScriptRoot/pack_event.py" "$repo/examples/ChartAttachment.event" "$Output/legacy/ChartAttachment.event"
        if ($LASTEXITCODE) { throw 'Cannot pack the explicit file example.' }
        $env:PEV_V2_LEGACY = '1'
        $env:PEV_V2_HARNESS_CHART = "$Output/legacy/level.adofai"
        $env:PEV_V2_HARNESS_OUT = "$Output/legacy-suite.txt"
        Run-Game 'diagnostics'
        Move-Item -LiteralPath "$Output/diagnostics.log" -Destination "$Output/legacy.log"
    }
    Write-Host "PASS. Reports: $Output"
} finally {
    foreach ($key in ($registry.GetValueNames() -match $screenKeys)) {
        if (!$settings.ContainsKey($key)) { $registry.DeleteValue($key) }
    }
    foreach ($key in $settings.Keys) { $registry.SetValue($key, $settings[$key].Value, $settings[$key].Kind) }
    $registry.Dispose()
    if ((Test-Path -LiteralPath $copy) -and (Resolve-Path -LiteralPath $copy).Path -eq [IO.Path]::GetFullPath($copy) -and
        (Split-Path $copy -Parent) -eq $tempRoot.TrimEnd('\') -and (Split-Path $copy -Leaf) -match '^PEV-Probe-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $copy -Recurse -Force
    }
}
