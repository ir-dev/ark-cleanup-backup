"""Where "Move to a drive" writes: a folder (a USB drive or a share macOS has connected), a cloud folder a sync app
keeps on this Mac (OneDrive, Dropbox, Google Drive, iCloud Drive), or an FTP server.

All look the same to the mover (`mover.py`): paths are "/"-separated and relative to the drive's top folder. Every
connection this module opens itself (FTP) goes only to an address on the home network (`movecore.is_home_address`),
unless the drive is one the person typed and accepted as a server beyond home (SPEC.md "Servers beyond home").
Folders are reached through macOS, which already connected them at the person's request; a cloud folder is uploaded
by its own sync app, never by ARK Cleanup.

Standard library only, Python 3.9.
"""
from __future__ import annotations

import ctypes
import ctypes.util
import errno
import fcntl
import ftplib
import hashlib
import os
import posixpath
import socket
import ssl
import stat
import subprocess
import sys
import time
from typing import Iterator, List, Optional, Tuple

from . import movecore as M

FTP_TIMEOUT = 20
F_NOCACHE = getattr(fcntl, "F_NOCACHE", 48)
# Never follow a link on the drive (SPEC.md "On the drive", Links): opening one fails with ELOOP instead.
O_NOFOLLOW = getattr(os, "O_NOFOLLOW", 0)


def _no_cache(fd: int) -> None:
    """Keep this file's data out of the Mac's memory cache, so a read-back really reads the drive."""
    try:
        if sys.platform == "darwin":
            fcntl.fcntl(fd, F_NOCACHE, 1)
        elif hasattr(os, "posix_fadvise"):
            os.posix_fadvise(fd, 0, 0, os.POSIX_FADV_DONTNEED)
    except OSError:
        pass


class MoveError(Exception):
    """A problem with plain words for the person (SPEC.md "Reasons")."""
    reason = "the drive would not accept it"

    def __init__(self, reason: Optional[str] = None):
        super().__init__(reason or self.reason)
        if reason:
            self.reason = reason


class DriveGone(MoveError):
    reason = "the drive stopped answering"


class DriveFull(MoveError):
    reason = "the drive is full"


class Refused(MoveError):
    reason = "the drive would not accept it"


class NoFolder(MoveError):
    def __init__(self, drive: str):
        super().__init__("That folder is not on %s any more." % (drive or "the drive"))


# SPEC.md "Wording", FTP folder: refused.
NOT_HERE = "This folder does not take new files. Open a folder inside it, or choose another."


class NotHome(MoveError):
    def __init__(self, address: str):
        super().__init__("ARK Cleanup only looks for drives on your home network. %s is not on it." % address)


class AskPlain(MoveError):
    """A server beyond home that does not encrypt: the person has to agree first (SPEC.md "Server does not encrypt")."""
    reason = "This server does not encrypt."


class AskCert(MoveError):
    """A server beyond home whose certificate could not be checked: the person has to agree, then it is pinned."""
    reason = "ARK Cleanup cannot confirm this server is who it says."

    def __init__(self, fingerprint: str):
        super().__init__()
        self.fingerprint = fingerprint


class CertChanged(MoveError):
    reason = "This server's certificate has changed."


class SignIn(MoveError):
    reason = "the user name or password was not accepted"


class NotTheDrive(MoveError):
    """Signing in again to the backup's drive found another drive at its address, or one with no marker (SPEC.md
    "Signing in again proves the drive"). The screen's title is "This is not {drive}"; this is the sentence under it."""

    def __init__(self, drive: str = ""):
        d = drive or "the drive"
        super().__init__("Another drive answers at its address. ARK Cleanup backs up only to the drive it was set up "
                         "with. If you replaced %s, choose the new one with Change." % d)


class HoldsBackup(MoveError):
    """A drive chosen for a move or for Bring everything back carries the backup drive's id but is at another place: a
    copy of its ARK Cleanup folder, or the same drive at another address (SPEC.md "The backup's id at another place").
    Nothing was written there. The screen's title is "{drive} holds your backup"; this is the sentence under it."""

    def __init__(self, backup: str = ""):
        super().__init__("It has the same ARK Cleanup folder as %s, the drive your backup uses. To use it here, choose "
                         "it for the backup with Change first." % (backup or "the drive"))


