#!/bin/sh
# Baut mlr-ftx für Linux (Tests) und Windows (Installer)
set -e
cd "$(dirname "$0")"
SRC="mlr-ftx.c ft8/*.c common/monitor.c fft/*.c"
gcc -O3 -I. -DHAVE_STPCPY -o mlr-ftx $SRC -lm
x86_64-w64-mingw32-gcc -O3 -I. -static -o mlr-ftx.exe $SRC -lm
