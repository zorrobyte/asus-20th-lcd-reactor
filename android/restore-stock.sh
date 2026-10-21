#!/system/bin/sh
# Puts a modded AIO screen back to stock (run by restore-stock.ps1 as root over adb):
# writes the original /product image (pushed to /data/local/tmp/product.img) back to the product partition,
# verifies it by reading the partition back, removes the screen app's files from /data and Android's package
# cache, then reboots. Usage: sh restore-stock.sh <sha256 of the original image>
set -e
want="$1"
img=/data/local/tmp/product.img
dev=/dev/block/mapper/product

[ -n "$want" ] || { echo "usage: restore-stock.sh <sha256>"; exit 1; }
got=$(sha256sum "$img" | cut -d' ' -f1)
[ "$got" = "$want" ] || { echo "pushed image hash $got does not match $want; nothing written"; exit 1; }
[ "$(stat -c %s "$img")" = "$(blockdev --getsize64 $dev)" ] || { echo "image and partition sizes differ; nothing written"; exit 1; }

blockdev --setrw $dev
dd if="$img" of=$dev bs=4194304 conv=fsync 2>&1 | tail -1
sync
echo 3 > /proc/sys/vm/drop_caches
back=$(sha256sum $dev | cut -d' ' -f1)
[ "$back" = "$want" ] || { echo "VERIFY FAILED: partition reads back as $back; not rebooting"; exit 2; }
echo "product partition verified: $back"

rm -rf /data/system/package_cache/* /data/rog20 "$img"
sync
echo "cleaned up; rebooting"
reboot
