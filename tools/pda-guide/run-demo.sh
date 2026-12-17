#!/usr/bin/env bash
set -euo pipefail
mkdir -p pda-guide-output/screenshots
python tools/pda-guide/mock_api.py >pda-guide-output/mock-api.log 2>&1 &
server=$!
trap 'adb logcat -d > pda-guide-output/logcat.txt || true; kill "$server" 2>/dev/null || true' EXIT
curl --retry 8 --retry-connrefused --retry-delay 1 -fsS http://127.0.0.1:5080/health
apk=$(find src/StockCount.Pad/bin/Debug -name '*-Signed.apk' -print -quit)
test -n "$apk"
adb install "$apk"
python tools/pda-guide/capture.py
python - <<'PY'
from pathlib import Path
p=Path("docs/pda/PDA-operator-guide.md")
s=p.read_text()
for f in Path("pda-guide-output/screenshots").glob("*.png"):
    s=s.replace("截图："+f.name, "!["+f.stem+"](screenshots/"+f.name+")")
Path("pda-guide-output/PDA-operator-guide.md").write_text(s)
PY
