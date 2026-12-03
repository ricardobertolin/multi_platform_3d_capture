# One-time setup of the HoloLens voice / vision server on a new Windows PC.
#
#   powershell -ExecutionPolicy Bypass -File .\setup_server.ps1
#
# What it does (safe to run again; finished steps are skipped):
#   1. Finds Python 3.10-3.12 (installs Python 3.12 with winget if missing)
#   2. Creates .venv and installs requirements.txt
#   3. Downloads the Whisper speech model once
#   4. Stores your Anthropic API key ENCRYPTED for this server only (not as a global variable,
#      so Claude Code keeps using your Claude account instead of API credits)
#   5. Opens TCP port 8765 in Windows Firewall for the local network (asks for admin)
#   6. Prints the URL the HoloLens apps must use (http://<this PC's IP>:8765)
#
# Options:  -KeyOnly (only set/replace the API key)   -SkipFirewall   -WhisperModel base|small   -Start

param(
    [string]$ApiKey = "",
    [switch]$SkipFirewall,
    [string]$WhisperModel = "base",
    [switch]$Start,
    [switch]$KeyOnly
)

$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$port = 8765
function Step($msg) { Write-Host "`n==> $msg" -ForegroundColor Cyan }
function Ok($msg) { Write-Host "    $msg" -ForegroundColor Green }

if (-not $KeyOnly) {
# ---------------------------------------------------------------- 1. Python
Step "Python"
function Find-Python {
    foreach ($v in @("3.12", "3.11", "3.10")) {
        try { $exe = & py "-$v" -c "import sys; print(sys.executable)" 2>$null; if ($LASTEXITCODE -eq 0 -and $exe) { return $exe.Trim() } } catch {}
    }
    foreach ($cand in @("$env:LOCALAPPDATA\Programs\Python\Python312\python.exe", "$env:LOCALAPPDATA\Programs\Python\Python311\python.exe")) {
        if (Test-Path $cand) { return $cand }
    }
    return $null
}
$python = Find-Python
if (-not $python) {
    Write-Host "    Python 3.10-3.12 not found. Installing Python 3.12 with winget..."
    winget install -e --id Python.Python.3.12 --scope user --accept-package-agreements --accept-source-agreements
    $python = Find-Python
    if (-not $python) { throw "Python install failed. Install Python 3.12 from python.org and run this script again." }
}
Ok "Using $python"

# ---------------------------------------------------------------- 2. venv + packages
Step "Virtual environment and packages"
$venvPy = Join-Path $here ".venv\Scripts\python.exe"
if (-not (Test-Path $venvPy)) { & $python -m venv (Join-Path $here ".venv") }
& $venvPy -m pip install --upgrade pip --quiet
& $venvPy -m pip install -r (Join-Path $here "requirements.txt") --quiet
if ($LASTEXITCODE -ne 0) { throw "pip install failed" }
Ok "Packages installed in .venv"

# ---------------------------------------------------------------- 3. Whisper model
Step "Whisper speech model '$WhisperModel' (downloads once, ~150 MB for base)"
& $venvPy -c "from faster_whisper import WhisperModel; WhisperModel('$WhisperModel', device='cpu', compute_type='int8'); print('ok')"
if ($LASTEXITCODE -ne 0) { throw "Whisper model download failed (internet connection?)" }
if ($WhisperModel -ne "base") { [Environment]::SetEnvironmentVariable("WHISPER_MODEL", $WhisperModel, "User"); Ok "WHISPER_MODEL=$WhisperModel saved" }
Ok "Model ready"

}  # end of: if (-not $KeyOnly)

# ---------------------------------------------------------------- 4. API key
# Stored ENCRYPTED (Windows DPAPI, readable only by this Windows user on this PC) in
# %LOCALAPPDATA%\HoloVoiceServer\anthropic_key.dat - outside the repo, and NOT as the global
# ANTHROPIC_API_KEY variable (Claude Code reads that and would bill API credits instead of your
# Claude account). start_server.ps1 gives the key only to the server process.
Step "Anthropic API key (encrypted, only for this server)"
$keyDir = Join-Path $env:LOCALAPPDATA "HoloVoiceServer"
$keyFile = Join-Path $keyDir "anthropic_key.dat"

foreach ($scope in @("User", "Machine")) {
    if ([Environment]::GetEnvironmentVariable("ANTHROPIC_API_KEY", $scope)) {
        Write-Warning "A global ANTHROPIC_API_KEY ($scope) exists. Claude Code would use it and bill API credits."
        $answer = Read-Host "    Remove it? It is not needed by this server (y/n)"
        if ($answer -match '^[yYsS]') {
            if ($scope -eq "User") { [Environment]::SetEnvironmentVariable("ANTHROPIC_API_KEY", $null, "User"); Ok "Removed (restart terminals / Claude Code)" }
            else { Write-Warning "Machine-wide: remove it as admin in System Properties > Environment Variables." }
        }
    }
}

if ($ApiKey -or -not (Test-Path $keyFile) -or (Read-Host "    A key is already stored. Replace it? (y/n)") -match '^[yYsS]') {
    if ($ApiKey) { $secure = ConvertTo-SecureString $ApiKey.Trim() -AsPlainText -Force }
    else { $secure = Read-Host "    Paste your Anthropic API key (console.anthropic.com > API keys)" -AsSecureString }
    New-Item -ItemType Directory -Force $keyDir | Out-Null
    $secure | ConvertFrom-SecureString | Set-Content $keyFile
    Ok "Saved encrypted in $keyFile"
} else {
    Ok "Keeping the stored key"
}

if ($KeyOnly) { Write-Host "`nKey saved. Start the server with:  .\start_server.ps1" -ForegroundColor Green; return }

# ---------------------------------------------------------------- 5. Firewall
Step "Windows Firewall (TCP $port, local network only)"
$ruleName = "HoloLens Voice Server $port"
if ($SkipFirewall) {
    Ok "Skipped"
} elseif (Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue) {
    Ok "Rule '$ruleName' already exists"
} else {
    Write-Host "    Creating the rule needs administrator rights - accept the Windows prompt."
    $cmd = "New-NetFirewallRule -DisplayName '$ruleName' -Direction Inbound -Protocol TCP -LocalPort $port -RemoteAddress LocalSubnet -Action Allow -Profile Any | Out-Null"
    Start-Process powershell -Verb RunAs -Wait -ArgumentList "-NoProfile", "-Command", $cmd
    if (Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue) { Ok "Rule created" }
    else { Write-Warning "Rule not created. Run as admin: $cmd" }
}

# ---------------------------------------------------------------- 6. Server URL
Step "Server address for the HoloLens apps"
$ips = Get-NetIPConfiguration | Where-Object { $_.IPv4DefaultGateway -and $_.NetAdapter.Status -eq "Up" } |
       ForEach-Object { $_.IPv4Address.IPAddress }
if (-not $ips) { Write-Warning "No network with a gateway found - connect the PC to the same Wi-Fi as the HoloLens." }
foreach ($ip in $ips) { Ok "http://${ip}:$port" }
Write-Host "    The HoloLens must be on the SAME network. build_deploy.ps1 in each app writes this address into the app."
Write-Host "    If the PC's IP changes later, just run build_deploy.ps1 again (or give the PC a fixed IP in the router)."

Write-Host "`nSetup done. Start the server with:  .\start_server.ps1" -ForegroundColor Green
if ($Start) { & (Join-Path $here "start_server.ps1") }
