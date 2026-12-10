param(
    [string]$Out = "$PSScriptRoot\..\_probe\game-api",
    [string]$Media = "$PSScriptRoot\..\_probe\media",
    [string]$LegacyVideoRef
)

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\make_video_fixture.ps1" -Out $Out -Media $Media

$source = Join-Path $PSScriptRoot '..\tests\fixtures\game-api'
$manifest = Get-Content -LiteralPath (Join-Path $source 'event.json') -Raw | ConvertFrom-Json
& python "$PSScriptRoot\pack_event.py" $source -o (Join-Path $Out 'GameApi.event')
if ($LASTEXITCODE -ne 0) { throw 'Failed to pack the game API fixture' }

$path = Join-Path $Out 'level.adofai'
$chart = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
$videoPayload = $chart.decorations[0].maskingTarget.Substring('pev1:'.Length) | ConvertFrom-Json -AsHashtable
if ($LegacyVideoRef) {
    $history = Join-Path ([IO.Path]::GetTempPath()) ("pev-video-" + [Guid]::NewGuid() + '.zip')
    try {
        & git -C (Split-Path -Parent $PSScriptRoot) archive --format=zip --output=$history $LegacyVideoRef template-events/Video.event
        if ($LASTEXITCODE -ne 0) { throw "No archived video package at $LegacyVideoRef" }
        $zip = [IO.Compression.ZipFile]::OpenRead($history)
        try {
            $entry = $zip.GetEntry('template-events/Video.event')
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $Out 'Video.event'), $true)
        } finally { $zip.Dispose() }
    } finally { if (Test-Path -LiteralPath $history) { Remove-Item -LiteralPath $history } }
    $video = [IO.Compression.ZipFile]::OpenRead((Join-Path $Out 'Video.event'))
    try {
        $reader = [IO.StreamReader]::new($video.GetEntry('event.json').Open())
        try { $legacy = $reader.ReadToEnd() | ConvertFrom-Json }
        finally { $reader.Dispose() }
    } finally { $video.Dispose() }
    $videoPayload.v = $legacy.version
    $chart.pevEvents[0].version = $legacy.version
}
$clockMedia = 'api-clock.mp4'
& ffmpeg -hide_banner -loglevel error -y -stream_loop 3 -i (Join-Path $Out 'a-h264.mp4') -c copy (Join-Path $Out $clockMedia)
if ($LASTEXITCODE -ne 0) { throw 'Failed to make the extended clock fixture' }
$videoPayload.p.file = $clockMedia
$chart.decorations[0].maskingTarget = 'pev1:' + (ConvertTo-Json -InputObject $videoPayload -Depth 8 -Compress)
$payload = @{ id = $manifest.id; v = $manifest.version; uid = 'api3test'; p = @{} } | ConvertTo-Json -Compress
$chart.actions += @{ floor = 0; eventType = 'EditorComment'; comment = "@PEV1 $payload" }
$chart.pevEvents += @{ id = $manifest.id; version = $manifest.version; file = 'GameApi.event' }
[IO.File]::WriteAllText((Resolve-Path -LiteralPath $path).Path,
    (ConvertTo-Json -InputObject $chart -Depth 50), [Text.UTF8Encoding]::new($false))
