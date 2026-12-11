<#
.SYNOPSIS
Builds the picture mode clips: short videos that put an LG TV into SDR, HDR10, HLG or Dolby Vision
so its internal pattern generator can be used for calibration.

.DESCRIPTION
The TV's internal pattern generator draws over whatever the TV is playing and takes its signal mode
from it. Played from a USB stick on repeat, each clip holds the TV in one signal mode and its picture
mode memory. The picture is black with dim text that changes place every minute, so a long
calibration leaves no image retention.

One segment is encoded per clip and repeated with stream copy. The clips are 30 minutes of 720p:
a still frame still costs about 60 bytes (plus the Dolby Vision RPU), so length and size go together,
and the TV's player repeats the clip anyway. The TV's mode does not depend on the resolution. Dolby Vision clips get a generated RPU (dovi_tool) and a DOVI configuration record.

.PARAMETER Ffmpeg
ffmpeg 7.1 or later with libx264 and libx265.

.PARAMETER DoviTool
dovi_tool 2.x (https://github.com/quietvoid/dovi_tool, MIT).

.EXAMPLE
.\tools\mode-clips\build-mode-clips.ps1 -Ffmpeg C:\ffmpeg\bin\ffmpeg.exe -DoviTool C:\tools\dovi_tool.exe
#>
param(
    [Parameter(Mandatory)] [string]$Ffmpeg,
    [Parameter(Mandatory)] [string]$DoviTool,
    [string]$OutDir = (Join-Path $PSScriptRoot '..\..\src\Tpgc.App\ModeClips'),
    [int]$SegmentSeconds = 360,
    [int]$Repeats = 5,
    [string]$Font = 'C:/Windows/Fonts/segoeui.ttf',
    # Builds only the clips whose file names start with these numbers, e.g. -Only 5,6.
    [string[]]$Only = @()
)
$ErrorActionPreference = 'Stop'

$fps = 24
$frames = $SegmentSeconds * $fps
$work = Join-Path ([IO.Path]::GetTempPath()) ("tpgc-mode-clips-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $work | Out-Null
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$minutes = [int]($SegmentSeconds * $Repeats / 60)

# Encoder settings shared by the 10-bit clips. No B-frames, so decode order is display order and the
# Dolby Vision stream can be given plain frame-count timestamps.
$hevcCommon = "log-level=error:keyint=1440:min-keyint=24:bframes=0:vbv-maxrate=20000:vbv-bufsize=20000:repeat-headers=1"
$p3 = 'G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)'

$clips = @(
    @{ File = '1 SDR (BT.709).mp4'; Kind = 'sdr';
       Lines = @('TPGC picture mode clip: SDR, BT.709') },
    @{ File = '2 HDR10 (1000 nits).mp4'; Kind = 'hdr10'; Peak = 1000; Cll = 1000;
       Lines = @('TPGC picture mode clip: HDR10, 1000 cd/m2 mastering') },
    @{ File = '3 HDR10 (4000 nits).mp4'; Kind = 'hdr10'; Peak = 4000; Cll = 4000;
       Lines = @('TPGC picture mode clip: HDR10, 4000 cd/m2 mastering') },
    @{ File = '4 HLG.mp4'; Kind = 'hlg';
       Lines = @('TPGC picture mode clip: HLG') },
    @{ File = '5 Dolby Vision (profile 5).mp4'; Kind = 'dv'; Profile = '5'; Peak = 1000; Cll = 1000;
       Lines = @('TPGC picture mode clip: Dolby Vision') },
    @{ File = '6 Dolby Vision (profile 8.1).mp4'; Kind = 'dv'; Profile = '8.1'; Peak = 1000; Cll = 1000;
       Lines = @('TPGC picture mode clip: Dolby Vision (profile 8.1)') }
)

function Invoke-Tool([string]$exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($exe)) failed ($LASTEXITCODE): $($arguments -join ' ')" }
}

try {
    foreach ($clip in $clips) {
        if ($Only.Count -gt 0 -and -not ($Only | Where-Object { $clip.File.StartsWith("$_ ") })) { continue }
        Write-Host "Building $($clip.File)"
        $text = Join-Path $work 'text.txt'
        $lines = $clip.Lines + @('Keep this playing on repeat while TPGC calibrates with the TV''s pattern generator.')
        [IO.File]::WriteAllText($text, ($lines -join "`n"), (New-Object Text.UTF8Encoding $false))
        $textArg = ($text -replace '\\', '/') -replace ':', '\:'
        $fontArg = $Font -replace ':', '\:'
        # Black with dim grey text; the text moves to one of six places every minute and the
        # pattern repeats exactly each segment, so the joins are seamless.
        $draw = "drawtext=fontfile='$fontArg':textfile='$textArg':expansion=none:fontsize=20:line_spacing=7:fontcolor=0x404040:" +
                "x=(w-tw)/2+w*0.22*sin(floor(t/60)*2.1):y=(h-th)/2+h*0.28*cos(floor(t/60)*1.7)"
        $source = @('-f', 'lavfi', '-i', "color=c=black:s=1280x720:r=$fps", '-t', "$SegmentSeconds")
        $segment = Join-Path $work 'segment.mp4'

        switch ($clip.Kind) {
            'sdr' {
                Invoke-Tool $Ffmpeg (@('-hide_banner', '-loglevel', 'error', '-y') + $source + @(
                    '-vf', "$draw,format=yuv420p", '-c:v', 'libx264', '-preset', 'medium', '-profile:v', 'high',
                    '-x264-params', 'keyint=1440:min-keyint=24:bframes=0:colorprim=bt709:transfer=bt709:colormatrix=bt709',
                    '-color_primaries', 'bt709', '-color_trc', 'bt709', '-colorspace', 'bt709', '-color_range', 'tv',
                    '-movflags', '+faststart', $segment))
            }
            'hlg' {
                Invoke-Tool $Ffmpeg (@('-hide_banner', '-loglevel', 'error', '-y') + $source + @(
                    '-vf', "$draw,format=yuv420p10le", '-c:v', 'libx265', '-preset', 'medium', '-tag:v', 'hvc1',
                    '-x265-params', "$hevcCommon`:range=limited:colorprim=bt2020:transfer=arib-std-b67:colormatrix=bt2020nc",
                    '-color_primaries', 'bt2020', '-color_trc', 'arib-std-b67', '-colorspace', 'bt2020nc', '-color_range', 'tv',
                    '-movflags', '+faststart', $segment))
            }
            default {
                # HDR10, and the base layer of the Dolby Vision clips.
                $mastering = "master-display=$p3" + "L($($clip.Peak * 10000),1):max-cll=$($clip.Cll),400"
                $params = "$hevcCommon`:range=limited:hdr10=1:$mastering`:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc"
                $tags = @('-color_primaries', 'bt2020', '-color_trc', 'smpte2084', '-colorspace', 'bt2020nc', '-color_range', 'tv')
                $pixels = "$draw,format=yuv420p10le"
                if ($clip.Profile -eq '5') {
                    # Profile 5 carries IPTPQc2 in a full-range base layer with unspecified colour
                    # signalling; black is code 0 and the neutral grey text has no chroma.
                    $params = "$hevcCommon`:range=full:colorprim=2:transfer=2:colormatrix=2"
                    $tags = @('-color_range', 'pc')
                    $pixels = "$draw,scale=out_range=full,format=yuv420p10le"
                }
                if ($clip.Kind -eq 'hdr10') {
                    Invoke-Tool $Ffmpeg (@('-hide_banner', '-loglevel', 'error', '-y') + $source + @(
                        '-vf', "$draw,format=yuv420p10le", '-c:v', 'libx265', '-preset', 'medium', '-tag:v', 'hvc1',
                        '-x265-params', $params) + $tags + @('-movflags', '+faststart', $segment))
                } else {
                    $base = Join-Path $work 'base.hevc'
                    Invoke-Tool $Ffmpeg (@('-hide_banner', '-loglevel', 'error', '-y') + $source + @(
                        '-vf', $pixels, '-c:v', 'libx265', '-preset', 'medium',
                        '-x265-params', $params) + $tags + @($base))
                    $config = Join-Path $work 'rpu.json'
                    $json = @{
                        cm_version = 'V40'; profile = $clip.Profile; length = $frames
                        level6 = @{ max_display_mastering_luminance = $clip.Peak; min_display_mastering_luminance = 1
                                    max_content_light_level = $clip.Cll; max_frame_average_light_level = 400 }
                    } | ConvertTo-Json -Depth 4
                    [IO.File]::WriteAllText($config, $json, (New-Object Text.UTF8Encoding $false))
                    $rpu = Join-Path $work 'rpu.bin'
                    $dv = Join-Path $work 'dv.hevc'
                    Invoke-Tool $DoviTool @('generate', '-j', $config, '-o', $rpu)
                    Invoke-Tool $DoviTool @('inject-rpu', '-i', $base, '--rpu-in', $rpu, '-o', $dv)
                    # The bitstream filter writes the DOVI configuration record; the MP4 muxer only
                    # stores it (dvcC) with -strict unofficial.
                    Invoke-Tool $Ffmpeg @('-hide_banner', '-loglevel', 'error', '-y', '-r', "$fps", '-i', $dv, '-c', 'copy',
                        '-bsf:v', "dovi_rpu=compression=none,setts=ts=N/(TB*$fps)",
                        '-tag:v', $(if ($clip.Profile -eq '5') { 'dvh1' } else { 'hvc1' }),
                        '-strict', 'unofficial', '-movflags', '+faststart', $segment)
                }
            }
        }

        $list = Join-Path $work 'list.txt'
        $entry = "file '" + ($segment -replace '\\', '/') + "'"
        [IO.File]::WriteAllText($list, ((1..$Repeats | ForEach-Object { $entry }) -join "`n") + "`n")
        $out = Join-Path $OutDir $clip.File
        # Profile 5 is not backward compatible, so it goes in a dvh1 sample entry; the rest keep theirs.
        $tag = if ($clip.Profile -eq '5') { @('-tag:v', 'dvh1') } else { @() }
        Invoke-Tool $Ffmpeg (@('-hide_banner', '-loglevel', 'error', '-y', '-f', 'concat', '-safe', '0', '-i', $list,
            '-c', 'copy') + $tag + @('-strict', 'unofficial', '-movflags', '+faststart', $out))
        Write-Host ("  {0:N1} MB, {1} minutes" -f ((Get-Item $out).Length / 1MB), $minutes)
    }
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