def check_home(host: str, port: int = 0) -> List[str]:
    """Resolve host and refuse unless every address it gives is on the home network. Returns the addresses."""
    h = (host or "").strip()
    if h.startswith("[") and h.endswith("]"):
        h = h[1:-1]
    if M.is_home_address(h):
        return [h.split("%", 1)[0]]
    try:
        infos = socket.getaddrinfo(h, port or None, type=socket.SOCK_STREAM)
    except (socket.gaierror, UnicodeError, ValueError):
        raise NotHome(host)
    addrs = sorted({i[4][0] for i in infos})
    if not addrs or not all(M.is_home_address(a) for a in addrs):
        raise NotHome(host)
    return addrs


def is_home(host: str, port: int = 0) -> bool:
    """True when every address of host is on the home network."""
    try:
        check_home(host, port)
        return True
    except NotHome:
        return False


def at_home(host: str, port: int = 0) -> Optional[bool]:
    """Where is a typed address? True: at home. False: beyond home. None: the name gives no address at all.
    Only looks the name up; sends nothing to the server (SPEC.md "Servers beyond home")."""
    try:
        check_home(host, port)
        return True
    except NotHome:
        pass
    h = (host or "").strip()
    if h.startswith("[") and h.endswith("]"):
        h = h[1:-1]
    if not h:
        return None
    try:
        return False if socket.getaddrinfo(h, port or None, type=socket.SOCK_STREAM) else None
    except (socket.gaierror, UnicodeError, ValueError):
        return None


def _parent(rel: str) -> str:
    return posixpath.dirname(rel)


# ---------------------------------------------------------------------------------------------- folder

class FolderWriter:
    def __init__(self, path: str, offset: int, truncate: bool):
        # O_NOFOLLOW: a part file planted as a link to one of the person's files must not truncate that file.
        flags = os.O_WRONLY | os.O_CREAT | O_NOFOLLOW
        self.fd = os.open(path, flags, 0o644)
        _no_cache(self.fd)
        if truncate:
            os.ftruncate(self.fd, offset)
        os.lseek(self.fd, offset, os.SEEK_SET)

    def write(self, data: bytes) -> None:
        view = memoryview(data)
        while view:
            n = os.write(self.fd, view)
            view = view[n:]

    def commit(self) -> bool:
        """Make sure the drive has every byte written so far. True: confirmed."""
        os.fsync(self.fd)
        return True

    def close(self) -> None:
        if self.fd is not None:
            os.close(self.fd)
            self.fd = None


