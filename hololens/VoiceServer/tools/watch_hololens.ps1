# Shows on this PC, live, what the HoloLens user sees (Mixed Reality Capture stream), in the browser.
#
#   powershell -ExecutionPolicy Bypass -File .\watch_hololens.ps1                 # USB, holograms only, low quality
#   powershell -ExecutionPolicy Bypass -File .\watch_hololens.ps1 -Camera         # + the real room (camera)
#   powershell -ExecutionPolicy Bypass -File .\watch_hololens.ps1 -High -Audio    # better quality + sound
#   powershell -ExecutionPolicy Bypass -File .\watch_hololens.ps1 -Device 192.168.100.192   # over Wi-Fi
#   ... -Record          also saves the stream to Videos\HoloLens\<date>.mp4
#
# Lightest for the HoloLens = the default (no camera, low quality, no audio): the camera compositing and the
# video encoding are what slow the apps down. The browser shows a few seconds of delay.
# Device Portal credentials: the same encrypted file build_deploy.ps1 uses
# (%LOCALAPPDATA%\HoloVoiceServer\deviceportal.xml); they are given only to the viewer process (env vars).
# The page is served on 127.0.0.1 only (not visible to other PCs on the network).
param(
    [string]$Device = "usb",
    [switch]$Camera,
    [switch]$High,
    [switch]$Audio,
    [switch]$Record,
    [int]$Port = 8770
)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$base = if ($Device -eq "usb") { "http://127.0.0.1:10080" } else { "https://$Device" }

$credFile = Join-Path $env:LOCALAPPDATA "HoloVoiceServer\deviceportal.xml"
if (-not (Test-Path $credFile)) {
    $cred = Get-Credential -Message "HoloLens Device Portal user and password"
    New-Item -ItemType Directory -Force (Split-Path $credFile) | Out-Null
    $cred | Export-Clixml $credFile
} else { $cred = Import-Clixml $credFile }
$userPass = "$($cred.UserName):$($cred.GetNetworkCredential().Password)"

$code = & curl.exe -s -k -m 10 -u $userPass -o NUL -w "%{http_code}" "$base/api/os/info"
if ($code -ne "200") { throw "Device Portal not reachable at $base (HTTP $code). HoloLens on and connected (USB) / right IP?" }

$quality = if ($High) { "live_high" } else { "live_low" }
$pv = if ($Camera) { "true" } else { "false" }
$snd = if ($Audio) { "true" } else { "false" }
$query = "/api/holographic/stream/$quality.mp4?holo=true&pv=$pv&mic=$snd&loopback=$snd&RenderFromCamera=true"
$mode = "$(if ($Camera) { 'holograms + camera' } else { 'holograms only' }), $(if ($High) { 'high' } else { 'low' }) quality$(if ($Audio) { ', audio' })"

$py = Join-Path (Split-Path $here) ".venv\Scripts\python.exe"
if (-not (Test-Path $py)) { $py = "python" }
$pyArgs = @("-I", "$here\hololens_view.py", "--base", $base, "--query", $query, "--mode", $mode, "--port", $Port)
if ($Record) {
    $dir = Join-Path ([Environment]::GetFolderPath("MyVideos")) "HoloLens"
    New-Item -ItemType Directory -Force $dir | Out-Null
    $file = Join-Path $dir ("hololens_" + (Get-Date -Format "yyyy-MM-dd_HH-mm-ss") + ".mp4")
    $pyArgs += @("--record", $file)
}

# credentials only for the viewer process
$env:HOLO_DP_USER = $cred.UserName
$env:HOLO_DP_PASS = $cred.GetNetworkCredential().Password
try {
    Start-Job -ScriptBlock { param($u) Start-Sleep 1.5; Start-Process $u } -ArgumentList "http://127.0.0.1:$Port/" | Out-Null
    & $py @pyArgs
} finally {
    Remove-Item Env:HOLO_DP_USER, Env:HOLO_DP_PASS -ErrorAction SilentlyContinue
}
