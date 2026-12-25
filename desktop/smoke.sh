#!/bin/sh
# Opens the debug build in a real window with a fake API and runs smoke.js in it. Fails on any FAIL line, or if an artifact manages
# to reach the network (port 8788 stands for the outside).
#   dotnet build desktop -c Debug && sh desktop/smoke.sh        (Linux without a screen: xvfb-run -a dbus-run-session sh desktop/smoke.sh)
cd "$(dirname "$0")/.." || exit 1
tmp=$(mktemp -d)
python3 tools/mock_api.py 8787 >/dev/null 2>&1 & api=$!
(cd "$tmp" && exec python3 -m http.server 8788 --bind 127.0.0.1) >"$tmp/leak" 2>&1 & out=$!
export CAMRA_DATA_DIR="$tmp/data" CAMRA_HOME="$tmp/home" CAMRA_API_KEY=test CAMRA_BASE_URL=http://127.0.0.1:8787/v1 CAMRA_SITE_URL=http://127.0.0.1:8787 CAMRA_TEST_JS="$PWD/desktop/smoke.js"
# both servers answer before the app starts, otherwise its calls time out and nothing would see an artifact reach the outside
for url in http://127.0.0.1:8787/s/ http://127.0.0.1:8788/; do
  curl -sf --retry 90 --retry-delay 1 --retry-all-errors --connect-timeout 1 --retry-max-time 90 -o /dev/null $url || { echo "$url does not answer"; kill $api $out; exit 1; }
done
desktop/bin/Debug/net11.0/CamraClient >"$tmp/log" 2>&1 & app=$!
i=0; while [ $i -lt 150 ] && ! grep -q "\[test\] done" "$tmp/log" && kill -0 $app 2>/dev/null; do sleep 1; i=$((i + 1)); done
[ -n "$SMOKE_SHOT" ] && sh -c "$SMOKE_SHOT"
kill $app $api $out 2>/dev/null
grep "\[test\]" "$tmp/log" || cat "$tmp/log"
if ! grep -q "\[test\] done" "$tmp/log" || grep -q "FAIL" "$tmp/log"; then echo "smoke test failed"; exit 1; fi
if grep -q "GET /leak" "$tmp/leak"; then echo "an artifact reached the network"; exit 1; fi
echo "smoke test ok"
