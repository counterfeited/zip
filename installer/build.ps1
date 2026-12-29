param([string]$Version)
$ErrorActionPreference = "Stop"
$src = Join-Path (Split-Path $PSScriptRoot) "src"
if (-not $Version) { $Version = ([xml](Get-Content "$src\zip.csproj")).Project.PropertyGroup.Version }
$pub  = Join-Path $PSScriptRoot "publish"
$dist = Join-Path $PSScriptRoot "dist"
Remove-Item $pub -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $dist -Force | Out-Null

dotnet publish "$src\zip.csproj" -c Release -p:Platform=x64 -r win-x64 --self-contained true `
    -p:Version=$Version -p:DebugType=none -p:DebugSymbols=false -o $pub
if ($LASTEXITCODE) { throw "publish failed" }

# .NET comes with the app, so its license has to as well.
$net = ((Get-Content "$pub\zip.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks | Where-Object name -eq "Microsoft.NETCore.App").version
$pack = Join-Path ((dotnet nuget locals global-packages --list) -replace "^global-packages: ") "microsoft.netcore.app.runtime.win-x64\$net"
Copy-Item "$pack\LICENSE.TXT" "$pub\assets\dotnet-license.txt"
Copy-Item "$pack\THIRD-PARTY-NOTICES.TXT" "$pub\assets\dotnet-notices.txt"

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe /optimize+ /out:"$pub\uninstall zip.exe" /win32icon:"$src\assets\zip.ico" `
    /r:System.Windows.Forms.dll "$PSScriptRoot\uninstall.cs"
if ($LASTEXITCODE) { throw "uninstaller compile failed" }

Push-Location $PSScriptRoot
dotnet tool restore | Out-Null
dotnet wix extension add WixToolset.UI.wixext/5.0.2 | Out-Null
$msi = Join-Path $dist "zip-$Version-x64.msi"
dotnet wix build "$PSScriptRoot\zip.wxs" -ext WixToolset.UI.wixext -arch x64 -loc "$PSScriptRoot\text.wxl" -culture en-us -b $PSScriptRoot `
    -d Version=$Version -d PublishDir=$pub -d IconFile="$src\assets\zip.ico" -o $msi
if ($LASTEXITCODE) { throw "wix build failed" }
Pop-Location
"{0}  ({1:N1} MB)" -f $msi, ((Get-Item $msi).Length / 1MB)
