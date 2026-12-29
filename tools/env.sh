# Source before builds or downloads: keeps caches and temp files off C:.
_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
_w="$(cygpath -m "$_root" 2>/dev/null || echo "$_root")"
export NUGET_PACKAGES="$_w/.cache/nuget" NUGET_HTTP_CACHE_PATH="$_w/.cache/nuget-http"
export DOTNET_CLI_HOME="$_w/.cache/dotnet" PIP_CACHE_DIR="$_w/.cache/pip" UV_CACHE_DIR="$_w/.cache/uv"
export TEMP="$_w/.cache/tmp" TMP="$_w/.cache/tmp" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
mkdir -p "$TEMP" "$NUGET_PACKAGES" "$DOTNET_CLI_HOME"
if [ -d "$_root/.tools/dotnet" ]; then export DOTNET_ROOT="$_w/.tools/dotnet" PATH="$_root/.tools/dotnet:$PATH"; fi
# The Godot editor for this system, unpacked anywhere under .tools/godot.
case "$(uname -s)" in Linux) _g='Godot_*_mono_linux.x86_64' ;; *) _g='Godot_*_mono_win64_console.exe' ;; esac
export GODOT="$(find "$_root/.tools/godot" -name "$_g" -type f 2>/dev/null | sort | tail -n 1)"
