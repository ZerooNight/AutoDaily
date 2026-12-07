# 建置單一執行檔：publish\AutoDaily.exe
$ErrorActionPreference = 'Stop'
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
# PATH 上的 dotnet 可能只有執行環境沒有 SDK，這時改用使用者目錄下的安裝
if (-not $dotnet -or -not (& $dotnet --list-sdks 2>$null)) {
    $dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
}

& $dotnet publish "$PSScriptRoot\AutoDaily\AutoDaily.csproj" `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -o "$PSScriptRoot\publish"
