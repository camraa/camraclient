#!/bin/sh
# tests/run.sh <folder of Ghidra>: installs the extension in a new user folder, then runs src/test in Ghidra. After: gradle buildExtension testJar
set -eu
ghidra=$1
here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'kill $mock $tls 2>/dev/null || true; rm -rf "$work"' EXIT
version=$(sed -n 's/^application.version=//p' "$ghidra/Ghidra/application.properties")
name=$(sed -n 's/^application.release.name=//p' "$ghidra/Ghidra/application.properties")
export XDG_CONFIG_HOME="$work/config" CAMRA_HOME="$work/home"
extensions="$XDG_CONFIG_HOME/$(id -un)-ghidra/ghidra_${version}_$name/Extensions"
mkdir -p "$extensions" "$CAMRA_HOME/.config/camra/reverse" "$work/project" "$work/scripts"
unzip -q "$here/../build/distributions/camra-ghidra.zip" -d "$extensions"
cp "$here/../build/libs/CamraTest.jar" "$extensions/Camra/lib/"
cp "$here/CamraSelfTest.java" "$work/scripts/"
gcc -O1 -s -o "$work/sample" "$here/sample.c"

python3 "$here/../../ida/tests/mock_api.py" 8471 & mock=$!
openssl req -x509 -newkey rsa:2048 -nodes -subj /CN=127.0.0.1 -addext subjectAltName=IP:127.0.0.1 -keyout "$work/key.pem" -out "$work/cert.pem" 2>/dev/null
openssl s_server -quiet -accept 8472 -key "$work/key.pem" -cert "$work/cert.pem" -www >/dev/null 2>&1 & tls=$!
echo '{"site": "http://127.0.0.1:8471", "api": "http://127.0.0.1:8471/v1"}' > "$CAMRA_HOME/.config/camra/reverse/settings.json"

"$ghidra/support/analyzeHeadless" "$work/project" test -import "$work/sample" -scriptPath "$work/scripts" \
	-postScript CamraSelfTest.java "$work/ok" https://127.0.0.1:8472/v1 > "$work/log" 2>&1 || true
grep -A400 "SCRIPT:.*CamraSelfTest" "$work/log" | grep -v "^INFO  .*ANALYZING\|^$" || cat "$work/log"
[ "$(cat "$work/ok" 2>/dev/null)" = ok ] || { echo "FAILED in Ghidra $version"; exit 1; }
echo "OK in Ghidra $version"
