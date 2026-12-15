#!/usr/bin/env bash
# End-to-end smoke test: runs a throwaway Jellyfin in Docker with the plugin installed,
# builds a small library, then checks every Targeted Scan decision path.
#
#   scripts/smoke-test.sh [image] [tfm]
#   scripts/smoke-test.sh jellyfin/jellyfin:10.11.11 net9.0
#   scripts/smoke-test.sh jellyfin/jellyfin:unstable net10.0
#
# Needs: docker, dotnet SDK (or set PLUGIN_DLL to a built DLL), curl, python3.
set -euo pipefail

IMAGE="${1:-jellyfin/jellyfin:10.11.11}"
TFM="${2:-net9.0}"
PORT="${PORT:-18096}"
FILMS="${FILMS:-100}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
WORK="$(mktemp -d)"
NAME="ts-smoke-$$"
B="http://127.0.0.1:${PORT}"
PASS=0 FAIL=0

cleanup() { docker rm -f "$NAME" >/dev/null 2>&1 || true; rm -rf "$WORK"; }
trap cleanup EXIT

ok()   { echo "  PASS  $1"; PASS=$((PASS + 1)); }
bad()  { echo "  FAIL  $1"; FAIL=$((FAIL + 1)); }
check() { if [ "$2" = "$3" ]; then ok "$1"; else bad "$1 (got '$2', want '$3')"; fi; }

echo "== build plugin ($TFM)"
DLL="${PLUGIN_DLL:-}"
if [ -z "$DLL" ]; then
  dotnet build "$ROOT/Jellyfin.Plugin.TargetedScan/Jellyfin.Plugin.TargetedScan.csproj" -f "$TFM" -c Release -nologo -v q >/dev/null
  DLL="$ROOT/Jellyfin.Plugin.TargetedScan/bin/Release/$TFM/Jellyfin.Plugin.TargetedScan.dll"
fi
ABI=$([ "$TFM" = net9.0 ] && echo 10.11.0.0 || echo 12.0.0.0)
mkdir -p "$WORK/config/plugins/TargetedScan_0.0.0.1" "$WORK/cache" "$WORK/media/movies" "$WORK/media/tv"
cp "$DLL" "$WORK/config/plugins/TargetedScan_0.0.0.1/"
printf '{"guid":"541a1b7a-9b88-4ddd-b282-1bdc24868ea8","name":"Targeted Scan","targetAbi":"%s","version":"0.0.0.1","status":"Active","autoUpdate":false,"assemblies":[]}' "$ABI" \
  > "$WORK/config/plugins/TargetedScan_0.0.0.1/meta.json"

echo "== media ($FILMS films, 1 series)"
docker run --rm --user "$(id -u):$(id -g)" -v "$WORK/media:/media" --entrypoint /usr/lib/jellyfin-ffmpeg/ffmpeg "$IMAGE" \
  -v error -f lavfi -i testsrc=size=160x90:rate=5 -f lavfi -i sine -t 2 -c:v libx264 -c:a aac /media/sample.mkv
cd "$WORK/media"
for i in $(seq -w 1 "$FILMS"); do mkdir -p "movies/Film $i (2001)"; ln sample.mkv "movies/Film $i (2001)/Film $i (2001).mkv"; done
mkdir -p "tv/Test Show/Season 01"
for e in 01 02; do ln sample.mkv "tv/Test Show/Season 01/Test Show - S01E$e.mkv"; done

echo "== start $IMAGE"
docker run -d --name "$NAME" --user "$(id -u):$(id -g)" -p "127.0.0.1:${PORT}:8096" \
  -v "$WORK/config:/config" -v "$WORK/cache:/cache" -v "$WORK/media:/media" "$IMAGE" >/dev/null
for _ in $(seq 1 60); do curl -sf "$B/health" >/dev/null 2>&1 && break; sleep 2; done

H='Content-Type: application/json'
# the startup wizard can lag the health check by a few seconds on newer builds
for _ in $(seq 1 30); do
  curl -sf -X POST "$B/Startup/Configuration" -H "$H" -d '{"UICulture":"en-US","MetadataCountryCode":"GB","PreferredMetadataLanguage":"en"}' && break
  sleep 2
