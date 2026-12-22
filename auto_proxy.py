"""Read a local proxy without changing Windows, Clash or the browser."""
import os
import re
import socket
import struct
import winreg
from urllib.parse import urlsplit

from google_ipv6_proxy import upstream_connect


def endpoint(value):
    raw = value.strip()
    if '=' in raw:
        parts = {}
        for field in raw.split(';'):
            key, sep, dest = field.strip().partition('=')
            if sep and dest.strip():
                parts[key.strip().lower()] = dest.strip()
        raw = parts.get('https') or parts.get('http') or ''
        if not raw and parts.get('socks'):
            raw = parts['socks']
            if '://' not in raw:
                raw = 'socks5://' + raw
    try:
        url = urlsplit(raw if '://' in raw else 'http://' + raw)
        port = url.port
        host = url.hostname
    except ValueError:
        raise OSError('Unsupported local proxy format') from None
    if (host not in ('127.0.0.1', 'localhost') or not port or url.username is not None
            or url.path not in ('', '/') or url.query or url.fragment):
        raise OSError('Unsupported local proxy address')
    if url.scheme in ('socks', 'socks5', 'socks5h'):
        return 'SOCKS5', port
    if url.scheme == 'http':
        return 'HTTP', port
    raise OSError('Unsupported local proxy protocol')


def configured():
    path = r'Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, path) as key:
        def get(name):
            try:
                return winreg.QueryValueEx(key, name)[0]
            except FileNotFoundError:
                return None
        if get('ProxyEnable'):
            return endpoint(get('ProxyServer') or '')
    for name in ('HTTPS_PROXY', 'ALL_PROXY', 'HTTP_PROXY'):
        value = os.environ.get(name)
        if value:
            return endpoint(value)
    return None


def receive(sock, count):
    result = bytearray()
    while len(result) < count:
        data = sock.recv(count - len(result))
        if not data:
            raise OSError('SOCKS5 proxy closed negotiation')
        result.extend(data)
    return bytes(result)


def socks_connect(port, ip, target):
    sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    try:
        sock.settimeout(12)
        sock.connect(('127.0.0.1', port))
        sock.sendall(b'\x05\x01\x00')
        if receive(sock, 2) != b'\x05\x00':
            raise OSError('SOCKS5 requires a local no-auth proxy')
        sock.sendall(b'\x05\x01\x00\x01' + socket.inet_aton(ip) + struct.pack('!H', target))
        reply = receive(sock, 4)
        if reply[:3] != b'\x05\x00\x00':
            raise OSError('SOCKS5 proxy refused connection')
        size = {1: 4, 4: 16}.get(reply[3])
        if reply[3] == 3:
            size = receive(sock, 1)[0]
        if not size:
            raise OSError('Invalid SOCKS5 response')
        receive(sock, size + 2)
        sock.settimeout(None)
        return sock
    except Exception:
        sock.close()
        raise


class LocalProxy:
    def __init__(self, source, owner_fn):
        self.source = source
        self.kind, self.port = source
        self.owner_fn = owner_fn
        self.owner = self.check()

    def check(self):
        if configured() != self.source:
            raise OSError('Local proxy settings changed')
        try:
            return self.owner_fn(self.port, self.port)
        except OSError as exc:
            raise OSError('Local proxy is not listening') from exc

    def validate(self):
        if self.check() != self.owner:
            raise OSError('Local proxy process changed')

    def __call__(self, ip, target):
        self.validate()
        connect = socks_connect if self.kind == 'SOCKS5' else upstream_connect
        sock = connect(self.port, ip, target)
        try:
            self.validate()
            return sock
        except Exception:
            sock.close()
            raise

