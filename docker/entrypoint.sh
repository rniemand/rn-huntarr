#!/bin/sh
# OPS-01 / SEC-10: own /config as PUID:PGID, keep it private, then run the app as that user. Never as root.
set -e
umask 077 # new files 0600, directories 0700

if [ "$(id -u)" = "0" ]; then
    if [ "$PUID" = "0" ] || [ "$PGID" = "0" ]; then
        echo "PUID/PGID must not be 0: rn-huntarr does not run as root." >&2
        exit 1
    fi
    mkdir -p /config
    chown -R "$PUID:$PGID" /config
    chmod -R go-rwx /config
    exec setpriv --reuid="$PUID" --regid="$PGID" --clear-groups "$@"
fi

# Started with `user:`; /config must already be writable by this user.
if [ ! -w /config ]; then
    echo "/config is not writable by uid $(id -u); chown it on the host or use PUID/PGID instead of user:." >&2
    exit 1
fi
exec "$@"
