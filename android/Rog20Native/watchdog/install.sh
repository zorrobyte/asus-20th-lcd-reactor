#!/system/bin/sh
# Installs the Rog20 ADB watchdog on one screen (run by install-watchdog.ps1, as root over adb, after it pushed
# watchdog.sh and rog20.rc to /data/local/tmp and backed up /product/app/Gallery2 to the PC).
#
# /product is effectively full (the free blocks are ext4's reserve; a new directory fails with ENOSPC), so the
# unused stock AOSP gallery (com.android.gallery3d, 9.7 MB) is removed to make room for /product/etc/init.
# Writes only: /data/rog20/watchdog.sh, /product/etc/init/rog20.rc; removes /product/app/Gallery2. /product is
# left read-only. Takes effect after the next reboot.
# Undo: remount /product rw, rm -r /product/etc/init, put Gallery2 back from the PC backup, remount ro.
set -e
cp /data/local/tmp/watchdog.sh /data/rog20/watchdog.sh
chmod 755 /data/rog20/watchdog.sh
chcon u:object_r:system_file:s0 /data/rog20/watchdog.sh

blockdev --setrw /dev/block/dm-2 || true
mount -o remount,rw /product
trap 'mount -o remount,ro /product' EXIT
if [ ! -d /product/etc/init ]; then
    rm -rf /product/app/Gallery2
    mkdir /product/etc/init
fi
cp /data/local/tmp/rog20.rc /product/etc/init/rog20.rc
chmod 644 /product/etc/init/rog20.rc
chmod 755 /product/etc/init
chcon u:object_r:system_file:s0 /product/etc/init /product/etc/init/rog20.rc
sync
mount -o remount,ro /product
trap - EXIT
rm -f /data/local/tmp/watchdog.sh /data/local/tmp/rog20.rc /data/local/tmp/install.sh

echo "installed:"
ls -laZ /product/etc/init/ /data/rog20/watchdog.sh
mount | grep ' /product '
