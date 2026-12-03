# Build this Unity HoloLens 2 app and install it on the HoloLens (USB or Wi-Fi).
#
#   powershell -ExecutionPolicy Bypass -File .\build_deploy.ps1                 # USB cable, auto server URL
#   powershell -ExecutionPolicy Bypass -File .\build_deploy.ps1 -Device 192.168.1.50   # over Wi-Fi
#
# Steps:
#   1. Writes the voice server URL into the scene, if the app uses the PC server (default: http://<this PC's IP>:8765)
#   2. Unity batch build -> Visual Studio solution in .\Build   (Unity must be CLOSED)
#   3. MSBuild Release/ARM64 -> .appx in .\Build\AppPackages
#   4. Installs it through the HoloLens Device Portal as an UPDATE (keeps mic/camera permissions)
#
# Options:
#   -Device usb | <HoloLens IP>   usb = Device Portal over the USB cable (http://127.0.0.1:10080)
#   -ServerUrl http://x.x.x.x:8765   override the auto-detected server address
#   -SkipBuild    only install the last built package       -SkipDeploy   only build
#   -ResetCredentials   ask again for the Device Portal user/password
#
# Needs: Unity (version in ProjectSettings\ProjectVersion.txt) with UWP build support, Visual Studio
# with "Universal Windows Platform development" + "Desktop development with C++" (MSVC v143 ARM64),
# Windows SDK 10.0.22621. Device Portal enabled on the HoloLens (Settings > Update & Security > For developers).
# Unity is opened by itself the first time; do not open the project in Unity while this runs.

param(
    [string]$Device = "usb",
    [string]$ServerUrl = "",
    [switch]$SkipBuild,
    [switch]$SkipDeploy,
    [switch]$ResetCredentials
)

$ErrorActionPreference = "Stop"
$proj = Split-Path -Parent $MyInvocation.MyCommand.Path
function Step($msg) { Write-Host "`n==> $msg" -ForegroundColor Cyan }
function Ok($msg) { Write-Host "    $msg" -ForegroundColor Green }

$settings = Get-Content (Join-Path $proj "ProjectSettings\ProjectSettings.asset") -Raw
$app = ([regex]::Match($settings, "(?m)^  productName: (.+)$")).Groups[1].Value.Trim()
$unityVersion = ([regex]::Match((Get-Content (Join-Path $proj "ProjectSettings\ProjectVersion.txt") -Raw), "m_EditorVersion: (\S+)")).Groups[1].Value
Write-Host "App: $app   Unity: $unityVersion   Project: $proj"

if (-not $SkipBuild) {
    # ------------------------------------------------------------ 1. server URL (only apps that use the PC server)
    $scene = Join-Path $proj "Assets\Scenes\HoloLens2Scene.unity"
    $usesServer = ([IO.File]::ReadAllText($scene)) -match "(?m)^  serverUrl: "
    if ($usesServer) {
    Step "Voice server URL"
    if (-not $ServerUrl) {
        $ip = Get-NetIPConfiguration | Where-Object { $_.IPv4DefaultGateway -and $_.NetAdapter.Status -eq "Up" } |
              ForEach-Object { $_.IPv4Address.IPAddress } | Select-Object -First 1
        if (-not $ip) { throw "No network found. Connect the PC to the HoloLens' Wi-Fi or pass -ServerUrl." }
        $ServerUrl = "http://${ip}:8765"
    }
    $scene = Join-Path $proj "Assets\Scenes\HoloLens2Scene.unity"
    $text = [IO.File]::ReadAllText($scene)
    $new = [regex]::Replace($text, "(?m)^(  serverUrl: ).*$", "`${1}$ServerUrl")
    if ($new -ne $text) { [IO.File]::WriteAllText($scene, $new); Ok "Scene updated: $ServerUrl" } else { Ok "Already $ServerUrl" }
    }

    # ------------------------------------------------------------ signing certificate
    # The test certificate is not in git (it can sign packages your HoloLens trusts). Create one if missing.
    $pfx = Join-Path $proj "Assets\WSATestCertificate.pfx"
    if (-not (Test-Path $pfx)) {
        Step "Creating a package signing test certificate (CN=Hololens2)"
        $cert = New-SelfSignedCertificate -Type Custom -Subject "CN=Hololens2" -KeyUsage DigitalSignature `
            -FriendlyName "HoloLens app test certificate" -CertStoreLocation "Cert:\CurrentUser\My" `
            -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}") -NotAfter (Get-Date).AddYears(5)
        [IO.File]::WriteAllBytes($pfx, $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx, ""))
        Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)"
        Ok "Created $pfx (keep it private; it is in .gitignore)"
    }

    # ------------------------------------------------------------ 2. Unity
    Step "Unity build (a few minutes; the first time much longer while Unity imports)"
    $unity = "C:\Program Files\Unity\Hub\Editor\$unityVersion\Editor\Unity.exe"
    if (-not (Test-Path $unity)) { throw "Unity $unityVersion not found at $unity. Install it with Unity Hub (+ Universal Windows Platform Build Support)." }
    $lock = Join-Path $proj "Temp\UnityLockfile"
    if (Test-Path $lock) {
        try { [IO.File]::Open($lock, 'Open', 'ReadWrite', 'None').Close() } catch { throw "The project is open in Unity. Close Unity and run again." }
    }
    New-Item -ItemType Directory -Force (Join-Path $proj "Logs") | Out-Null
    $log = Join-Path $proj "Logs\build_unity.log"
    $p = Start-Process $unity -Wait -PassThru -ArgumentList "-batchmode", "-quit", "-projectPath", "`"$proj`"",
         "-buildTarget", "WSAPlayer", "-executeMethod", "HoloLensProjectSetup.BuildUwpArm64", "-logFile", "`"$log`""
    $summary = Select-String -Path $log -Pattern "error CS|Build result|Package version|No valid Unity Editor license" | ForEach-Object { $_.Line } | Select-Object -Unique
    $summary | ForEach-Object { Write-Host "    $_" }
    if ($p.ExitCode -ne 0) { throw "Unity build failed (exit $($p.ExitCode)). See $log" }

    # ------------------------------------------------------------ 3. MSBuild
    Step "MSBuild Release ARM64"
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $msbuild = & $vswhere -latest -prerelease -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\amd64\MSBuild.exe" | Select-Object -First 1
    if (-not $msbuild) { throw "MSBuild not found. Install Visual Studio with the UWP workload." }
    $sln = Join-Path $proj "Build\$app.sln"
    $pkgDir = Join-Path $proj "Build\AppPackages\"
    $mlog = Join-Path $proj "Logs\build_msbuild.log"
    & $msbuild $sln -m -nodeReuse:false -p:Configuration=Release -p:Platform=ARM64 -p:AppxBundle=Never `
        -p:UapAppxPackageBuildMode=SideloadOnly "-p:AppxPackageDir=$pkgDir" -v:m *> $mlog
    if ($LASTEXITCODE -ne 0) { Select-String -Path $mlog -Pattern " error " | Select-Object -First 10 | ForEach-Object { Write-Host "    $($_.Line)" }; throw "MSBuild failed. See $mlog" }
    Ok "Package built"
}

if ($SkipDeploy) { Write-Host "`nDone (not installed)." -ForegroundColor Green; return }

