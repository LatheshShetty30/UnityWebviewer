<#
.SYNOPSIS
    Configures the project and builds the players in Unity batch mode.
.EXAMPLE
    .\tools\build.ps1 -Target Android
.EXAMPLE
    .\tools\build.ps1 -Target Android -FixedUrl
    Builds the scene whose address cannot be edited (Assets/Prefabs/FixedUrlWebPanel.prefab).
#>
param(
    [ValidateSet('All', 'Windows', 'Android', 'Configure')]
    [string]$Target = 'All',
    [switch]$FixedUrl,
    [string]$UnityPath = $(if ($env:UNITY_PATH) { $env:UNITY_PATH } else { 'C:\Program Files\Unity\Hub\Editor\6000.3.17f1\Editor\Unity.exe' })
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path $UnityPath)) { throw "Unity not found at '$UnityPath'. Pass -UnityPath or set UNITY_PATH." }
New-Item -ItemType Directory -Force (Join-Path $project 'Logs') | Out-Null

function Invoke-UnityStep([string]$Name, [string]$Method, [string]$BuildTarget) {
    $log = Join-Path $project "Logs\$Name.log"
    $arguments = "-batchmode -quit -projectPath `"$project`" -buildTarget $BuildTarget -executeMethod $Method -logFile `"$log`""
    Write-Host "==> $Name (log: $log)"
    $process = Start-Process -FilePath $UnityPath -ArgumentList $arguments -PassThru
    # Reading the handle keeps ExitCode available; -Wait would also wait for lingering child processes.
    $null = $process.Handle
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "$Name failed with exit code $($process.ExitCode). See $log" }
}

$suffix = if ($FixedUrl) { 'FixedUrl' } else { '' }

# Configure runs in its own editor session: input handling changes need an editor restart.
Invoke-UnityStep 'configure' 'VrWebView.EditorTools.ProjectSetup.Configure' 'Win64'
if ($Target -in 'All', 'Windows') { Invoke-UnityStep 'build-windows' "VrWebView.EditorTools.Builder.Windows$suffix" 'Win64' }
if ($Target -in 'All', 'Android') { Invoke-UnityStep 'build-android' "VrWebView.EditorTools.Builder.Android$suffix" 'Android' }
Write-Host 'Done.'
