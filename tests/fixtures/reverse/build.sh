#!/bin/sh
cd "$(dirname "$0")" || exit 1
flags="-O2 -s -shared -nostdlib -fno-ident -fno-builtin -Wl,--no-insert-timestamp -Wl,--dynamicbase"
for v in "1:" "2:-DWITH_CHECK"; do
  x86_64-w64-mingw32-gcc $flags -Wl,-e,entry ${v#*:} parser.c -o parser-v${v%%:*}-x64.dll -lkernel32 -luser32
  i686-w64-mingw32-gcc $flags -mno-sse -fno-omit-frame-pointer -Wl,-e,_entry@12 ${v#*:} parser.c -o parser-v${v%%:*}-x86.dll -lkernel32 -luser32
done
