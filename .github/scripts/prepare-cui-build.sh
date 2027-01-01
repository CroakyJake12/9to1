#!/usr/bin/env bash
# Stage only the compiler and accessibility generator sources, never all donors.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
for dependency in XamlX Avalonia.DBus; do
    path="framework/CUI/vendor/Avalonia/external/$dependency"
    expected="$(git rev-parse "HEAD:$path")"
    test "$(git ls-tree HEAD -- "$path" | cut -d' ' -f1)" = 160000
    git submodule update --init --depth 1 -- "$path"
    test "$(git -C "$path" rev-parse HEAD)" = "$expected"
done
