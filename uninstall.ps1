param(
    [switch]$RemoveFiles
)

$ErrorActionPreference = 'SilentlyContinue'
$installDir = Join-Path $env:LOCALAPPDATA 'TaskbarAutoHideFix'

Stop-Process -Name 'TaskbarAutoHideGuard' -Force
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'TaskbarAutoHideGuard'

Write-Host 'Stopped TaskbarAutoHideGuard and removed startup entry.'

if ($RemoveFiles -and (Test-Path $installDir)) {
    Start-Sleep -Milliseconds 200
    Remove-Item -Path $installDir -Recurse -Force
    Write-Host "Removed $installDir"
} else {
    Write-Host "Install folder left in place: $installDir (pass -RemoveFiles to delete it)."
}