class FolderDest:
    """A folder on a drive macOS already reaches: an external disk under /Volumes, or a mounted share."""
    kind = "folder"
    random_write = True

    def __init__(self, root: str, label: str = "", fs: Optional[str] = None):
        self.root = os.path.abspath(root)
        self.label = label or os.path.basename(self.root) or self.root
        self._fs = fs

    def _p(self, rel: str) -> str:
        """The full path of rel on the drive. A link anywhere below the drive's top folder is refused, never followed
        (SPEC.md "On the drive", Links): one that pointed back into this Mac would make the original its own "copy",
        and removing the original would then remove the only one. The top folder itself may be a link (~/Dropbox)."""
        parts = [p for p in rel.split("/") if p not in ("", ".", "..")]
        path = self.root
        for part in parts:
            path = os.path.join(path, part)
            try:
                if stat.S_ISLNK(os.lstat(path).st_mode):
                    raise Refused()
            except OSError:
                break                       # not there yet (nothing to follow), or the call that follows will say why
        return os.path.join(self.root, *parts)

    def is_original(self, rel: str, source: str) -> bool:
        """True when rel on the drive is the original file itself (the same file on the same disk): then there is no
        copy, and the original must stay. Checked just before every removal, whatever the earlier checks said."""
        try:
            a, b = os.stat(self._p(rel)), os.stat(source)
        except OSError:
            return False
        return (a.st_dev, a.st_ino) == (b.st_dev, b.st_ino)

    def _wrap(self, exc: OSError) -> MoveError:
        if exc.errno in (errno.ENOSPC, errno.EDQUOT):
            return DriveFull()
        if exc.errno in (errno.ENOENT, errno.ENOTDIR) and not os.path.isdir(self.root):
            return DriveGone()
        if exc.errno in (errno.EIO, errno.ENXIO, errno.ETIMEDOUT, errno.EHOSTDOWN, errno.EHOSTUNREACH, errno.ENOTCONN,
                         errno.ESTALE, errno.ENODEV, errno.ECONNRESET, errno.EPIPE):
            return DriveGone()
        if exc.errno == errno.EFBIG:
            return Refused(M.FAT32_REASON)
        return Refused()

    def connect(self) -> None:
        if not os.path.isdir(self.root):
            raise DriveGone()

    def close(self) -> None:
        pass

    def free(self) -> int:
        try:
            st = os.statvfs(self.root)
            return st.f_bavail * st.f_frsize
        except OSError:
            return -1

    def fs(self) -> Optional[str]:
        return self._fs

    def size(self, rel: str) -> int:
        """The size of rel, -1 when there is nothing of that name. DriveGone when the drive's own folder has gone
        (unplugged, unmounted): then nothing on it can be said to be missing."""
        try:
            st = os.stat(self._p(rel))
        except FileNotFoundError:
            if not os.path.isdir(self.root):
                raise DriveGone()
            return -1
        except OSError as e:
            raise self._wrap(e)
        return st.st_size

    def is_file(self, rel: str) -> bool:
        """Is rel a file (not a folder, not a link, not anything else)? Check my backup reads and renames only files."""
        try:
            return stat.S_ISREG(os.lstat(self._p(rel)).st_mode)
        except FileNotFoundError:
            if not os.path.isdir(self.root):
                raise DriveGone()
            return False
        except OSError as e:
            raise self._wrap(e)

    def makedirs(self, rel_dir: str) -> None:
        try:
            os.makedirs(self._p(rel_dir), exist_ok=True)
        except OSError as e:
            raise self._wrap(e)

    def open_writer(self, rel: str, offset: int, truncate: bool = True) -> FolderWriter:
        try:
            return FolderWriter(self._p(rel), offset, truncate)
        except OSError as e:
            raise self._wrap(e)

    def read(self, rel: str, offset: int = 0, chunk: int = M.CHUNK) -> Iterator[bytes]:
        try:
            with os.fdopen(os.open(self._p(rel), os.O_RDONLY | O_NOFOLLOW), "rb") as fh:
                _no_cache(fh.fileno())
                fh.seek(offset)
                while True:
                    b = fh.read(chunk)
                    if not b:
                        return
                    yield b
        except OSError as e:
            raise self._wrap(e)

    def rename(self, src: str, dst: str) -> None:
        try:
            os.rename(self._p(src), self._p(dst))
        except OSError as e:
            raise self._wrap(e)

    def delete(self, rel: str) -> None:
        try:
            os.remove(self._p(rel))
        except FileNotFoundError:
            pass
        except OSError as e:
            raise self._wrap(e)

    def set_mtime(self, rel: str, mtime_ms: int) -> None:
        try:
            ns = int(mtime_ms) * 1_000_000
            os.utime(self._p(rel), ns=(ns, ns))
        except OSError:
            pass

    def read_text(self, rel: str) -> Optional[str]:
        try:
            with os.fdopen(os.open(self._p(rel), os.O_RDONLY | O_NOFOLLOW), "r", encoding="utf-8") as fh:
                return fh.read()
        except FileNotFoundError:
            return None
        except (OSError, UnicodeDecodeError, Refused):
            return None                     # a link reads as nothing there; writing there is refused

    def write_text(self, rel: str, text: str) -> None:
        tmp = rel + M.PART_SUFFIX
        data = text.encode("utf-8")
        try:
            w = FolderWriter(self._p(tmp), 0, True)
            try:
                w.write(data)
                w.commit()
            finally:
                w.close()
            os.replace(self._p(tmp), self._p(rel))
        except OSError as e:
            raise self._wrap(e)

    def list_dirs(self, rel: str = "") -> List[str]:
        """Folders directly inside rel (Bring everything back lists the device folders this way)."""
        try:
            with os.scandir(self._p(rel)) as it:
                return sorted(e.name for e in it if e.is_dir(follow_symlinks=False) and not e.name.startswith("."))
        except (OSError, Refused):
            return []

    def describe(self) -> dict:
        return {"kind": "folder", "path": self.root, "label": self.label, "fs": self._fs}


# ---------------------------------------------------------------------------------------------- a cloud folder