# ---------------------------------------------------------------- 4. Install on the HoloLens
Step "Install on the HoloLens ($Device)"
$pkg = Get-ChildItem (Join-Path $proj "Build\AppPackages") -Directory -Filter "${app}_*_ARM64_Test" |
       Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $pkg) { throw "No built package found. Run without -SkipBuild." }
$appx = Get-ChildItem $pkg.FullName -Filter "*.appx" | Select-Object -First 1
$cer = Get-ChildItem $pkg.FullName -Filter "*.cer" | Select-Object -First 1
$vclibs = Join-Path $pkg.FullName "Dependencies\ARM64\Microsoft.VCLibs.ARM64.14.00.appx"
Ok "Package: $($appx.Name)"

$base = if ($Device -eq "usb") { "http://127.0.0.1:10080" } else { "https://$Device" }

# Device Portal credentials: asked once, stored encrypted for this Windows user.
$credFile = Join-Path $env:LOCALAPPDATA "HoloVoiceServer\deviceportal.xml"
if ($ResetCredentials -or -not (Test-Path $credFile)) {
    $cred = Get-Credential -Message "HoloLens Device Portal user and password (set on the HoloLens the first time you opened the portal)"
    New-Item -ItemType Directory -Force (Split-Path $credFile) | Out-Null
    $cred | Export-Clixml $credFile
}
$cred = Import-Clixml $credFile
$userPass = "$($cred.UserName):$($cred.GetNetworkCredential().Password)"

$cookies = Join-Path $env:TEMP "holo_dp_cookies.txt"
Remove-Item $cookies -ErrorAction SilentlyContinue
$code = & curl.exe -s -k -m 15 -u $userPass -c $cookies -o NUL -w "%{http_code}" "$base/api/os/info"
if ($code -ne "200") { throw "Device Portal not reachable at $base (HTTP $code). USB connected / right IP / Device Portal enabled? Wrong password: use -ResetCredentials." }
$csrf = (Select-String -Path $cookies -Pattern "CSRF-Token\s+(\S+)").Matches[0].Groups[1].Value

$code = & curl.exe -s -k -m 600 -u $userPass -b $cookies -H "X-CSRF-Token: $csrf" -H "Expect:" `
    -F "a=@$($appx.FullName)" -F "b=@$vclibs" -F "c=@$($cer.FullName)" -o NUL -w "%{http_code}" `
    "$base/api/app/packagemanager/package?package=$($appx.Name)"
if ($code -ne "202") { throw "Upload failed (HTTP $code)" }
Write-Host "    Uploaded, installing..."
for ($i = 0; $i -lt 100; $i++) {
    Start-Sleep -Seconds 3
    $state = & curl.exe -s -k -m 10 -u $userPass -w " %{http_code}" "$base/api/app/packagemanager/state"
    if ($state -notmatch " 204$") { break }
}
if ($state -match '"Success"\s*:\s*true') { Ok "Installed. Open $app on the HoloLens (Start > All apps)." }
else { throw "Install failed: $state" }
