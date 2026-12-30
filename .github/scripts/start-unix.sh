#!/bin/sh
# Starts the program as a file manager, a terminal and a script do, and looks which face it shows.
# usage: start-unix.sh <program> <model> [no-window]
set -eu
program=$(cd "$(dirname "$1")" && pwd)/$(basename "$1"); model=$(cd "$(dirname "$2")" && pwd)/$(basename "$2"); window=${3:-window}
os=$(uname -s); out=$(mktemp)
fail() { echo "FAIL: $*"; exit 1; }

"$program" "$model" > "$out" 2>&1 < /dev/null || { cat "$out"; fail "the model was not solved"; }
grep -q SOLVED "$out" || { cat "$out"; fail "the model was not solved"; }
"$program" < /dev/null 2>&1 | grep -q "Usage:" || fail "a script without arguments should get the help"
echo "scripts solve and get help"
"$program" --tui --smoke-check

face() { # what the running program shows
  if [ "$os" = Darwin ]; then pid=$(pgrep -f "^$program" | tail -1 || true); [ -n "$pid" ] || { echo nothing; return; }
    if lsof -p "$pid" 2>/dev/null | grep -q "libAvaloniaNative"; then echo "window app"; else echo "terminal app"; fi
  else pid=$(pgrep -f "^$program" | tail -1 || true); [ -n "$pid" ] || { echo nothing; return; }
    if grep -q libSkiaSharp "/proc/$pid/maps"; then echo "window app"; else echo "terminal app"; fi
  fi
}
look() { # what, expected
  n=0; seen=nothing
  while [ $n -lt 20 ]; do n=$((n+1)); sleep 1; seen=$(face); [ "$seen" = "$2" ] && [ $n -ge 5 ] && break; done
  echo "$1 -> $seen"
  pkill -f "^$program" || true; sleep 1
  [ "$seen" = "$2" ] || { cat -v "$out"; [ "$os" != Darwin ] || ps -axo pid,ppid,lstart,command | grep -iE "terminal|login|zsh|lse" | cut -c1-200; fail "$1 should open the $2, not the $seen"; }
}

if command -v python3 > /dev/null; then
  python3 - "$program" "$out" <<'PY' &
import os, pty, sys
os.environ["TERM"] = "xterm-256color"
pid, fd = pty.fork()
if pid == 0: os.execv(sys.argv[1], [sys.argv[1]])
text = b""
try:
    while part := os.read(fd, 65536): text += part
except OSError: pass
open(sys.argv[2], "wb").write(text[-3000:] + b"\nstatus %d\n" % os.waitpid(pid, 0)[1])
PY
  look "typed in a terminal" "terminal app"
fi
[ "$window" = window ] || { "$program" --gui --smoke-check || true; exit 0; }
"$program" --gui --smoke-check
if [ "$os" = Darwin ]; then
  open "$program"; look "opened in Finder" "window app"
  pkill -x Terminal || true
else
  Xvfb :77 -screen 0 1280x860x24 > /dev/null 2>&1 & x=$!
  sleep 2
  DISPLAY=:77 setsid "$program" > "$out" 2>&1 < /dev/null &
  look "opened in a file manager" "window app"
  kill $x
fi