_libc = None
if sys.platform == "darwin":
    try:
        _libc = ctypes.CDLL(ctypes.util.find_library("c"), use_errno=True)
        _libc.clonefile.argtypes = [ctypes.c_char_p, ctypes.c_char_p, ctypes.c_uint32]
        _libc.clonefile.restype = ctypes.c_int
    except (OSError, AttributeError, TypeError):
        _libc = None

_CLOUD_JS = """ObjC.import('Foundation');
function run(argv) {
  var out = [];
  for (var i = 1; i < argv.length; i++) {
    var url = $.NSURL.fileURLWithPath(argv[i]);
    if (argv[0] === 'evict') {
      out.push($.NSFileManager.defaultManager.evictUbiquitousItemAtURLError(url, Ref()) ? '1' : '0');
    } else {
      var v = Ref();
      var ok = url.getResourceValueForKeyError(v, 'NSURLUbiquitousItemIsUploadedKey', Ref());
      var u = ok ? ObjC.unwrap(v[0]) : undefined;
      out.push(u === true ? '1' : (u === false ? '0' : '?'));
    }
  }
  return out.join('\\n');
}"""


def _cloud_ask(verb: str, paths: List[str]) -> List[str]:
    """Ask macOS about files in a cloud folder (verb "uploaded") or ask it to keep them online-only ("evict").
    One answer per path: "1" yes, "0" no, "?" macOS does not say. Nothing here ever deletes a file: evicting removes
    only the local copy of a file the cloud already holds, and macOS refuses it for anything else."""
    if sys.platform != "darwin" or not paths:
        return ["?"] * len(paths)
    try:
        out = subprocess.run(["/usr/bin/osascript", "-l", "JavaScript", "-e", _CLOUD_JS, verb] + list(paths),
                             capture_output=True, text=True, timeout=30).stdout
    except (OSError, subprocess.SubprocessError):
        return ["?"] * len(paths)
    got = out.strip().split("\n") if out.strip() else []
    return (got + ["?"] * len(paths))[: len(paths)]


class CloudDest(FolderDest):
    """A cloud folder on this Mac: OneDrive, Dropbox, Google Drive or iCloud Drive. Its sync app does the uploading.

    A copy onto the same disk is an APFS clone, which takes no extra room; the mover still hashes the original and
    reads the clone back. The cloud's own free space is not known here (-1), and no speed test is written, since
    every file put in this folder is uploaded.
    """
    kind = "cloud"

    def __init__(self, root: str, label: str = "", provider: str = ""):
        super().__init__(root, label, None)
        self.provider = provider

    def free(self) -> int:
        return -1

    def clone_from(self, source: str, rel: str) -> bool:
        """Make rel an APFS clone of source. False when that is not possible (another disk, not APFS): copy instead."""
        if _libc is None:
            return False
        target = self._p(rel)
        try:
            os.remove(target)
        except FileNotFoundError:
            pass
        except OSError:
            return False
        try:
            return _libc.clonefile(os.fsencode(source), os.fsencode(target), 0) == 0
        except (OSError, ValueError, ctypes.ArgumentError):
            return False

    def local_path(self, rel: str) -> str:
        return self._p(rel)

    def describe(self) -> dict:
        return {"kind": "cloud", "path": self.root, "label": self.label, "provider": self.provider}


def cloud_uploaded(paths: List[str]) -> List[Optional[bool]]:
    return [True if a == "1" else (False if a == "0" else None) for a in _cloud_ask("uploaded", paths)]


def cloud_release(paths: List[str]) -> List[bool]:
    """Ask the sync app to keep these files online-only. True where macOS accepted."""
    return [a == "1" for a in _cloud_ask("evict", paths)]


# ---------------------------------------------------------------------------------------------- FTP

class _HomeFTPMixin:
    """ftplib with the home-network guard on every connection and the passive reply's address never used.

    beyond is set only for a drive the person typed and accepted as a server beyond home."""
    trust_server_pasv_ipv4_address = False   # data goes to the control connection's host (ftplib default, kept explicit)
    beyond = False

    def connect(self, host="", port=0, timeout=-999, source_address=None):  # noqa: D401 - ftplib signature
        if not self.beyond:
            check_home(host or self.host, port or self.port)
        return super().connect(host, port, timeout, source_address)

    def makepasv(self):
        try:   # EPSV first: it carries no address at all
            _host, port = ftplib.parse229(self.sendcmd("EPSV"), self.sock.getpeername())
            return self.sock.getpeername()[0], port
        except ftplib.error_perm:
            pass
        _host, port = ftplib.parse227(self.sendcmd("PASV"))
        return self.sock.getpeername()[0], port


