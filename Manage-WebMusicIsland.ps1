param(
    [ValidateSet('Start', 'Stop', 'Restart', 'EnableAutostart', 'DisableAutostart', 'Status')]
    [string]$Action = 'Start'
)

$RootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$PortableExe = Join-Path $RootDir 'WebMusicIsland.exe'
$SourceBinExe = Join-Path $RootDir 'bin\WebMusicIsland.exe'

if (Test-Path $PortableExe) {
    $ExePath = $PortableExe
} else {
    $ExePath = $SourceBinExe
    if (-not (Test-Path $ExePath)) {
        $BuildScript = Join-Path $RootDir 'Build-WebMusicIsland.ps1'
        if (Test-Path $BuildScript) {
            & $BuildScript
        } else {
            throw "WebMusicIsland.exe not found at $PortableExe or $SourceBinExe"
        }
    }
}

switch ($Action) {
    'Start' {
        $workDir = Split-Path -Parent $ExePath
        Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
            CommandLine = "`"$ExePath`""
            CurrentDirectory = $workDir
        } | Out-Null
        Write-Host "WebMusicIsland started."
    }
    'Stop' {
        & $ExePath --stop
        Start-Sleep -Milliseconds 500
        Get-Process -Name 'WebMusicIsland' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Write-Host "WebMusicIsland stopped."
    }
    'Restart' {
        & $ExePath --stop
        Start-Sleep -Milliseconds 600
        Get-Process -Name 'WebMusicIsland' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        $workDir = Split-Path -Parent $ExePath
        Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
            CommandLine = "`"$ExePath`""
            CurrentDirectory = $workDir
        } | Out-Null
        Write-Host "WebMusicIsland restarted."
    }
    'EnableAutostart' {
        & $ExePath --enable-autostart
        Write-Host "Boot silent autostart enabled."
    }
    'DisableAutostart' {
        & $ExePath --disable-autostart
        Write-Host "Boot silent autostart disabled."
    }
    'Status' {
        $proc = Get-Process -Name 'WebMusicIsland' -ErrorAction SilentlyContinue
        $auto = $null -ne (Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'WebMusicIsland' -ErrorAction SilentlyContinue)
        Write-Host ("Running: {0} | BootAutostart: {1}" -f [bool]$proc, $auto)
    }
}
