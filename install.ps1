$ErrorActionPreference = 'Stop'

$installDir = Join-Path $env:LOCALAPPDATA 'TaskbarAutoHideFix'
$sourcePath = Join-Path $PSScriptRoot 'TaskbarAutoHideGuard.cs'
$prebuiltExe = Join-Path $PSScriptRoot 'TaskbarAutoHideGuard.exe'
$uninstallSrc = Join-Path $PSScriptRoot 'uninstall.ps1'
$exePath = Join-Path $installDir 'TaskbarAutoHideGuard.exe'

New-Item -ItemType Directory -Path $installDir -Force | Out-Null

# Stop any running instance before overwriting the binary
Stop-Process -Name 'TaskbarAutoHideGuard' -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 200

if (Test-Path $sourcePath) {
    $fxDir = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $cscPath = Join-Path $fxDir 'csc.exe'
    $uiaClient = Join-Path $fxDir 'WPF\UIAutomationClient.dll'
    $uiaTypes = Join-Path $fxDir 'WPF\UIAutomationTypes.dll'

    if (-not (Test-Path $cscPath)) {
        throw "Could not find .NET Framework C# compiler at $cscPath"
    }

    Write-Host "Compiling TaskbarAutoHideGuard.exe..."
    & $cscPath /nologo /target:winexe /optimize+ /warn:4 /out:$exePath `
        /reference:System.Windows.Forms.dll `
        /reference:$uiaClient `
        /reference:$uiaTypes `
        $sourcePath
    if ($LASTEXITCODE -ne 0) {
        throw "Compilation failed with exit code $LASTEXITCODE"
    }

    Copy-Item -Path $sourcePath -Destination (Join-Path $installDir 'TaskbarAutoHideGuard.cs') -Force
} elseif (Test-Path $prebuiltExe) {
    Write-Host "Installing prebuilt TaskbarAutoHideGuard.exe..."
    Copy-Item -Path $prebuiltExe -Destination $exePath -Force
} else {
    throw "Neither TaskbarAutoHideGuard.cs nor TaskbarAutoHideGuard.exe was found in $PSScriptRoot"
}

if (Test-Path $uninstallSrc) {
    Copy-Item -Path $uninstallSrc -Destination (Join-Path $installDir 'uninstall.ps1') -Force
}

Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'TaskbarAutoHideGuard' -Value "`"$exePath`""

Start-Process -FilePath $exePath -WindowStyle Hidden
Write-Host "Installed and started: $exePath"
Write-Host "Log file: $(Join-Path $installDir 'guard.log')"
