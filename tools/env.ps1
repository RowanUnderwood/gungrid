# Dot-source before builds or downloads: keeps caches and temp files off C:.
$root = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $root '.cache'
$env:NUGET_PACKAGES = "$cache\nuget"
$env:NUGET_HTTP_CACHE_PATH = "$cache\nuget-http"
$env:DOTNET_CLI_HOME = "$cache\dotnet"
$env:PIP_CACHE_DIR = "$cache\pip"
$env:UV_CACHE_DIR = "$cache\uv"
$env:TEMP = "$cache\tmp"
$env:TMP = "$cache\tmp"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
New-Item -ItemType Directory -Force $env:TEMP, $env:NUGET_PACKAGES, $env:DOTNET_CLI_HOME | Out-Null
if (Test-Path "$root\.tools\dotnet\dotnet.exe") {
    $env:DOTNET_ROOT = "$root\.tools\dotnet"
    $env:PATH = "$root\.tools\dotnet;$env:PATH"
}
