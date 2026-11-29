#!/usr/bin/env bash
# Dongnipp 交叉打包脚本（Linux / macOS，输出 Windows exe）
#
# 用法：
#   ./build-exe.sh              # 默认 win-x64
#   ./build-exe.sh win-arm64
#
# 署名：LCX（刘晨翔）
set -euo pipefail

RID="${1:-win-x64}"
cd "$(dirname "$0")"

if ! command -v dotnet >/dev/null 2>&1; then
    echo "未找到 dotnet，请先安装 .NET 10 SDK：https://dotnet.microsoft.com/download" >&2
    exit 1
fi

echo "== Dongnipp 打包 =="
echo "SDK 版本：$(dotnet --version)"
echo "目标平台：$RID"

rm -rf "dist/$RID"
dotnet publish Dongnipp-CLI/Dongnipp.CLI.csproj \
    -c Release \
    -r "$RID" \
    --self-contained true \
    -o "dist/$RID"

if [ -f "dist/$RID/Dongnipp.CLI.exe" ]; then
    mv "dist/$RID/Dongnipp.CLI.exe" "dist/$RID/Dongnipp.exe"
fi

echo
echo "打包完成："
ls -lh "dist/$RID"
