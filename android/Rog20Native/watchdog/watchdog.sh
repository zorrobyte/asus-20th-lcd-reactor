#!/system/bin/sh
# Rog20 ADB watchdog. Runs as root from /product/etc/init/rog20.rc after boot; lives at /data/rog20/watchdog.sh.
#
# On these screens adbd can wedge after a USB hiccup (it never reopens its FunctionFS endpoints) and only a
# reboot brings it back. Restarting adbd alone is not safe: the firmware's init rules tear down the whole USB
# gadget when adbd stops, including the HID function HomeUI holds open, which is the known kernel-panic path.
# So this does a clean reboot instead, and only when all of these hold:
#   - the screen app's heartbeat file exists (the PC engine was feeding it and hasn't said goodbye; the engine
#     deletes the file when it stops on purpose),
#   - the heartbeat is older than STALE seconds (data stopped),
#   - the USB device controller is "configured" (the PC is on and awake, not asleep or unplugged),
#   - the screen has been up for at least MIN_UPTIME seconds, and it hasn't rebooted for this already this boot.
# Every decision is logged to logcat under the tag Rog20wd.

HEARTBEAT=/data/user/0/com.zorrobyte.rog20screen/files/heartbeat
STALE=45
MIN_UPTIME=180

say() { /system/bin/log -t Rog20wd "$1"; }

# A heartbeat left over from the previous boot means nothing now.
rm -f "$HEARTBEAT"
say "started"

while true; do
    sleep 15
    [ -f "$HEARTBEAT" ] || continue
    now=$(date +%s)
    age=$(( now - $(stat -c %Y "$HEARTBEAT") ))
    [ "$age" -gt "$STALE" ] || continue
    state=$(cat /sys/class/udc/*/state 2>/dev/null)
    if [ "$state" != "configured" ]; then
        say "heartbeat ${age}s old but USB is '$state' (PC asleep or off); waiting"
        continue
    fi
    up=$(cut -d. -f1 /proc/uptime)
    if [ "$up" -lt "$MIN_UPTIME" ]; then
        say "heartbeat ${age}s old, but up only ${up}s; waiting"
        continue
    fi
    say "PC data stopped ${age}s ago while USB is configured: ADB is wedged; rebooting cleanly"
    # Keep the evidence: the logs are lost with the reboot otherwise. Newest 5 kept.
    mkdir -p /data/rog20/wedge-logs
    out=/data/rog20/wedge-logs/$(date +%Y%m%d-%H%M%S)
    logcat -d -b all -v time > "$out-logcat.txt" 2>&1
    dmesg > "$out-dmesg.txt" 2>&1
    { cat /sys/class/udc/*/state; ps -A -o PID,STAT,WCHAN,NAME | grep -e adbd -e rog20; ls -la /dev/usb-ffs/adb; } > "$out-state.txt" 2>&1
    ls -t /data/rog20/wedge-logs/*-logcat.txt | tail -n +6 | while read f; do rm -f "${f%-logcat.txt}"-*; done
    rm -f "$HEARTBEAT"
    sync
    setprop sys.powerctl reboot,rog20-adb-watchdog
    sleep 60
done
