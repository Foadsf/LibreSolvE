#!/bin/sh
# Makes the two programs that LibreSolvE carries inside. They need MinGW-w64: apt install gcc-mingw-w64
set -e
cd "$(dirname "$0")"
flags="-std=gnu11 -O2 -Wall -Wextra -Wno-cast-function-type -static -s -mconsole -Wl,--no-insert-timestamp"
i686-w64-mingw32-gcc $flags -mpreferred-stack-boundary=4 -mstackrealign -fno-omit-frame-pointer lse-dll-host.c -o lse-dll-host-32.exe
x86_64-w64-mingw32-gcc $flags lse-dll-host.c -o lse-dll-host-64.exe
