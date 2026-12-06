#!/bin/sh
# A router-like FTP server: user ark / ark-test-1, TLS offered but not forced (AUTH TLS), passive ports 30000-30009,
# home folder with "drive" and a 64 MB "small" folder that fills up.
set -e
id ark >/dev/null 2>&1 || useradd -m -d /home/ark -s /bin/sh ark
echo 'ark:ark-test-1' | chpasswd
mkdir -p /home/ark/drive /home/ark/small
chown ark:ark /home/ark /home/ark/drive /home/ark/small
chmod 0777 /home/ark/small
[ -f /etc/vsftpd/cert.pem ] || openssl req -x509 -nodes -newkey rsa:2048 -days 3650 -subj "/CN=ark-test-drive" \
  -keyout /etc/vsftpd/key.pem -out /etc/vsftpd/cert.pem 2>/dev/null
cat > /etc/vsftpd/vsftpd.conf <<CONF
listen=YES
listen_ipv6=NO
anonymous_enable=NO
local_enable=YES
write_enable=YES
local_umask=022
chroot_local_user=YES
allow_writeable_chroot=YES
pasv_enable=YES
pasv_min_port=30000
pasv_max_port=30009
pasv_address=127.0.0.1
seccomp_sandbox=NO
secure_chroot_dir=/var/run/vsftpd/empty
isolate=NO
isolate_network=NO
ssl_enable=YES
rsa_cert_file=/etc/vsftpd/cert.pem
rsa_private_key_file=/etc/vsftpd/key.pem
force_local_logins_ssl=NO
force_local_data_ssl=NO
require_ssl_reuse=NO
ssl_ciphers=HIGH
xferlog_enable=NO
CONF
exec vsftpd /etc/vsftpd/vsftpd.conf
