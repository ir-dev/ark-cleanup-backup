# The test drive

A pretend router drive for testing "Move to a drive" ([../SPEC.md](../SPEC.md)) on this Mac, in Docker. Every service
is reached through [Toxiproxy](https://github.com/Shopify/toxiproxy), so a test can slow a connection down or cut
it halfway through a file.

```sh
./rig.sh up                 # build and start (first time: pulls alpine and toxiproxy, ~60 MB)
./rig.sh status
./rig.sh slow ftp 500       # 500 KB/s on the FTP control connection (data: ftp-data-0 ... ftp-data-9)
./rig.sh cut smb 5          # drop SMB connections, back after 5 s
./rig.sh clear              # undo every slowdown
./rig.sh down
```

| Service | From this Mac | From the Android emulator | Shares / folders | Sign-in |
|---|---|---|---|---|
| SMB 2/3 (Samba 4.19) | `127.0.0.1:1445` | `10.0.2.2:1445` | `guest` (guest, writable), `drive`, `small` (64 MB, fills up) | `ark` / `ark-test-1` |
| SMB1 only ("old router") | `127.0.0.1:1446` | `10.0.2.2:1446` | same | same |
| FTP, TLS offered (vsftpd, Debian) | `127.0.0.1:2121` | `10.0.2.2:2121` | home folder with `drive/` and `small/` (64 MB) | `ark` / `ark-test-1` |

- FTP data uses passive ports 30000–30009, each proxied one to one. The server announces `127.0.0.1` in its
  passive reply. Clients must ignore that address and use the control connection's host (SPEC.md), which is also
  what makes it work from the emulator.
- macOS can mount the shares: `mount_smbfs -N //guest@127.0.0.1:1445/guest <empty folder>`. Unmount with `umount`.
- Known gap: macOS `smbutil view` cannot list this container's shares ("Broken pipe"). Test share listing against
  a real router too.
- The FTP server is Debian's vsftpd behind an init process (`init: true`). Alpine's vsftpd 3.0.5 segfaulted
  (exit 139) after the first TLS session, and vsftpd as PID 1 exited after each session. Every service restarts
  by itself (`restart: unless-stopped`).
- Every port is published on `127.0.0.1` only (`compose.yaml`), so nothing else on the network can reach the rig: not
  its guest share, not the test password, not Toxiproxy's API, which has no sign-in. Keep it that way; a real phone
  or another computer tests against a real router instead.
- These are test passwords for a container that only listens on this Mac. They are not secrets.