done
curl -sf "$B/Startup/User" >/dev/null
curl -sf -X POST "$B/Startup/User" -H "$H" -d '{"Name":"smoke","Password":"smoke-local-only"}'
curl -sf -X POST "$B/Startup/Complete"
DEV='MediaBrowser Client="smoke", Device="smoke", DeviceId="smoke1", Version="1"'
TOK=$(curl -sf -X POST "$B/Users/AuthenticateByName" -H "$H" -H "Authorization: $DEV" \
  -d '{"Username":"smoke","Pw":"smoke-local-only"}' | python3 -c 'import json,sys;print(json.load(sys.stdin)["AccessToken"])')
A="Authorization: $DEV, Token=\"$TOK\""
st=$(curl -sf "$B/Plugins" -H "$A" | python3 -c 'import json,sys;print(next((p["Status"] for p in json.load(sys.stdin) if p["Name"]=="Targeted Scan"),"missing"))')
check "plugin loaded" "$st" Active

for lib in "Movies|movies|/media/movies" "Shows|tvshows|/media/tv"; do
  IFS='|' read -r n ct p <<<"$lib"
  curl -sf -X POST "$B/Library/VirtualFolders?name=$n&collectionType=$ct&refreshLibrary=true" -H "$A" -H "$H" \
    -d "{\"LibraryOptions\":{\"EnableInternetProviders\":false,\"PathInfos\":[{\"Path\":\"$p\"}]}}"
done
echo "== initial scan"
sleep 3
curl -sf -X POST "$B/Library/Refresh" -H "$A"
want=$((FILMS + 3))
for _ in $(seq 1 120); do
  n=$(curl -sf "$B/Items?Recursive=true&IncludeItemTypes=Movie,Episode,Series&Limit=0" -H "$A" | python3 -c 'import json,sys;print(json.load(sys.stdin)["TotalRecordCount"])')
  [ "$n" -ge "$want" ] && break; sleep 3
done
for _ in $(seq 1 60); do
  st=$(curl -sf "$B/ScheduledTasks" -H "$A" | python3 -c 'import json,sys;print([t["State"] for t in json.load(sys.stdin) if t["Key"]=="RefreshLibrary"][0])')
  [ "$st" = Idle ] && break; sleep 3
done
check "initial items" "$n" "$want"
[ "$n" = "$want" ] || { echo "initial scan incomplete; later checks would be meaningless"; exit 1; }

curl -sf -X POST "$B/TargetedScan/Configuration" -H "$A" -H "$H" \
  -d '{"delaySeconds":1,"pathMappings":"/movies/ => /media/movies/","fallbackToLibraryMonitor":true}' && ok "save settings" || bad "save settings"

count() {  # $1=path substring $2=types
  curl -sf "$B/Items?Recursive=true&IncludeItemTypes=$2&Fields=Path&Limit=5000" -H "$A" |
    python3 -c 'import json,sys;print(sum(1 for i in json.load(sys.stdin)["Items"] if sys.argv[1] in i.get("Path","")))' "$1"
}
post() {  # $1=path → http code
  curl -s -o /dev/null -w '%{http_code}' -X POST "$B/TargetedScan/Library/Media/Updated" -H "$A" -H "$H" \
    -d "{\"Updates\":[{\"Path\":\"$1\",\"UpdateType\":\"Created\"}]}"
}
waitfor() {  # $1=substring $2=type $3=want → seconds or "timeout"
  local t0; t0=$(date +%s)
  for _ in $(seq 1 60); do [ "$(count "$1" "$2")" = "$3" ] && { echo $(( $(date +%s) - t0 )); return; }; sleep 1; done
  echo timeout
}

echo "== decisions"
check "connection test: System/Configuration" "$(curl -s -o /dev/null -w '%{http_code}' "$B/TargetedScan/System/Configuration" -H "$A")" 200
check "connection test: Items" "$(curl -s -o /dev/null -w '%{http_code}' "$B/TargetedScan/Items" -H "$A")" 200
check "no API key → 401" "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$B/TargetedScan/Paths" -H "$H" -d '{"paths":["/media/x"]}')" 401
check "dot-dot path → 400" "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$B/TargetedScan/Paths" -H "$A" -H "$H" -d '{"paths":["/media/movies/../../etc"]}')" 400

