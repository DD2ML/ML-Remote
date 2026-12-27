#!/bin/sh
# Baut mlr-ft710 für Linux (Tests) und Windows (Installer)
set -e
cd "$(dirname "$0")"
gcc -O2 -Wall -Wextra -o mlr-ft710 mlr-ft710.c -ldl -lpthread
x86_64-w64-mingw32-gcc -O2 -Wall -Wextra -Wno-cast-function-type -static -s -o mlr-ft710.exe mlr-ft710.c