class _PlainFTP(_HomeFTPMixin, ftplib.FTP):
    pass


class _TlsFTP(_HomeFTPMixin, ftplib.FTP_TLS):
    def ntransfercmd(self, cmd, rest=None):
        # Many servers (vsftpd, ProFTPD, FileZilla Server) refuse an encrypted data connection that does not reuse
        # the control connection's TLS session. ftplib does not, so wrap the data socket here.
        conn, size = ftplib.FTP.ntransfercmd(self, cmd, rest)
        if self._prot_p:
            try:
                conn = self.context.wrap_socket(conn, server_hostname=self.host, session=self.sock.session)
            except BaseException:
                conn.close()
                raise
        return conn, size

    def fingerprint(self) -> str:
        der = self.sock.getpeercert(binary_form=True) if isinstance(self.sock, ssl.SSLSocket) else None
        return hashlib.sha256(der).hexdigest() if der else ""


def _ftp_error(exc: Exception) -> MoveError:
    if isinstance(exc, MoveError):
        return exc
    text = str(exc)
    if text.startswith(("552", "452")) or (text.startswith("451") and any(w in text.lower() for w in ("writ", "space", "full"))):
        return DriveFull()
    if text.startswith("530"):
        return SignIn()
    if text.startswith(("553", "550", "501", "504")):
        return Refused()
    return DriveGone()


class FtpWriter:
    def __init__(self, dest: "FtpDest", rel: str, offset: int):
        self.dest = dest
        ftp = dest._ftp()
        try:
            ftp.voidcmd("TYPE I")
            self.conn = ftp.transfercmd("STOR " + dest._abs(rel), rest=offset if offset > 0 else None)
        except (OSError, EOFError, ftplib.Error) as e:
            raise _ftp_error(e)

    def write(self, data: bytes) -> None:
        try:
            self.conn.sendall(data)
        except OSError as e:
            if e.errno in (errno.ENOSPC,):
                raise DriveFull()
            raise DriveGone()

    def commit(self) -> bool:
        return False   # FTP cannot confirm a chunk; resuming asks the server for the size instead

    def close(self) -> None:
        if self.conn is None:
            return
        try:
            if isinstance(self.conn, ssl.SSLSocket):
                try:
                    self.conn.unwrap()
                except (OSError, ValueError):
                    pass
            self.conn.close()
            self.conn = None
            self.dest._ftp().voidresp()
        except (OSError, EOFError, ftplib.Error) as e:
            raise _ftp_error(e)