mkdir "movies/New Film (2024)"; ln sample.mkv "movies/New Film (2024)/New Film (2024).mkv"
check "new film: http" "$(post "/media/movies/New Film (2024)/New Film (2024).mkv")" 204
s=$(waitfor "New Film (2024)" Movie 1); [ "$s" != timeout ] && ok "new film added in ${s}s" || bad "new film added"

mkdir "movies/Mapped Film (2024)"; ln sample.mkv "movies/Mapped Film (2024)/Mapped Film (2024).mkv"
post "/movies/Mapped Film (2024)/Mapped Film (2024).mkv" >/dev/null
[ "$(waitfor "Mapped Film (2024)" Movie 1)" != timeout ] && ok "path mapping" || bad "path mapping"

ln sample.mkv "tv/Test Show/Season 01/Test Show - S01E03.mkv"
post "/media/tv/Test Show/Season 01/Test Show - S01E03.mkv" >/dev/null
[ "$(waitfor "S01E03" Episode 1)" != timeout ] && ok "new episode in known series" || bad "new episode in known series"

mkdir -p "tv/New Show/Season 01"; ln sample.mkv "tv/New Show/Season 01/New Show - S01E01.mkv"
post "/media/tv/New Show/Season 01/New Show - S01E01.mkv" >/dev/null
[ "$(waitfor "New Show - S01E01" Episode 1)" != timeout ] && ok "new series with episode" || bad "new series with episode"

rm "movies/Film 002 (2001)/Film 002 (2001).mkv"; ln sample.mkv "movies/Film 002 (2001)/Film 002 (2001) Bluray.mkv"
post "/media/movies/Film 002 (2001)/Film 002 (2001) Bluray.mkv" >/dev/null
[ "$(waitfor "Film 002 (2001) Bluray" Movie 1)" != timeout ] && check "upgrade: old entry removed" "$(count "Film 002 (2001)/Film 002 (2001).mkv" Movie)" 0 || bad "upgrade: new file added"

rm -r "movies/Film 001 (2001)"; post "/media/movies/Film 001 (2001)/Film 001 (2001).mkv" >/dev/null
[ "$(waitfor "Film 001 (2001)" Movie 0)" != timeout ] && ok "removed film" || bad "removed film"

rm "tv/Test Show/Season 01/Test Show - S01E02.mkv"; post "/media/tv/Test Show/Season 01/Test Show - S01E02.mkv" >/dev/null
[ "$(waitfor "S01E02" Episode 0)" != timeout ] && ok "removed episode" || bad "removed episode"

curl -sf -X POST "$B/TargetedScan/Configuration" -H "$A" -H "$H" \
  -d '{"delaySeconds":1,"pathMappings":"/movies/ => /media/movies/","fallbackToLibraryMonitor":true,"removeMissingItems":false}'
rm -r "movies/Film 004 (2001)"; post "/media/movies/Film 004 (2001)/Film 004 (2001).mkv" >/dev/null; sleep 5
check "removal turned off: entry kept" "$(count "Film 004 (2001)" Movie)" 1
curl -sf -X POST "$B/TargetedScan/Configuration" -H "$A" -H "$H" \
  -d '{"delaySeconds":1,"pathMappings":"/movies/ => /media/movies/","fallbackToLibraryMonitor":true,"removeMissingItems":true}'

before=$(count "/media/movies/" Movie)
mv movies movies_offline; post "/media/movies/Film 003 (2001)/Film 003 (2001).mkv" >/dev/null; sleep 6; mv movies_offline movies
check "offline library: nothing removed" "$(count "/media/movies/" Movie)" "$before"

post "/elsewhere/x.mkv" >/dev/null; sleep 4
last=$(curl -sf "$B/TargetedScan/Status" -H "$A" | python3 -c 'import json,sys;print(json.load(sys.stdin)["recent"][0]["action"])')
check "outside libraries → fallback" "$last" FallbackToMonitor

errs=$(docker logs "$NAME" 2>&1 | grep -c 'TargetedScan.*\[ERR\]\|\[ERR\].*TargetedScan' || true)
check "no plugin errors in log" "$errs" 0

echo "== $IMAGE ($TFM): $PASS passed, $FAIL failed"
[ "$FAIL" -eq 0 ]
