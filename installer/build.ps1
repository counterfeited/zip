param([string]$Version = "1.0.0")
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot
$pub  = Join-Path $PSScriptRoot "publish"
$dist = Join-Path $PSScriptRoot "dist"
Remove-Item $pub -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $dist -Force | Out-Null

dotnet publish "$root\zip.csproj" -c Release -p:Platform=x64 -r win-x64 --self-contained true `
    -p:Version=$Version -p:DebugType=none -p:DebugSymbols=false -o $pub
if ($LASTEXITCODE) { throw "publish failed" }

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe /optimize+ /out:"$pub\Uninstall zip.exe" /win32icon:"$root\Assets\zip.ico" `
    /r:System.Windows.Forms.dll "$PSScriptRoot\Uninstaller\Uninstall.cs"
if ($LASTEXITCODE) { throw "uninstaller compile failed" }

Push-Location $root
dotnet tool restore | Out-Null
dotnet wix extension add WixToolset.UI.wixext/5.0.2 | Out-Null
$msi = Join-Path $dist "zip-$Version-x64.msi"
dotnet wix build "$PSScriptRoot\zip.wxs" -ext WixToolset.UI.wixext -arch x64 `
    -d Version=$Version -d PublishDir=$pub -d IconFile="$root\Assets\zip.ico" -o $msi
if ($LASTEXITCODE) { throw "wix build failed" }
Pop-Location
"{0}  ({1:N1} MB)" -f $msi, ((Get-Item $msi).Length / 1MB)