class FtpDest:
    """An FTP server: usually the router's own share of its USB drive, or a server the person typed.

    Passive mode only (no firewall prompt), binary, AUTH TLS whenever the server offers it, resume with REST.
    The server does not say how much room it has: free() is -1.

    beyond: the person typed this address and it is not on the home network (SPEC.md "Servers beyond home").
    Without it the server must be at home. pin: the certificate fingerprint the person accepted. plain_ok: the
    person agreed to use it without encryption. After connect(), trust says which case applied.
    """
    kind = "ftp"
    random_write = False
    is_home = staticmethod(is_home)     # tests stand in for the name lookup here

    def __init__(self, host: str, port: int = 21, user: str = "", password: str = "", base: str = "/",
                 label: str = "", tls: Optional[bool] = None, beyond: bool = False, pin: Optional[str] = None,
                 plain_ok: bool = False):
        self.host, self.port = host, int(port or 21)
        self.user, self.password = user or "anonymous", password or ""
        self.base = "/" + base.strip("/") if base and base.strip("/") else "/"
        self.label = label or host
        self.tls = tls          # None: try TLS, fall back to plain. After connect(): True/False.
        self.beyond, self.pin, self.plain_ok = bool(beyond), pin or None, bool(plain_ok)
        self.trust = ""
        self.fingerprint = ""
        self._away = False      # this connection leaves the home network
        self._conn: Optional[ftplib.FTP] = None
        self._feat: List[str] = []

    # -- connection
    def _open(self, tls: bool, verify: bool = False, before_login=None) -> ftplib.FTP:
        """Connect, encrypt when tls, and sign in. before_login(conn) runs once the TLS handshake is done and before
        the user name and password are sent: it may raise to stop there, with nothing about the sign-in sent."""
        if tls:
            ctx = ssl.create_default_context()
            if not verify:
                # Routers use self-made certificates nobody can check; TLS here still keeps the content private on
                # the Wi-Fi. Beyond home an unchecked certificate is used only when it is the one the person accepted.
                ctx.check_hostname = False
                ctx.verify_mode = ssl.CERT_NONE
            f = _TlsFTP(context=ctx, timeout=FTP_TIMEOUT)
        else:
            f = _PlainFTP(timeout=FTP_TIMEOUT)
        f.beyond = self._away
        try:
            f.connect(self.host, self.port)
            if tls:
                f.auth()
                if before_login is not None:
                    before_login(f)
            f.login(self.user, self.password)
            if tls:
                f.prot_p()
            f.set_pasv(True)
            return f
        except BaseException:
            try:
                f.close()
            except Exception:
                pass
            raise

    def _trust_before_login(self, cert_ok: bool):
        """The check _open runs between the TLS handshake and the sign-in: server_trust decides on the certificate
        first, so a server that is not trusted never receives the user name or password (SPEC.md "Servers beyond
        home")."""
        def check(conn: ftplib.FTP) -> None:
            self.fingerprint = conn.fingerprint()
            self.trust = M.server_trust(False, True, cert_ok, self.fingerprint, self.pin, self.plain_ok)
            if self.trust != "ok":
                raise AskCert(self.fingerprint) if self.trust == "ask_cert" else CertChanged()
        return check

    def _open_away(self) -> None:
        """Connect to a server beyond home, as far as server_trust allows (SPEC.md "Servers beyond home").
        The certificate is judged before the sign-in is sent (_trust_before_login), never after it."""
        conn, offers_tls = None, True
        if self.tls is not False:
            try:
                conn = self._open(True, verify=True, before_login=self._trust_before_login(True))
            except ssl.SSLCertVerificationError:
                conn = None
            except ftplib.error_perm as e:
                if str(e).startswith("530"):
                    raise SignIn()
                offers_tls = False
            except (ssl.SSLError, ftplib.error_reply, ftplib.error_temp):
                offers_tls = False
            if conn is None and offers_tls:
                # The certificate did not pass. Look at it without trusting it, and let server_trust decide before
                # anything else is sent: an unknown or changed certificate stops here, ahead of the sign-in.
                try:
                    conn = self._open(True, verify=False, before_login=self._trust_before_login(False))
                except ftplib.error_perm as e:
                    if str(e).startswith("530"):
                        raise SignIn()
                    raise
        else:
            offers_tls = False
        if conn is not None:
            self._conn, self.tls = conn, True
            return
        if self.tls is True:
            raise DriveGone()      # it was encrypted before: never fall back to plain by itself
        self.trust = M.server_trust(False, False, False, None, self.pin, self.plain_ok)
        if self.trust != "plain":
            raise AskPlain()
        self._conn, self.tls = self._open(False), False

    def connect(self) -> None:
        self.close()
        self._away = not self.is_home(self.host, self.port)
        if self._away and not self.beyond:
            raise NotHome(self.host)
        try:
            if self._away:
                self._open_away()
            elif self.tls is not False:
                try:
                    self._conn = self._open(True)
                    self.tls = True
                except ftplib.error_perm as e:
                    if str(e).startswith("530"):
                        raise SignIn()
                    if self.tls is True:
                        raise
                    self._conn = None
                except (ssl.SSLError, ftplib.error_reply, ftplib.error_temp):
                    if self.tls is True:
                        raise
                    self._conn = None
            if self._conn is None:
                self._conn = self._open(False)
                self.tls = False
            if not self._away:
                self.trust = M.server_trust(True, bool(self.tls), False)
            try:
                self._feat = [ln.strip().upper() for ln in self._conn.sendcmd("FEAT").splitlines()[1:-1]]
            except ftplib.Error:
                self._feat = []
            self._conn.voidcmd("TYPE I")
            try:
                self._home = M.ftp_folder(self._conn.pwd()) or "/"     # where the server put us after sign-in
            except ftplib.Error:
                self._home = "/"
        except MoveError:
            self.close()
            raise
        except (OSError, EOFError, ftplib.Error) as e:
            self.close()
            raise _ftp_error(e)

    def _ftp(self) -> ftplib.FTP:
        if self._conn is None:
            self.connect()
        return self._conn

    def close(self) -> None:
        if self._conn is not None:
            try:
                self._conn.quit()
            except Exception:
                try:
                    self._conn.close()
                except Exception:
                    pass
            self._conn = None

    def _abs(self, rel: str) -> str:
        return posixpath.join(self.base, rel) if rel else self.base

    def _cmd(self, cmd: str) -> str:
        try:
            return self._ftp().sendcmd(cmd)
        except (OSError, EOFError) as e:
            self.close()
            raise DriveGone() from e
        except ftplib.Error as e:
            raise _ftp_error(e)

    # -- the interface
    def free(self) -> int:
        return -1

    def fs(self) -> Optional[str]:
        return None

    def is_original(self, rel: str, source: str) -> bool:
        return False                        # a file on a server is never a file on this Mac

    def size(self, rel: str) -> int:
        try:
            r = self._ftp().sendcmd("SIZE " + self._abs(rel))
        except ftplib.error_perm:
            return -1
        except (OSError, EOFError) as e:
            self.close()
            raise DriveGone() from e
        except ftplib.Error as e:
            raise _ftp_error(e)
        try:
            return int(r.split()[1])
        except (IndexError, ValueError):
            return -1

    def is_file(self, rel: str) -> bool:
        """FTP's SIZE answers for files only (a folder gets a 550), so a size is a file."""
        return self.size(rel) >= 0

    def makedirs(self, rel_dir: str) -> None:
        path = ""
        for seg in [p for p in self.base.split("/") + rel_dir.split("/") if p]:
            path = path + "/" + seg
            try:
                self._ftp().sendcmd("MKD " + path)
            except ftplib.error_perm:
                pass   # it is there already (or refused: the next write says so)
            except (OSError, EOFError) as e:
                self.close()
                raise DriveGone() from e

    def open_writer(self, rel: str, offset: int, truncate: bool = True) -> FtpWriter:
        return FtpWriter(self, rel, offset)

    def read(self, rel: str, offset: int = 0, chunk: int = M.CHUNK) -> Iterator[bytes]:
        ftp = self._ftp()
        try:
            ftp.voidcmd("TYPE I")
            conn = ftp.transfercmd("RETR " + self._abs(rel), rest=offset if offset > 0 else None)
        except (OSError, EOFError, ftplib.Error) as e:
            raise _ftp_error(e)
        buf = bytearray()
        try:
            while True:
                b = conn.recv(1024 * 1024)
                if not b:
                    break
                buf += b
                while len(buf) >= chunk:
                    yield bytes(buf[:chunk])
                    del buf[:chunk]
            if buf:
                yield bytes(buf)
        except OSError as e:
            raise DriveGone() from e
        finally:
            try:
                if isinstance(conn, ssl.SSLSocket):
                    try:
                        conn.unwrap()
                    except (OSError, ValueError):
                        pass
                conn.close()
                ftp.voidresp()
            except (OSError, EOFError, ftplib.Error):
                self.close()

    def rename(self, src: str, dst: str) -> None:
        self._cmd("RNFR " + self._abs(src))
        self._cmd("RNTO " + self._abs(dst))

    def delete(self, rel: str) -> None:
        try:
            self._ftp().sendcmd("DELE " + self._abs(rel))
        except ftplib.error_perm:
            pass
        except (OSError, EOFError) as e:
            self.close()
            raise DriveGone() from e

    def set_mtime(self, rel: str, mtime_ms: int) -> None:
        stamp = time.strftime("%Y%m%d%H%M%S", time.gmtime(mtime_ms / 1000.0))
        for cmd in (("MFMT %s %s" if any(f.startswith("MFMT") for f in self._feat) else None),
                    ("MDTM %s %s" if any(f.startswith("MDTM") for f in self._feat) else None)):
            if not cmd:
                continue
            try:
                self._ftp().sendcmd(cmd % (stamp, self._abs(rel)))
                return
            except (ftplib.Error, OSError, EOFError):
                continue

    def read_text(self, rel: str) -> Optional[str]:
        if self.size(rel) < 0:
            return None
        try:
            return b"".join(self.read(rel)).decode("utf-8")
        except (MoveError, UnicodeDecodeError):
            return None

    def write_text(self, rel: str, text: str) -> None:
        tmp = rel + M.PART_SUFFIX
        w = self.open_writer(tmp, 0)
        try:
            w.write(text.encode("utf-8"))
        finally:
            w.close()
        try:
            self.rename(tmp, rel)
        except Refused:
            self.delete(rel)
            self.rename(tmp, rel)

    def list_dirs(self, rel: str = "") -> List[str]:
        """Folders directly inside rel (used to find a writable place on a router's FTP root)."""
        out: List[str] = []
        try:
            for name, facts in self._ftp().mlsd(self._abs(rel), facts=["type"]):
                if facts.get("type") == "dir":
                    out.append(name)
            return out
        except (ftplib.Error, OSError, EOFError):
            pass
        lines: List[str] = []
        try:
            self._ftp().retrlines("LIST " + self._abs(rel), lines.append)
        except (ftplib.Error, OSError, EOFError):
            return out
        for ln in lines:
            if ln.startswith("d"):
                name = ln.split(None, 8)[-1]
                if name not in (".", ".."):
                    out.append(name)
        return out

    # -- choosing the folder (SPEC.md "The person chooses the folder")
    def where(self) -> str:
        """The folder the server put the person in when they signed in (PWD), tidied; "/" when it did not say."""
        self._ftp()
        return getattr(self, "_home", "/")

    def is_folder(self, path: str) -> bool:
        try:
            self._ftp().cwd(path)
            return True
        except ftplib.error_perm:
            return False
        except (OSError, EOFError) as e:
            self.close()
            raise DriveGone() from e

    def folders(self, path: str) -> Tuple[List[str], bool]:
        """The folders a person may open in path, sorted by name ignoring case, and whether ARK Cleanup already has
        a folder there. Hidden ones and ARK Cleanup itself are left out. NoFolder when path is not a folder."""
        if not self.is_folder(path):
            raise NoFolder(self.label or self.host)
        names: List[str] = []
        try:
            for name, facts in self._ftp().mlsd("", facts=["type"]):    # the folder just entered
                if facts.get("type", "").lower() == "dir":
                    names.append(name)
        except (ftplib.Error, OSError, EOFError):
            names = []
            lines: List[str] = []
            try:
                self._ftp().retrlines("LIST", lines.append)
            except (OSError, EOFError) as e:
                self.close()
                raise DriveGone() from e
            except ftplib.Error:
                lines = []
            for ln in lines:
                if ln.startswith("d"):
                    parts = ln.split(None, 8)
                    if len(parts) == 9:
                        names.append(parts[8])
        here = any(n.casefold() == M.ROOT.casefold() for n in names)
        shown = sorted({n for n in names if M.ftp_folder(path, n)}, key=lambda n: (n.casefold(), n))
        return shown, here

    def describe(self) -> dict:
        out = {"kind": "ftp", "host": self.host, "port": self.port, "user": self.user, "base": self.base,
               "label": self.label, "tls": self.tls}
        if self.beyond:
            out.update({"beyond": True, "pin": self.pin, "plainOk": self.plain_ok})
        return out


