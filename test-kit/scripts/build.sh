#!/usr/bin/env bash
# Runs inside the .NET SDK container. Copies the repo (mounted read-only at /src) to a scratch
# folder so no bin/obj folders land in your checkout, then publishes FinFold.dll into /out.
set -euo pipefail
rm -rf /tmp/src /tmp/out
mkdir -p /tmp/src
cd /src
tar --exclude=./test-kit --exclude=./.git --exclude='*/bin' --exclude='*/obj' -cf - . | tar -xf - -C /tmp/src
cd /tmp/src
dotnet publish src/FinFold -c Release -o /tmp/out --nologo -v quiet
rm -rf /out/*
cp /tmp/out/FinFold.dll /out/
cp /tmp/src/meta.json /out/
echo "Built FinFold.dll, version $(sed -n 's/.*"version": *"\([^"]*\)".*/\1/p' /out/meta.json)"
