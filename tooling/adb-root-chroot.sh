#!/system/bin/sh
# ADR-0057. Run in the foreground from an already-authorized root adb shell.
# args: installed package, seconds, Android user, trusted helper SHA-256.
# Never enables root or installs anything. Obtain the digest from a trusted build.
set -eu
pkg=${1:-io.github.maiji1990.dshmobile}
duration=${2:-120}
profile=${3:-0}
expected=${4:-}
case "$expected" in ''|*[!0-9a-f]*) echo 'Pass the trusted helper SHA-256 as argument 4.' >&2; exit 2;; esac
[ "${#expected}" -eq 64 ] || exit 2
case "$pkg" in io.github.maiji1990.dshmobile|io.github.maiji1990.dshmobile.*) ;; *) exit 2;; esac
case "$pkg" in *[!a-zA-Z0-9._]*|*..*|*.) exit 2;; esac
case "$duration" in ''|*[!0-9]*|0*|?????*) exit 2;; esac
case "$profile" in ''|*[!0-9]*|?????*) exit 2;; esac
[ "$duration" -le 1800 ] && [ "$(id -u)" = 0 ] || { echo 'Requires an already authorized adb root, 1-1800 seconds.' >&2; exit 1; }
base=$(pm path --user "$profile" "$pkg" | sed -n 's|^package:\(/data/app/.*/base.apk\)$|\1|p')
case "$base" in /data/app/*/"$pkg"-*/base.apk) ;; *) echo 'No matching installed APK.' >&2; exit 1;; esac
uid=$(pm list packages --user "$profile" -U "$pkg" | awk -v p="package:$pkg" '$1==p { sub(/^uid:/,"",$2); print $2 }')
case "$uid" in ''|*[!0-9]*) exit 1;; esac
[ "$(stat -c %u "/data/user/$profile/$pkg")" = "$uid" ] || exit 1
case "$(getprop ro.product.cpu.abi)" in arm64-v8a) abi=arm64;; x86_64) abi=x86_64;; *) exit 1;; esac
helper=${base%/*}/lib/$abi/libdshmobile_chroot.so
[ -x "$helper" ] && [ ! -L "$helper" ] && [ "$(stat -c %u "$helper")" = 1000 ] || exit 1
actual=$(sha256sum "$helper")
[ "${actual%% *}" = "$expected" ] || { echo 'Untrusted chroot helper. Check the build and ABI.' >&2; exit 1; }
[ -r /proc/net/unix ] || exit 1
echo "Pairing $pkg uid=$uid for $duration seconds. Stop with Ctrl+C."
trap 'exit 1' HUP INT TERM PIPE
end=$((SECONDS + duration))
while [ "$SECONDS" -lt "$end" ] && [ -x "$helper" ]; do
    # A socket name supplies only a numeric PID. The helper independently verifies
    # SO_PEERCRED, package ownership and the exact installed executable inode.
    for pid in $(awk -v key="@dshm.chroot.$uid." '$4=="00010000" && index($8,key)==1 {
        pid=substr($8,length(key)+1)
        if (pid ~ /^[1-9][0-9]*$/ && length(pid) <= 7) print pid
    }' /proc/net/unix); do
        # Ignore lookalike socket names before spawning a privileged process.
        # This filter is advisory. The helper must still recheck the connected peer.
        [ "/proc/$pid/exe" -ef "$helper" ] || continue
        "$helper" --attach "$uid" "$pkg" "$pid" </dev/null &
    done
    sleep 0.04
done
echo 'Pairing window closed.'
