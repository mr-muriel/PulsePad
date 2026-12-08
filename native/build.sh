#!/bin/sh
# Сборка нативных частей DazzlePad (Windows x64) кросс-компилятором MinGW-w64.
# Готовые DLL уже лежат в Assets/ — пересобирать нужно, только если вы меняли код.
#   DazzleHook.dll — встраивается в Discord/игры и подмешивает звук в их микрофон (основной способ, как Soundpad)
#   DazzleApo.dll  — старый модуль микрофона Windows (оставлен только чтобы его можно было удалить/вернуть)
set -e
cd "$(dirname "$0")"
FLAGS="-O2 -std=c++17 -shared -Wall -Wextra -Werror -static -static-libgcc -static-libstdc++ -Wl,--kill-at -s"
x86_64-w64-mingw32-g++ $FLAGS -o ../Assets/DazzleHook.dll DazzleHook.cpp -lole32
x86_64-w64-mingw32-g++ $FLAGS -o ../Assets/DazzleApo.dll DazzleApo.cpp DazzleApo.def -lole32 -lshell32 -luuid
echo "OK: Assets/DazzleHook.dll, Assets/DazzleApo.dll"
