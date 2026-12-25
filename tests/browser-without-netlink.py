#!/usr/bin/env python3
"""Start the browser named in PACKBOAT_TEST_BROWSER without a view of the network interfaces.

Docker adds and removes interfaces for every container and network. Chromium watches them through a
netlink socket and fails all requests that wait for a connection with ERR_NETWORK_CHANGED, although
loopback never changes. It has no switch for this. Without netlink it stops watching and stays online.

A seccomp filter refuses netlink sockets for the browser and everything it starts. Linux only.
"""
import ctypes
import errno
import os
import platform
import struct
import sys

AF_NETLINK = 16
PR_SET_NO_NEW_PRIVS, PR_SET_SECCOMP, SECCOMP_MODE_FILTER = 38, 22, 2
LOAD, EQUAL, RETURN = 0x20, 0x15, 0x06  # 32-bit load, jump if equal, return
ALLOW, REFUSE = 0x7FFF0000, 0x00050000 | errno.EAFNOSUPPORT
# Audit architecture and the number of the socket call.
arch, socket_call = {'x86_64': (0xC000003E, 41), 'aarch64': (0xC00000B7, 198)}[platform.machine()]

# The offsets are those of seccomp_data: call number 0, architecture 4, first argument 16.
program = b''.join(struct.pack('HBBI', *step) for step in [
    (LOAD, 0, 0, 4), (EQUAL, 0, 5, arch),
    (LOAD, 0, 0, 0), (EQUAL, 0, 3, socket_call),
    (LOAD, 0, 0, 16), (EQUAL, 0, 1, AF_NETLINK),
    (RETURN, 0, 0, REFUSE), (RETURN, 0, 0, ALLOW)])


class Filter(ctypes.Structure):
    _fields_ = [('length', ctypes.c_ushort), ('steps', ctypes.c_char_p)]


libc = ctypes.CDLL(None, use_errno=True)
for call in [(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0),
             (PR_SET_SECCOMP, SECCOMP_MODE_FILTER, ctypes.byref(Filter(len(program) // 8, program)), 0, 0)]:
    if libc.prctl(*call):
        sys.exit('Could not refuse netlink sockets: ' + os.strerror(ctypes.get_errno()))
browser = os.environ['PACKBOAT_TEST_BROWSER']
os.execv(browser, [browser, *sys.argv[1:]])