def use_ftp_folder(dest: FtpDest, path: str) -> str:
    """SPEC.md "The person chooses the folder": Use this folder is tested before it is kept. ARK Cleanup's folder is
    made in it, or found there already. Refused (with the screen's words) when the folder takes no new folder: a
    router's FTP top often lists the drive's partitions and refuses files there. Nothing else is written."""
    probe = posixpath.join(path, M.ROOT)
    try:
        dest._ftp().sendcmd("MKD " + probe)
        return path
    except ftplib.error_perm:
        if dest.is_folder(probe):
            return path
        raise Refused(NOT_HERE)
    except (OSError, EOFError) as e:
        dest.close()
        raise DriveGone() from e


def make_ftp_folder(dest: FtpDest, cwd: str, name: str) -> str:
    """New folder: name must pass movecore.folder_name_ok. The folder is made in cwd (or is there already) and its
    path returned, for the screen to open."""
    name = str(name or "")
    path = M.ftp_folder(cwd, name) if M.folder_name_ok(name) else None
    if path is None:
        raise MoveError("Use a name without / or \\ that does not start with a dot.")
    try:
        dest._ftp().sendcmd("MKD " + path)
    except ftplib.error_perm:
        if not dest.is_folder(path):
            raise Refused(NOT_HERE)
    except (OSError, EOFError) as e:
        dest.close()
        raise DriveGone() from e
    return path

