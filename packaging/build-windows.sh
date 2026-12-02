#!/usr/bin/env bash
# Builds dist/win-x64 (the Windows app and OpenHW Helper, self-contained) from Linux — what
# packaging/windows/build.ps1 builds on Windows, without the copy to C:\StandAlone\OpenHW. The SDK doesn't put a
# program's Win32 resources into its .exe when it runs on Linux, so tools/apphost-resources copies them (icon and
# version info) from each .dll afterwards. publish-release.py zips dist/win-x64.
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
cd "$repo"

if [[ -n "$(git status --porcelain --untracked-files=no)" ]]; then # the app shows the revision: no "-dirty" builds
    echo "Commit first: the working tree has uncommitted changes." >&2
    exit 1
fi

out="$repo/dist/win-x64"
rm -rf "$out"
for project in src/OpenHW.App/OpenHW.App.csproj src/OpenHW.Helper/OpenHW.Helper.csproj; do
    dotnet publish "$project" -c Release -r win-x64 --self-contained -o "$out" -p:DebugType=none -v q -nologo
done

tool="$(mktemp -d)"
trap 'rm -rf "$tool"' EXIT
dotnet build tools/apphost-resources/apphost-resources.csproj -c Release -o "$tool" -v q -nologo >/dev/null
for app in openhw openhw-helper; do
    dotnet "$tool/apphost-resources.dll" "$out/$app.exe" "$out/$app.dll"
done

# The program icon must be in openhw.exe (Explorer, Start, shortcuts): its resource section is ~30 KB with it.
rsrc_hex=$(objdump -h "$out/openhw.exe" | awk '$2 == ".rsrc" { print $3 }')
rsrc=$((16#${rsrc_hex:-0}))
if (( ${rsrc:-0} < 16384 )); then
    echo "openhw.exe has no program icon (.rsrc ${rsrc:-?} bytes)" >&2
    exit 1
fi
echo "Built $out ($(strings -el "$out/openhw.exe" | grep -A1 -x ProductVersion | tail -1))"
