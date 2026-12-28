#!/bin/bash
# Runs Int8Check on an emulated x86-64 CPU without VNNI (#243), whatever CPU this machine has.
#
#   tools/int8-check/run-without-vnni.sh <modelDir>
#
# modelDir holds the two INT8 files (scripts/download-model.sh heron-int8, v4-int8). Hiding VNNI from
# .NET (DOTNET_EnableAVXVNNI=0 ...) is not enough: ONNX Runtime reads CPUID itself. So this boots the
# host's kernel in QEMU with a CPU model that lacks the instructions, and an initramfs made of the .NET
# runtime image, the program and the models. Nothing is installed and no disk or network is attached.
#
# Needs: podman or docker, qemu-system-x86_64, cpio, a readable kernel image. KVM is used if available.
#   CPU=...     QEMU CPU model (default EPYC-Milan-v1: AVX2 only). For AVX-512 without VNNI:
#               EPYC-Genoa-v1,avx512vnni=off (needs a host with AVX-512)
#   KERNEL=...  kernel image, if the running one is not readable
set -euo pipefail

models="$(realpath "${1:?usage: $0 <modelDir>}")"
here="$(cd "$(dirname "$0")" && pwd)"
cpu="${CPU:-EPYC-Milan-v1}"
image=mcr.microsoft.com/dotnet/runtime:10.0
engine="$(command -v podman || command -v docker)"

kernel="${KERNEL:-}"
for k in "/lib/modules/$(uname -r)/vmlinuz" "/boot/vmlinuz-$(uname -r)"; do
    [ -z "$kernel" ] && [ -r "$k" ] && kernel="$k"
done
[ -n "$kernel" ] || { echo "No readable kernel image; set KERNEL." >&2; exit 2; }

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
root="$work/root"
mkdir -p "$root"

container="$("$engine" create "$image")"
"$engine" export "$container" | tar -x -C "$root" --no-same-owner --exclude='dev/*'
"$engine" rm "$container" >/dev/null

dotnet publish "$here" -c Release -r linux-x64 --no-self-contained -o "$root/check"
mkdir "$root/models"
cp -L "$models/docling-layout-heron-int8.onnx" "$models/PP-DocLayoutV4-int8.onnx" "$root/models/"

cat > "$root/init" <<'EOF'
#!/bin/sh
mount -t proc proc /proc
mount -t sysfs sysfs /sys
mount -t devtmpfs dev /dev
export HOME=/tmp DOTNET_EnableDiagnostics=0 PATH=/usr/bin:/bin:/usr/sbin:/sbin
"$(command -v dotnet || echo /usr/share/dotnet/dotnet)" /check/Int8Check.dll /models --expect-no-vnni 2>&1
echo o > /proc/sysrq-trigger
sleep 60
EOF
chmod +x "$root/init"
(cd "$root" && find . | cpio -o -H newc -R 0:0 --quiet) > "$work/initrd"

accel=tcg
[ -r /dev/kvm ] && [ -w /dev/kvm ] && accel=kvm
echo "Booting with CPU $cpu ($accel)"
# The guest's exit code does not reach us, so the verdict is read from its console.
timeout 900 qemu-system-x86_64 -accel "$accel" -machine q35 -cpu "$cpu" -smp 4 -m 6G \
    -nographic -no-reboot -net none -kernel "$kernel" -initrd "$work/initrd" \
    -append "console=ttyS0 quiet panic=-1" < /dev/null | tee "$work/log" || true
grep -q "INT8CHECK PASSED" "$work/log"
