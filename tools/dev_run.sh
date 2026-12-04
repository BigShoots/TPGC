#!/bin/bash
# Development loop: stop the daemon, deploy the tree, start it, show what
# happened. Run inside the TPGC MSYS2 runtime. Usage: dev_run.sh [wait-seconds]
here=$(cd "$(dirname "$0")/.." && pwd)
wait=${1:-12}
# Only the runtime's own tools: a missing command must fail, not fall through
# to a Windows program of the same name (sudo.exe, convert.exe, timeout.exe).
export PATH=/usr/local/bin:/usr/bin
pkill -9 -f PGeneratord.pl 2>/dev/null; pkill -9 -f tpgc-renderer 2>/dev/null; sleep 1
bash "$here/tools/dev_deploy.sh" | tail -1
: > /tmp/pg_stderr.log; : > /tmp/boot.out
cd / && (perl /usr/sbin/PGeneratord.pl > /tmp/boot.out 2>&1 &)
sleep "$wait"
echo "--- boot.out"; tail -15 /tmp/boot.out
echo "--- stderr"; tail -25 /tmp/pg_stderr.log
echo "--- procs"; ps -ef | grep -E "[P]Generatord|[t]pgc-renderer" | awk '{print $2, $6, $7, $8}'
for port in 80 8080; do printf -- "--- ping :%s " $port; curl -s -m 4 http://127.0.0.1:$port/api/ping | head -c 200; echo; done
