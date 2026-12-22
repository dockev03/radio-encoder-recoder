#!/usr/bin/env bash
# Construit le paquet Debian (amd64, runtime .NET embarqué) dans dist/.
# Usage : packaging/build-deb.sh [version]
set -euo pipefail
umask 022

version="${1:-0.0.0~dev}"
root="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
chmod 755 "$work"

cd "$root/RadioEncoder"    # pour appliquer global.json
for project in Service Web Setup; do
    dotnet publish "src/RadioEncoder.$project" -c Release -r linux-x64 --self-contained \
        -p:NuGetLockFilePath=obj/publish.lock.json -p:DebugType=none \
        -o "$work/usr/lib/radio-encoder"
done

for unit in radio-encoder radio-encoder-web; do
    install -Dm644 "$root/packaging/systemd/$unit.service" "$work/usr/lib/systemd/user/$unit.service"
done
install -d "$work/DEBIAN" "$work/usr/bin" "$root/dist"
ln -s ../lib/radio-encoder/RadioEncoder.Setup "$work/usr/bin/radio-encoder-setup"
install -m755 "$root/packaging/debian/prerm" "$work/DEBIAN/prerm"
sed "s/@VERSION@/$version/" "$root/packaging/debian/control" > "$work/DEBIAN/control"

dpkg-deb --root-owner-group --build "$work" "$root/dist/radio-encoder_${version}_amd64.deb"
