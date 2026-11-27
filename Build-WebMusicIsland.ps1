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
$WinMdFiles = @()
$SysWinMd = 'C:\Windows\System32\WinMetadata'
if ((Test-Path (Join-Path $SysWinMd 'Windows.Media.winmd')) -and
    (Test-Path (Join-Path $SysWinMd 'Windows.Foundation.winmd')) -and
    (Test-Path (Join-Path $SysWinMd 'Windows.Storage.winmd'))) {
    $WinMdFiles = @(
        (Join-Path $SysWinMd 'Windows.Foundation.winmd'),
        (Join-Path $SysWinMd 'Windows.Media.winmd'),
        (Join-Path $SysWinMd 'Windows.Storage.winmd')
    )
} else {
    $UnionHits = Get-ChildItem -Path 'C:\Program Files (x86)\Windows Kits\10\UnionMetadata\*\Windows.winmd' -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending
    if ($UnionHits -and $UnionHits.Count -gt 0) {
        $WinMdFiles = @($UnionHits[0].FullName)
    } else {
        $ContractRoot = 'C:\Program Files (x86)\Windows Kits\10\References'
        $Univ = Get-ChildItem -Path $ContractRoot -Filter 'Windows.Foundation.UniversalApiContract.winmd' -Recurse -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
        $Found = Get-ChildItem -Path $ContractRoot -Filter 'Windows.Foundation.FoundationContract.winmd' -Recurse -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
        if ($Univ -and $Found) {
            $WinMdFiles = @($Found.FullName, $Univ.FullName)
        } else {
            throw "Could not locate Windows WinRT metadata (.winmd) in System32\WinMetadata or Windows Kits\10."
        }
    }
}

$RefFiles = @(
    (Join-Path $WpfDir 'PresentationFramework.dll'),
    (Join-Path $WpfDir 'PresentationCore.dll'),
    (Join-Path $WpfDir 'WindowsBase.dll'),
    (Join-Path $FwDir 'System.Xaml.dll'),
    (Join-Path $FwDir 'System.Windows.Forms.dll'),
    (Join-Path $FwDir 'System.Drawing.dll'),
    (Join-Path $FwDir 'System.Web.Extensions.dll'),
    (Join-Path $FwDir 'System.Runtime.WindowsRuntime.dll'),
    (Join-Path $FwDir 'System.Runtime.dll'),
    (Join-Path $FwDir 'System.Threading.Tasks.dll'),
    (Join-Path $FwDir 'System.Runtime.InteropServices.WindowsRuntime.dll'),
    (Join-Path $BinDir 'Microsoft.Web.WebView2.Core.dll'),
    (Join-Path $BinDir 'Microsoft.Web.WebView2.Wpf.dll')
) + $WinMdFiles

# Use a csc.exe response file (.rsp) so argument quoting is 100% identical across Windows PowerShell 5.1 and PowerShell 7 (pwsh)
$RspLines = @(
    '/nologo',
    '/optimize+',
    '/platform:x64',
    '/target:winexe',
    "/out:`"$OutExe`""
)
foreach ($rf in $RefFiles) {
    $RspLines += "/r:`"$rf`""
}
$RspLines += "`"$SrcCs`""

$TmpRsp = Join-Path ([System.IO.Path]::GetTempPath()) ("wmi-csc-" + [Guid]::NewGuid().ToString('N') + ".rsp")
try {
    [System.IO.File]::WriteAllLines($TmpRsp, $RspLines, [System.Text.Encoding]::UTF8)
    Write-Host "Compiling WebMusicIsland.exe ..."
    & $CscExe "@$TmpRsp"
    if ($LASTEXITCODE -ne 0) {
        throw "csc.exe failed with exit code $LASTEXITCODE"
    }
} finally {
    if (Test-Path $TmpRsp) { Remove-Item $TmpRsp -Force -ErrorAction SilentlyContinue }
}
Write-Host "Build succeeded: $OutExe"
