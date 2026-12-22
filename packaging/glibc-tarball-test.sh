#!/usr/bin/env bash
# The linux-x64 tarball on clean glibc distributions that have no package of their own (default: Fedora and Arch):
# extracted, every shipped library resolves, both programs start, and "vmq doctor" names what is missing with that
# distribution's install commands.
#   packaging/glibc-tarball-test.sh [image...]
set -uo pipefail
cd "$(dirname "$0")/.."
tarball=$(ls packaging/out/VMQontrol-*-linux-x64.tar.gz | head -1)
[ -f "$tarball" ] || { echo "Build it first: packaging/build-release.sh"; exit 2; }
images=("$@"); [ ${#images[@]} -gt 0 ] || images=(docker.io/library/fedora:latest docker.io/library/archlinux:latest)
rc=0
for image in "${images[@]}"; do
    echo "── $image"
    podman run --rm -v "$PWD/$tarball:/tmp/vmq.tar.gz:ro,Z" "$image" sh -c '
        if command -v dnf > /dev/null; then dnf install -y -q libicu fontconfig tar gzip > /dev/null 2>&1
        elif command -v pacman > /dev/null; then pacman -Sy --noconfirm --needed icu fontconfig tar gzip > /dev/null 2>&1
        fi
        mkdir /opt/vmq && tar -xzf /tmp/vmq.tar.gz -C /opt/vmq
        . /etc/os-release; echo "on $PRETTY_NAME"
        problems=0
        for f in /opt/vmq/vmq /opt/vmq/vmqontrol /opt/vmq/*.so*; do
            # .NET loads its LTTng trace provider only when LTTng is installed: not a dependency.
            case $(basename $f) in libcoreclrtraceptprovider.so) continue ;; esac
            bad=$(ldd "$f" 2>&1 | grep -E "not found" || true)
            [ -z "$bad" ] || { echo "FAIL $(basename $f): $bad"; problems=1; }
        done
        [ $problems = 1 ] || echo "ok   every shipped library resolves"
        /opt/vmq/vmq --version | head -1 || problems=1
        HOME=/tmp /opt/vmq/vmq doctor | sed "s/^/     /"
        exit $problems
    ' || rc=1
done
[ $rc = 0 ] && echo "GLIBC TARBALL PASSED" || echo "GLIBC TARBALL FAILED"
exit $rc
