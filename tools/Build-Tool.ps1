#requires -Version 5.1
[CmdletBinding()]
param([switch]$VerifyOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = (Get-Content -LiteralPath "$root\VERSION" -Raw).Trim()
$engine = Get-Content "$root\vendor\oneclick-usb-booting-helper\engine-manifest.json" -Raw | ConvertFrom-Json
if ($engine.engineVersion -ne '2.0.0' -or $engine.apiVersion -ne '2.0' -or
    $engine.coreRoot -ne 'src/OneClickUsbBoot.Core') { throw 'OneClick v2.0.0 서브모듈을 확인하세요.' }

$project = "$root\src\AsanSidChangeTool"
$manifest = [xml](Get-Content "$project\app.manifest" -Raw)
if ($version -notmatch '^\d+\.\d+\.\d+$' -or $manifest.assembly.assemblyIdentity.version -ne "$version.0") {
    throw 'VERSION과 매니페스트를 확인하세요.'
}
$name = "SID_Change_Aux_Tool_v$version.exe"
$dist = "$root\dist"
$exe = "$dist\$name"
if (!$VerifyOnly) {
    $builder = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
    if (!(Test-Path $builder)) { $builder = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe" }
    & $builder "$project\AsanSidChangeTool.csproj" /t:Rebuild /p:Configuration=Release /p:TreatWarningsAsErrors=true /verbosity:minimal /nologo
    if ($LASTEXITCODE) { throw '컴파일 실패' }
    [void][IO.Directory]::CreateDirectory($dist)
    Copy-Item "$project\bin\Release\AsanSidChangeTool.exe" $exe -Force
}
$bytes = [IO.File]::ReadAllBytes($exe)
$assembly = [Reflection.Assembly]::ReflectionOnlyLoad($bytes)
$external = $assembly.GetReferencedAssemblies() | Where-Object {
    $_.Name -notin 'mscorlib','System','System.Core','System.Windows.Forms','System.Drawing','System.Management','System.ServiceProcess','System.Web.Extensions','System.Xml'
}
if ($external -or (Get-ChildItem $dist -Filter '*.dll') -or
    $assembly.GetName().Version.ToString() -ne "$version.0" -or
    [BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 60) + 92) -ne 2) {
    throw 'WinExe 형식, 버전 또는 외부 DLL 검사 실패'
}
$sum = (Get-FileHash -Algorithm SHA256 $exe).Hash + "  $name"
if (!$VerifyOnly) { Set-Content "$dist\SHA256SUMS.txt" $sum -Encoding Ascii }
if ((Get-Content "$dist\SHA256SUMS.txt" -Raw).Trim() -cne $sum) { throw 'SHA-256 불일치' }
Write-Output $sum
