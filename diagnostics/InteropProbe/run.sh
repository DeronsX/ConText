#!/bin/sh
set -eu
cd "$(dirname "$0")"
mkdir -p bin
cc -Wall -shared -fPIC abi.c -o bin/abi.so
timeout 90 dotnet run -c Release -- "$PWD/bin/abi.so" "$@"
