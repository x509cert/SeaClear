<#
.SYNOPSIS
Creates small camera-like fixtures, or checks an edited copy pulled back from a phone.
.EXAMPLE
.\VideoDeviceChecks.ps1 -MakeFixtures .\fixtures
.EXAMPLE
# Open the portrait fixture on the phone. Turn Auto RGB off, leave both fades on, save, and copy the result back.
.\VideoDeviceChecks.ps1 -Source .\fixtures\portrait.mp4 -Edited .\saved.mp4
.EXAMPLE
.\VideoDeviceChecks.ps1 -Source .\fixtures\short-silent.mp4 -Edited .\saved.mp4 -NoFadeOut
.NOTES
Optional host-side checks. FFmpeg/ffprobe are not installed on or bundled with the phone.
#>
[CmdletBinding(DefaultParameterSetName='verify')]
param(
    [Parameter(Mandatory,ParameterSetName='fixtures')][string]$MakeFixtures,
    [Parameter(Mandatory,ParameterSetName='verify')][string]$Source,
    [Parameter(Mandatory,ParameterSetName='verify')][string]$Edited,
    [Parameter(ParameterSetName='verify')][switch]$NoFadeIn,
    [Parameter(ParameterSetName='verify')][switch]$NoFadeOut,
    [string]$Ffmpeg = 'ffmpeg',
    [string]$Ffprobe = 'ffprobe'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
function Require([bool]$ok, [string]$message) { if (!$ok) { throw $message } }
function Encode([string[]]$arguments) {
    & $Ffmpeg -hide_banner -loglevel error -nostdin -n @arguments
    Require ($LASTEXITCODE -eq 0) 'Could not create fixture (existing files are never overwritten).'
}
if ($PSCmdlet.ParameterSetName -eq 'fixtures') {
    $null = New-Item $MakeFixtures -ItemType Directory -Force
    $base = Join-Path $MakeFixtures 'landscape.mp4'
    $color = 'smptebars=size=320x180:rate=20'
    $video = @('-c:v','libx264','-pix_fmt','yuv420p','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709')
    Encode (@('-f','lavfi','-i',$color,'-f','lavfi','-i','sine=frequency=900:sample_rate=48000',
                '-t','3','-vf','select=not(eq(mod(n\,5)\,2))','-fps_mode','vfr','-c:a','aac','-ac','2') + $video + $base)
    Encode @('-display_rotation:v:0','90','-i',$base,'-map','0','-c','copy',(Join-Path $MakeFixtures 'portrait.mp4'))
    Encode (@('-f','lavfi','-i',$color,'-t','0.65','-an') + $video + (Join-Path $MakeFixtures 'short-silent.mp4'))
    Write-Host "Review these fixtures on the phone: $MakeFixtures"
    return
}

function Probe([string]$path) {
    $info = & $Ffprobe -v error -show_streams -of json $path
    Require ($LASTEXITCODE -eq 0) "Cannot read $path"
    $streams = @(($info -join "`n" | ConvertFrom-Json).streams)
    $video = @($streams | Where-Object codec_type -eq 'video')
    $audio = @($streams | Where-Object codec_type -eq 'audio')
    Require ($video.Count -eq 1 -and $video[0].codec_name -eq 'h264') "Expected a single H.264 track: $path"
    Require ($audio.Count -le 1 -and (!$audio.Count -or $audio[0].codec_name -eq 'aac')) "Unexpected audio: $path"
    Require ([double]$video[0].duration -lt 10) 'Use a short fixture, not a full camera clip.'
    $orientation = 0
    if ($video[0].PSObject.Properties['side_data_list']) {
        foreach ($side in $video[0].side_data_list) {
            if ($side.PSObject.Properties['rotation']) { $orientation = (([int]$side.rotation % 360) + 360) % 360 }
        }
    }
    $pts = & $Ffprobe -v error -select_streams v:0 -show_entries frame=best_effort_timestamp_time -of json $path
    Require ($LASTEXITCODE -eq 0) "Cannot decode frame timestamps: $path"
    return @{ Video=$video[0]; Audio=$audio; Rotation=$orientation
        Times=@(($pts -join "`n" | ConvertFrom-Json).frames | ForEach-Object { [double]$_.best_effort_timestamp_time }) }
}
function Decode([string]$path, [string[]]$format) {
    $si = [Diagnostics.ProcessStartInfo]::new()
    $si.FileName = $Ffmpeg
    $si.UseShellExecute = $false
    $si.RedirectStandardOutput = $true
    $si.RedirectStandardError = $true
    foreach ($a in @('-v','error','-nostdin','-i',$path) + $format + 'pipe:1') { $si.ArgumentList.Add($a) }
    $proc = [Diagnostics.Process]::Start($si)
    $data = [IO.MemoryStream]::new()
    try {
        $errors = $proc.StandardError.ReadToEndAsync()
        $proc.StandardOutput.BaseStream.CopyTo($data)
        $proc.WaitForExit()
        Require ($proc.ExitCode -eq 0) $errors.GetAwaiter().GetResult()
        return ,$data.ToArray()
    } finally { $data.Dispose(); $proc.Dispose() }
}
function Unit([double]$x) { return [Math]::Clamp($x, 0.0, 1.0) }
$a = Probe $Source
$b = Probe $Edited
Require ($a.Rotation -eq $b.Rotation -and $a.Video.width -eq $b.Video.width -and $a.Video.height -eq $b.Video.height) 'Rotation or dimensions changed.'
Require ($a.Audio.Count -eq $b.Audio.Count) 'Lost or added an audio track.'
Require ($a.Times.Count -gt 0 -and $a.Times.Count -eq $b.Times.Count) 'Dropped or added video frames.'
$duration = [double]$a.Video.duration
Require ($duration -lt 10 -and $a.Times.Count -lt 1000) 'Use a short fixture, not a full camera clip.'
$colorFormat = @('-an','-vf','scale=8:8:flags=area','-fps_mode','passthrough','-pix_fmt','rgb24','-f','rawvideo')
$pixels = Decode $Source $colorFormat
$actual = Decode $Edited $colorFormat
$stride = 8*8*3
Require ($pixels.Length -eq $a.Times.Count*$stride -and $pixels.Length -eq $actual.Length) 'Incomplete pixel data.'
for ($i = 0; $i -lt $a.Times.Count; $i++) {
    Require ([Math]::Abs($a.Times[$i] - $b.Times[$i]) -lt .003) "Frame $i changed time."
    $t = $a.Times[$i] - $a.Times[0]
    $gain = if ($NoFadeIn) { 1.0 } else { Unit $t }
    if (!$NoFadeOut) {
        $remaining = $a.Times[-1] - $a.Times[$i]
        $gain = [Math]::Min($gain, (Unit $remaining))
    }
    $sum = 0.0
    for ($p = $i*$stride; $p -lt ($i+1)*$stride; $p++) { $sum += [Math]::Abs($actual[$p] - $gain*$pixels[$p]) }
    Require ($sum/$stride -lt 10) "Unexpected picture on frame $i (mean absolute RGB error $($sum/$stride))."
}
if ($a.Audio.Count) {
    Require ($a.Audio[0].channels -eq $b.Audio[0].channels -and $a.Audio[0].sample_rate -eq $b.Audio[0].sample_rate) 'Audio layout changed.'
    Require ([Math]::Abs([double]$a.Audio[0].start_time - [double]$b.Audio[0].start_time) -lt .04) 'Audio start shifted.'
    $pcm = @('-vn','-ac','1','-ar','8000','-f','s16le')
    $before = Decode $Source $pcm
    $after = Decode $Edited $pcm
    Require ([Math]::Abs($before.Length - $after.Length) -lt 1600) 'Audio end shifted.'
    for ($start = 400; $start+400 -lt [Math]::Min($before.Length,$after.Length)/2; $start += 800) {
        $ref = 0.0; $out = 0.0
        for ($s = $start; $s -lt $start+400; $s++) {
            $ref += [Math]::Pow([BitConverter]::ToInt16($before,2*$s),2)
            $out += [Math]::Pow([BitConverter]::ToInt16($after,2*$s),2)
        }
        $t = ($start+200)/8000.0
        $expected = if ($NoFadeIn) { 1.0 } else { Unit $t }
        if (!$NoFadeOut) { $expected *= (Unit ($duration-$t)) }
        Require ($ref -gt 0 -and [Math]::Abs([Math]::Sqrt($out/$ref)-$expected) -lt .14) "Unexpected audio gain at $t seconds."
    }
}
Write-Host 'Video timing, orientation, picture and audio checks passed.'
