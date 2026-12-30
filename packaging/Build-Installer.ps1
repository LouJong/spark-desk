#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$IsccPath,
    [string]$BuildRoot = (Join-Path $env:TEMP 'SparkDesk-Pack')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$project = Join-Path $PSScriptRoot '..\SparkDesk.csproj'
$runtime = '9.0.23'
$config = ([xml](Get-Content -LiteralPath $project -Raw -Encoding UTF8)).Project
$webview = ($config.ItemGroup.PackageReference | Where-Object Include -eq 'Microsoft.Web.WebView2').Version
$version = $config.PropertyGroup.Version
if (!$OutputDirectory) {
    $downloads = Get-ItemPropertyValue 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders' -Name '{374DE290-123F-4565-9164-39C4925E467B}'
    $OutputDirectory = Join-Path $downloads '火花助手'
}

# Use a new publish folder on every build. Never collect files from a live installation.
$BuildRoot = [IO.Path]::GetFullPath($BuildRoot)
$packages = Join-Path $BuildRoot 'packages'
$publish = Join-Path $BuildRoot ('publish-' + [guid]::NewGuid().ToString('N'))
$bootstrapper = Join-Path $BuildRoot 'MicrosoftEdgeWebview2Setup.exe'
New-Item -ItemType Directory -Force -Path $publish, $OutputDirectory | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path

if (!$IsccPath) {
    # Portable Inno Setup, pinned to the official signed release. No system registration.
    $tool = Join-Path $BuildRoot 'innosetup-7.1.1-x64.exe'
    $toolDir = Join-Path $BuildRoot 'InnoSetup-7.1.1'
    $IsccPath = Join-Path $toolDir 'ISCC.exe'
    if (!(Test-Path -LiteralPath $tool)) {
        Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe' -OutFile $tool
    }
    if ((Get-FileHash -LiteralPath $tool -Algorithm SHA256).Hash -ne '8A5A6711C3766A6E5FB74F280BA0E3551E719CE94538D901FDBD1F8F9920B3F0') {
        throw "Inno Setup 校验失败，请检查构建缓存中的 $tool"
    }
    $install = Start-Process -FilePath $tool -ArgumentList '/PORTABLE=1','/VERYSILENT','/NOICONS','/NORESTART','/SUPPRESSMSGBOXES',('/DIR="' + $toolDir + '"') -WindowStyle Hidden -Wait -PassThru
    if ($install.ExitCode -ne 0) { throw '无法准备 Inno Setup 编译器。' }
}
if (!(Test-Path -LiteralPath $IsccPath -PathType Leaf)) { throw '找不到 ISCC.exe。' }

Invoke-WebRequest -UseBasicParsing -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $bootstrapper
$signature = Get-AuthenticodeSignature -LiteralPath $bootstrapper
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '^CN=Microsoft Corporation,') {
    throw 'WebView2 引导程序未通过微软签名验证。'
}

$common = @($project, '-r', 'win-x64', '--artifacts-path', (Join-Path $BuildRoot 'artifacts'),
    '-p:Configuration=Release', '-p:SelfContained=true', "-p:RuntimeFrameworkVersion=$runtime",
    '-p:DebugSymbols=false', '-p:DebugType=None', '-p:UseSharedCompilation=false')
dotnet restore @common --configfile (Join-Path $PSScriptRoot 'NuGet.Config') --packages $packages
if ($LASTEXITCODE) { throw '还原运行库失败。' }
dotnet publish @common --no-restore --output $publish
if ($LASTEXITCODE) { throw '发布失败。' }
if ((Get-Item -LiteralPath "$publish\SparkDesk.exe").VersionInfo.ProductVersion -ne $version) {
    throw '应用版本与项目版本不一致，已停止打包。'
}

$notices = Join-Path $publish 'licenses'
New-Item -ItemType Directory -Path $notices | Out-Null
Copy-Item "$packages\microsoft.netcore.app.runtime.win-x64\$runtime\LICENSE.TXT" "$notices\dotnet.txt"
Copy-Item "$packages\microsoft.netcore.app.runtime.win-x64\$runtime\THIRD-PARTY-NOTICES.TXT" $notices
Copy-Item "$packages\microsoft.windowsdesktop.app.runtime.win-x64\$runtime\LICENSE" "$notices\desktop.txt"
Copy-Item "$packages\microsoft.web.webview2\$webview\LICENSE.txt" "$notices\WebView2.txt"
Copy-Item "$packages\microsoft.web.webview2\$webview\NOTICE.txt" "$notices\WebView2-notice.txt"

& $IsccPath --quiet "--output-dir=$OutputDirectory" "--define=PublishDir=$publish" "--define=Bootstrapper=$bootstrapper" (Join-Path $PSScriptRoot 'SparkDesk.iss')
if ($LASTEXITCODE) { throw '安装包编译失败。' }
Get-Item -LiteralPath (Join-Path $OutputDirectory "火花助手-安装包-$version-x64.exe") | Select-Object -ExpandProperty FullName
