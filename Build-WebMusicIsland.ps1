$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$RootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$BinDir = Join-Path $RootDir 'bin'
New-Item -ItemType Directory -Path $BinDir -Force | Out-Null

$OutExe = Join-Path $BinDir 'WebMusicIsland.exe'
$SrcCs = Join-Path $RootDir 'WebMusicIsland.cs'

# Stop running instance cleanly BEFORE copying DLLs or rebuilding
if (Test-Path $OutExe) {
    try { & $OutExe --stop | Out-Null } catch {}
    Start-Sleep -Milliseconds 600
}
Get-Process -Name 'WebMusicIsland' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 250

$ManagedDlls = @(
    'Microsoft.Web.WebView2.Core.dll',
    'Microsoft.Web.WebView2.Wpf.dll',
    'Microsoft.Web.WebView2.WinForms.dll'
)
$NeedWebView2 = (-not (Test-Path (Join-Path $BinDir 'WebView2Loader.dll')))
foreach ($dll in $ManagedDlls) {
    if (-not (Test-Path (Join-Path $BinDir $dll))) { $NeedWebView2 = $true }
}

if ($NeedWebView2) {
    $LocalQl = if ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA 'Programs\QuickLook\QuickLook.Plugin\QuickLook.Plugin.HtmlViewer' } else { '' }
    if ($LocalQl -and (Test-Path (Join-Path $LocalQl 'Microsoft.Web.WebView2.Wpf.dll'))) {
        Write-Host "Copying WebView2 assemblies from local cache..."
        foreach ($dll in $ManagedDlls) {
            Copy-Item -LiteralPath (Join-Path $LocalQl $dll) -Destination (Join-Path $BinDir $dll) -Force
        }
        $NativeLoader = Join-Path $LocalQl 'runtimes\win-x64\native\WebView2Loader.dll'
        if (Test-Path $NativeLoader) {
            Copy-Item -LiteralPath $NativeLoader -Destination (Join-Path $BinDir 'WebView2Loader.dll') -Force
        }
    } else {
        Write-Host "Downloading official Microsoft.Web.WebView2 NuGet package (1.0.4370.26)..."
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $TmpPkg = Join-Path ([System.IO.Path]::GetTempPath()) ("webview2-" + [Guid]::NewGuid().ToString('N') + ".zip")
        $TmpExt = Join-Path ([System.IO.Path]::GetTempPath()) ("webview2-ext-" + [Guid]::NewGuid().ToString('N'))
        try {
            Invoke-WebRequest -Uri 'https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/1.0.4370.26' -OutFile $TmpPkg -UseBasicParsing
            [System.IO.Compression.ZipFile]::ExtractToDirectory($TmpPkg, $TmpExt)
            foreach ($dll in $ManagedDlls) {
                Copy-Item -LiteralPath (Join-Path $TmpExt "lib\net462\$dll") -Destination (Join-Path $BinDir $dll) -Force
            }
            Copy-Item -LiteralPath (Join-Path $TmpExt 'runtimes\win-x64\native\WebView2Loader.dll') -Destination (Join-Path $BinDir 'WebView2Loader.dll') -Force
        } finally {
            if (Test-Path $TmpPkg) { Remove-Item $TmpPkg -Force -ErrorAction SilentlyContinue }
            if (Test-Path $TmpExt) { Remove-Item $TmpExt -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
}

$FwDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$CscExe = Join-Path $FwDir 'csc.exe'
$WpfDir = Join-Path $FwDir 'WPF'

# Resolve WinRT Metadata (.winmd) across Windows 10/11 Client and GitHub Actions Windows Server SDK
$WinMdRefs = @()
$SysWinMd = 'C:\Windows\System32\WinMetadata'
if ((Test-Path (Join-Path $SysWinMd 'Windows.Media.winmd')) -and
    (Test-Path (Join-Path $SysWinMd 'Windows.Foundation.winmd')) -and
    (Test-Path (Join-Path $SysWinMd 'Windows.Storage.winmd'))) {
    $WinMdRefs = @(
        "/r:`"$(Join-Path $SysWinMd 'Windows.Foundation.winmd')`"",
        "/r:`"$(Join-Path $SysWinMd 'Windows.Media.winmd')`"",
        "/r:`"$(Join-Path $SysWinMd 'Windows.Storage.winmd')`""
    )
} else {
    $UnionHits = Get-ChildItem -Path 'C:\Program Files (x86)\Windows Kits\10\UnionMetadata\*\Windows.winmd' -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending
    if ($UnionHits -and $UnionHits.Count -gt 0) {
        $WinMdRefs = @("/r:`"$($UnionHits[0].FullName)`"")
    } else {
        $ContractRoot = 'C:\Program Files (x86)\Windows Kits\10\References'
        $Univ = Get-ChildItem -Path $ContractRoot -Filter 'Windows.Foundation.UniversalApiContract.winmd' -Recurse -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
        $Found = Get-ChildItem -Path $ContractRoot -Filter 'Windows.Foundation.FoundationContract.winmd' -Recurse -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
        if ($Univ -and $Found) {
            $WinMdRefs = @("/r:`"$($Found.FullName)`"", "/r:`"$($Univ.FullName)`"")
        } else {
            throw "Could not locate Windows WinRT metadata (.winmd) in System32\WinMetadata or Windows Kits\10."
        }
    }
}

$Refs = @(
    "/r:`"$(Join-Path $WpfDir 'PresentationFramework.dll')`"",
    "/r:`"$(Join-Path $WpfDir 'PresentationCore.dll')`"",
    "/r:`"$(Join-Path $WpfDir 'WindowsBase.dll')`"",
    "/r:`"$(Join-Path $FwDir 'System.Xaml.dll')`"",
    "/r:`"$(Join-Path $FwDir 'System.Windows.Forms.dll')`"",
    "/r:`"$(Join-Path $FwDir 'System.Drawing.dll')`"",
    "/r:`"$(Join-Path $FwDir 'System.Web.Extensions.dll')`"",
    "/r:`"$(Join-Path $FwDir 'System.Runtime.WindowsRuntime.dll')`"",
    "/r:`"$(Join-Path $FwDir 'System.Runtime.dll')`"",
    "/r:`"$(Join-Path $FwDir 'System.Threading.Tasks.dll')`"",
    "/r:`"$(Join-Path $FwDir 'System.Runtime.InteropServices.WindowsRuntime.dll')`"",
    "/r:`"$(Join-Path $BinDir 'Microsoft.Web.WebView2.Core.dll')`"",
    "/r:`"$(Join-Path $BinDir 'Microsoft.Web.WebView2.Wpf.dll')`""
) + $WinMdRefs

$CmdArgs = @(
    '/nologo',
    '/optimize+',
    '/platform:x64',
    '/target:winexe',
    "/out:`"$OutExe`""
) + $Refs + @("`"$SrcCs`"")

Write-Host "Compiling WebMusicIsland.exe ..."
& $CscExe $CmdArgs
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe failed with exit code $LASTEXITCODE"
}
Write-Host "Build succeeded: $OutExe"
