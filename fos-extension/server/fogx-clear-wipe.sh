#!/bin/sh
# fogx-clear-wipe: safeguard against single-use FOG host arguments left in
# place after their task.
#
#   fogx_wipe=1          set by FogBackup ("Restore another PC") for a single
#                        restore: if it stayed, the next restore of this PC
#                        would erase its disk again;
#   sbmokpw=…            single-use password of a Secure Boot enrollment
#                        (FogBackup "Trust FOG"): useless once the task is over;
#   fogx_data=…          data partitions added to ONE backup (FogBackup, data
#                        partition check box): if it stayed, a capture started
#                        from the FOG web interface would include them;
#   fogx_restore_data=1  restore of the data partitions of an image for ONE
#                        restore: if it stayed, the next one would overwrite D:.
#
# Run every minute by fogx-clear-wipe.timer (cron before 2026-12-12), as root:
# removes these arguments from every host that has no task in progress
# (states 1 Queued, 2 Checked In, 3 In-Progress). Log: /var/log/fogx-clear-wipe.log

set -eu
LOG=/var/log/fogx-clear-wipe.log
NOTASK="NOT EXISTS (SELECT 1 FROM tasks t WHERE t.taskHostID = h.hostID AND t.taskStateID IN (1,2,3))"

# $1 = key; the argument "key=value" (any value, without spaces) is removed
clear_arg() {
    like="% $1=%"
    names=$(mysql -N fog -e "SELECT GROUP_CONCAT(h.hostName SEPARATOR ', ') FROM hosts h
        WHERE CONCAT(' ', h.hostKernelArgs, ' ') LIKE '$like' AND $NOTASK")
    if [ -n "$names" ] && [ "$names" != "NULL" ]; then
        mysql fog -e "UPDATE hosts h
          SET h.hostKernelArgs = TRIM(REGEXP_REPLACE(CONCAT(' ', h.hostKernelArgs, ' '), ' $1=[^ ]* ', ' '))
          WHERE CONCAT(' ', h.hostKernelArgs, ' ') LIKE '$like' AND $NOTASK"
        echo "$(date '+%F %T') $1 removed (no task in progress): $names" >>"$LOG"
    fi
}

clear_arg fogx_wipe
clear_arg sbmokpw
clear_arg fogx_data
clear_arg fogx_restore_data
