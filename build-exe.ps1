<#
  Dongnipp 一键打包脚本（Windows / PowerShell）

  产物：dist\win-x64\Dongnipp.exe
        —— 自包含单文件，目标电脑无需安装 .NET 运行时。

  用法：
      powershell -ExecutionPolicy Bypass -File .\build-exe.ps1
      powershell -ExecutionPolicy Bypass -File .\build-exe.ps1 -Runtime win-arm64

  署名：LCX（刘晨翔）
#>
param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

Write-Host "== Dongnipp 打包 ==" -ForegroundColor Cyan

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    Write-Host "未找到 dotnet。请先安装 .NET 10 SDK：https://dotnet.microsoft.com/download" -ForegroundColor Red
    exit 1
}

$version = (& dotnet --version).Trim()
$major = [version]($version.Split('-')[0])
if ($major -lt [version]"10.0") {
    Write-Host "当前 SDK 为 $version，需要 .NET 10 或更高版本。" -ForegroundColor Red
    exit 1
}

Write-Host "SDK 版本：$version"
Write-Host "目标平台：$Runtime"
Write-Host "输出目录：dist\$Runtime"

$outDir = Join-Path $root "dist\$Runtime"
if (Test-Path $outDir) {
    Remove-Item $outDir -Recurse -Force
}

& dotnet publish ".\Dongnipp-CLI\Dongnipp.CLI.csproj" `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    -o $outDir

if ($LASTEXITCODE -ne 0) {
    Write-Host "发布失败，退出码 $LASTEXITCODE" -ForegroundColor Red
    exit $LASTEXITCODE
}

# 程序集名是 Dongnipp.CLI，最终产物统一改名为 Dongnipp.exe
$built = Join-Path $outDir "Dongnipp.CLI.exe"
$final = Join-Path $outDir "Dongnipp.exe"

if (Test-Path $built) {
    Move-Item $built $final -Force
}
elseif (-not (Test-Path $final)) {
    throw "未找到发布产物：$built"
}

$size = (Get-Item $final).Length / 1MB
Write-Host ""
Write-Host ("打包完成：{0}（{1:N1} MB）" -f $final, $size) -ForegroundColor Green
Write-Host "双击运行，或执行 .\dist\$Runtime\Dongnipp.exe help 查看命令。" -ForegroundColor DarkGray
