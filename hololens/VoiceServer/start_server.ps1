# Starts the HoloLens voice / vision server.
#
# The Anthropic API key is read from an encrypted file created by setup_server.ps1
# (%LOCALAPPDATA%\HoloVoiceServer\anthropic_key.dat, Windows DPAPI: only your Windows user on this
# PC can decrypt it) and passed ONLY to this server process as HOLOVOICE_API_KEY.
# It is never put in the global ANTHROPIC_API_KEY variable, so Claude Code and other tools keep
# using your Claude account instead of API credits.

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$keyFile = Join-Path $env:LOCALAPPDATA "HoloVoiceServer\anthropic_key.dat"

if (Test-Path $keyFile) {
    try {
        $secure = (Get-Content $keyFile -Raw).Trim() | ConvertTo-SecureString
        $env:HOLOVOICE_API_KEY = [Runtime.InteropServices.Marshal]::PtrToStringAuto(
            [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
    } catch {
        Write-Warning "Could not decrypt $keyFile (other Windows user/PC?). Run setup_server.ps1 again."
    }
} else {
    Write-Warning "No API key stored. Run:  powershell -ExecutionPolicy Bypass -File `"$here\setup_server.ps1`""
}

# Never let the server (or anything it starts) see a global key by accident.
Remove-Item Env:ANTHROPIC_API_KEY -ErrorAction SilentlyContinue

& "$here\.venv\Scripts\python.exe" "$here\server.py"
