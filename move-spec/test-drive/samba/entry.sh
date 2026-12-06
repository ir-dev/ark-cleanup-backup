#!/bin/sh
# A router-like Samba: a guest share, a share with a user, and a 64 MB share that fills up ("small").
# SMB_MIN / SMB_MAX choose the dialects; the "old router" service sets both to NT1 (SMB1).
set -e
adduser -D -H -s /sbin/nologin ark 2>/dev/null || true
printf 'ark-test-1\nark-test-1\n' | smbpasswd -a -s ark >/dev/null
mkdir -p /shares/guest /shares/drive /shares/small
chown ark:ark /shares/guest /shares/drive /shares/small
chmod 0777 /shares/guest /shares/drive /shares/small
cat > /etc/samba/smb.conf <<CONF
[global]
  server role = standalone server
  workgroup = WORKGROUP
  server string = ARK test drive
  server min protocol = ${SMB_MIN:-SMB2_02}
  server max protocol = ${SMB_MAX:-SMB3}
  ntlm auth = ${SMB_NTLM:-ntlmv2-only}
  map to guest = Bad User
  disable netbios = yes
  smb ports = 445
  load printers = no
  printing = bsd
  printcap name = /dev/null
  disable spoolss = yes
  log level = 1
[guest]
  path = /shares/guest
  guest ok = yes
  read only = no
  force user = ark
[drive]
  path = /shares/drive
  valid users = ark
  read only = no
[small]
  path = /shares/small
  valid users = ark
  read only = no
CONF
exec smbd --foreground --no-process-group --debug-stdout
