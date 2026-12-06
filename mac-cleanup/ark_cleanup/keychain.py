"""FTP passwords in the macOS Keychain, through Security.framework (standard library ctypes, no `security` command:
that would put the password on a command line other programs can see).

Only for FTP drives: SMB shares are connected by macOS, which keeps their passwords itself. Every function returns
quietly (False / None) when the Keychain is not available, and the screen then asks for the password each time.
"""
from __future__ import annotations

import ctypes
import ctypes.util
import sys
from typing import Optional

_PROTOCOL_FTP = 0x66747020        # 'ftp '
_AUTH_DEFAULT = 0x64666C74        # 'dflt'
_NOT_FOUND = -25300

_sec = None
_cf = None
if sys.platform == "darwin":
    try:
        _sec = ctypes.cdll.LoadLibrary(ctypes.util.find_library("Security"))
        _cf = ctypes.cdll.LoadLibrary(ctypes.util.find_library("CoreFoundation"))
        _u32, _u16, _p = ctypes.c_uint32, ctypes.c_uint16, ctypes.c_void_p
        _sec.SecKeychainAddInternetPassword.argtypes = [_p, _u32, ctypes.c_char_p, _u32, ctypes.c_char_p, _u32,
                                                        ctypes.c_char_p, _u32, ctypes.c_char_p, _u16, _u32, _u32, _u32,
                                                        ctypes.c_char_p, ctypes.POINTER(_p)]
        _sec.SecKeychainFindInternetPassword.argtypes = [_p, _u32, ctypes.c_char_p, _u32, ctypes.c_char_p, _u32,
                                                         ctypes.c_char_p, _u32, ctypes.c_char_p, _u16, _u32, _u32,
                                                         ctypes.POINTER(_u32), ctypes.POINTER(_p), ctypes.POINTER(_p)]
        _sec.SecKeychainItemModifyAttributesAndData.argtypes = [_p, _p, _u32, ctypes.c_char_p]
        _sec.SecKeychainItemDelete.argtypes = [_p]
        _sec.SecKeychainItemFreeContent.argtypes = [_p, _p]
        _cf.CFRelease.argtypes = [_p]
        for fn in ("SecKeychainAddInternetPassword", "SecKeychainFindInternetPassword",
                   "SecKeychainItemModifyAttributesAndData", "SecKeychainItemDelete", "SecKeychainItemFreeContent"):
            getattr(_sec, fn).restype = ctypes.c_int32
    except (OSError, AttributeError, TypeError):
        _sec = None


def available() -> bool:
    return _sec is not None


def _find(host: str, user: str, port: int):
    h, a = host.encode(), user.encode()
    length = ctypes.c_uint32(0)
    data = ctypes.c_void_p()
    item = ctypes.c_void_p()
    st = _sec.SecKeychainFindInternetPassword(None, len(h), h, 0, None, len(a), a, 0, None, port & 0xFFFF,
                                              _PROTOCOL_FTP, _AUTH_DEFAULT, ctypes.byref(length), ctypes.byref(data),
                                              ctypes.byref(item))
    return st, length, data, item


def save(host: str, user: str, port: int, password: str) -> bool:
    if not available():
        return False
    try:
        st, _length, data, item = _find(host, user, port)
        pw = password.encode("utf-8")
        if st == 0:
            _sec.SecKeychainItemFreeContent(None, data)
            rc = _sec.SecKeychainItemModifyAttributesAndData(item, None, len(pw), pw)
            _cf.CFRelease(item)
            return rc == 0
        h, a = host.encode(), user.encode()
        rc = _sec.SecKeychainAddInternetPassword(None, len(h), h, 0, None, len(a), a, 0, None, port & 0xFFFF,
                                                 _PROTOCOL_FTP, _AUTH_DEFAULT, len(pw), pw, None)
        return rc == 0
    except (OSError, ctypes.ArgumentError):
        return False


def load(host: str, user: str, port: int) -> Optional[str]:
    if not available():
        return None
    try:
        st, length, data, item = _find(host, user, port)
        if st != 0:
            return None
        try:
            return ctypes.string_at(data, length.value).decode("utf-8", "replace")
        finally:
            _sec.SecKeychainItemFreeContent(None, data)
            _cf.CFRelease(item)
    except (OSError, ctypes.ArgumentError):
        return None


def delete(host: str, user: str, port: int) -> bool:
    if not available():
        return False
    try:
        st, _length, data, item = _find(host, user, port)
        if st != 0:
            return st == _NOT_FOUND
        _sec.SecKeychainItemFreeContent(None, data)
        rc = _sec.SecKeychainItemDelete(item)
        _cf.CFRelease(item)
        return rc == 0
    except (OSError, ctypes.ArgumentError):
        return False
