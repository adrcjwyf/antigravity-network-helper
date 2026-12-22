"""One-shot guard for a Windows system proxy managed by the current Clash core."""
import ctypes
from ctypes import wintypes
from contextlib import contextmanager
import hashlib
import http.client
import json
import msvcrt
import os
from pathlib import Path
import re
import shutil
import ssl
import time
import winreg

from ipv4_proxy import Resolver, check_exit, public_ipv4
from ipv4_worker import ROOT, NETWORK_ERRORS, controller, listener_owner, reserve_slot, save_json


RUNTIME = ROOT / '.runtime'
DATA = RUNTIME / 'route-guard'
PENDING = DATA / 'failure.json'
MIN_GAP, MAX_GAP = 60, 8 * 60
MAX_CANDIDATES = 3
TRIAL_TTL, TRIAL_LIMIT = 3600, 64


class Ineligible(OSError):
    """The current settings no longer authorize a shared route change."""


def wininet_port():
    # WinHTTP exposes the effective WinINET manual/PAC settings of this user.
    class IEProxy(ctypes.Structure):
        _fields_ = [('autodetect', wintypes.BOOL), ('pac', ctypes.c_void_p),
                    ('proxy', ctypes.c_void_p), ('bypass', ctypes.c_void_p)]

    info = IEProxy()
    get = ctypes.WinDLL('winhttp', use_last_error=True).WinHttpGetIEProxyConfigForCurrentUser
    get.argtypes = [ctypes.POINTER(IEProxy)]
    if not get(ctypes.byref(info)):
        raise ctypes.WinError(ctypes.get_last_error())
    free = ctypes.WinDLL('kernel32').GlobalFree
    free.argtypes = [ctypes.c_void_p]
    free.restype = ctypes.c_void_p
    try:
        if info.autodetect or info.pac or not info.proxy:
            raise Ineligible('Not a manual system proxy.')
        proxy = ctypes.wstring_at(info.proxy)
    finally:
        for pointer in (info.pac, info.proxy, info.bypass):
            if pointer:
                free(pointer)
    key = r'Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, key) as settings:
        if winreg.QueryValueEx(settings, 'ProxyEnable')[0] != 1:
            raise Ineligible('System proxy disabled.')
    match = re.fullmatch(r'(?:http://)?127\.0\.0\.1:([0-9]{1,5})/?', proxy, re.I)
    if not match or not 0 < int(match[1]) <= 65535:
        raise Ineligible('Different system proxy.')
    return int(match[1])


def core_owner(slot_port, mixed):
    pid = listener_owner(slot_port, mixed)
    # Toolhelp exposes the kernel's process name even when the service runs as
    # SYSTEM and the desktop user cannot open a query handle to that process.
    class ProcessEntry(ctypes.Structure):
        _fields_ = [('size', wintypes.DWORD), ('usage', wintypes.DWORD),
                    ('pid', wintypes.DWORD), ('heap', ctypes.c_size_t),
                    ('module', wintypes.DWORD), ('threads', wintypes.DWORD),
                    ('parent', wintypes.DWORD), ('priority', wintypes.LONG),
                    ('flags', wintypes.DWORD), ('exe', wintypes.WCHAR * 260)]

    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.CreateToolhelp32Snapshot.argtypes = [wintypes.DWORD, wintypes.DWORD]
    kernel.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
    entry_args = [wintypes.HANDLE, ctypes.POINTER(ProcessEntry)]
    kernel.Process32FirstW.argtypes = kernel.Process32NextW.argtypes = entry_args
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    handle = kernel.CreateToolhelp32Snapshot(2, 0)  # TH32CS_SNAPPROCESS
    if handle == wintypes.HANDLE(-1).value:
        raise Ineligible('Cannot identify the listener owner.')
    try:
        entry = ProcessEntry()
        entry.size = ctypes.sizeof(entry)
        found = kernel.Process32FirstW(handle, ctypes.byref(entry))
        while found:
            if entry.pid == pid:
                if entry.exe.lower() in ('verge-mihomo.exe', 'verge-mihomo-alpha.exe'):
                    return pid
                break
            found = kernel.Process32NextW(handle, ctypes.byref(entry))
        raise Ineligible('Listener owner is not Clash.')
    finally:
        kernel.CloseHandle(handle)


def current_mixed(call):
    mixed = wininet_port()
    cfg = call('--guard-config')
    if (cfg['mode'] != 'rule' or cfg['ipv6'] is not False or cfg['tun'] is not False
            or mixed != cfg['mixedPort']):
        raise Ineligible('Clash or system proxy mode changed.')
    return mixed, core_owner(17871, mixed)


def ordinary_healthy(mixed):
    for host, path, status in [('www.google.com', '/generate_204', 204),
                               ('1.1.1.1', '/cdn-cgi/trace', 200)]:
        # No lookup of host on Windows: HTTPSConnection opens TCP to 127.0.0.1
        # and authenticates the CONNECT destination (including its TLS certificate).
        conn = http.client.HTTPSConnection('127.0.0.1', mixed, timeout=6,
                                           context=ssl.create_default_context())
        conn.set_tunnel(host, 443)
        try:
            conn.request('GET', path, headers={'Host': host, 'Connection': 'close'})
            with conn.getresponse() as response:
                if response.status != status:
                    continue
                if status == 204:
                    return True
                body = response.read(8193)
                if len(body) <= 8192:
                    match = re.search(rb'(?m)^ip=([^\r\n]+)\r?$', body)
                    if match and public_ipv4(match[1].decode('ascii')):
                        return True
        except (OSError, ValueError, http.client.HTTPException):
            pass
        finally:
            conn.close()
    return False


def worker_fingerprint():
    # Ignore routine health timestamps but detect opening, closing and repinning.
    values = []
    for folder in sorted(RUNTIME.glob('launch-*')):
        ready = folder / 'ready.json'
        try:
            record = json.loads(ready.read_bytes())
        except FileNotFoundError:
            record = {}
        values.append((folder.name, record.get('worker_pid'), record.get('slot'),
                       record.get('node'), record.get('state')))
    return hashlib.sha256(json.dumps(values, ensure_ascii=False).encode()).hexdigest()


def snapshot(call, slot):
    mixed, owner = current_mixed(call)
    route = call('--routes', slot)
    chain = route.get('chain')
    if (route.get('mode') != 'rule' or route.get('root') != 'DNS-OUT'
            or chain not in (['DNS-OUT'], ['DNS-OUT', '常用线路'])
            or route['port'] != 17870 + int(slot) or route['mixedPort'] != mixed
            or core_owner(route['port'], mixed) != owner):
        raise Ineligible('Shared route or listener changed.')
    if not re.match(r'^(us|jp)[-.]', route['node'], re.I):
        raise Ineligible('User selected a nonresidential browser route.')
    policy = ROOT / 'ipv4-policy.json'
    expected = public_ipv4(json.loads(policy.read_bytes())['expected_ipv4'])
    identity = {'mixed': mixed, 'owner': owner, 'expected': expected, 'node': route['node'],
                'selector': chain[-1], 'policy_stamp': policy.stat().st_mtime_ns,
                'workers': worker_fingerprint()}
    return identity, route


def clear_failure():
    PENDING.unlink(missing_ok=True)


def log_event(event):
    path = DATA / 'route-guard.log'
    if path.exists() and path.stat().st_size >= 32768:
        os.replace(path, path.with_suffix('.previous.log'))
    with path.open('a', encoding='utf-8') as output:
        output.write(time.strftime('%Y-%m-%d %H:%M:%S ') + event + '\n')


def second_failure(identity, now):
    try:
        previous = json.loads(PENDING.read_bytes())
        elapsed = now - previous['time']
        if previous.get('route') == identity and 0 <= elapsed <= MAX_GAP:
            if elapsed < MIN_GAP:
                return False
            previous['time'] = now
            save_json(PENDING, previous)
            return True
    except (FileNotFoundError, ValueError, KeyError, TypeError):
        pass
    save_json(PENDING, {'route': identity, 'time': now})
    log_event('Both HTTPS targets failed; awaiting an independent second sweep.')
    return False


def matching(call, slot, baseline, pin=None):
    identity, route = snapshot(call, slot)
    if identity != baseline or (pin is not None and route['pinned'] != pin):
        raise Ineligible('Shared selection, policy, listener or app sessions changed.')
    return route


def verify_candidate(port, expected):
    resolver = Resolver(port)
    check_exit(resolver, expected)
    resolver.addresses('daily-cloudcode-pa.googleapis.com', 443)


def recover(call, slot, before):
    old = before['node']
    matching(call, slot, before)
    candidates = call('--healthy-shared', slot)['candidates']
    previous = json.loads(PENDING.read_bytes())
    if previous.get('route') != before:
        raise Ineligible('Failure history no longer matches the shared route.')
    now = time.time()
    history = {name: timestamp for name, timestamp in previous.get('tried', {}).items()
               if isinstance(timestamp, (int, float)) and 0 <= now - timestamp <= TRIAL_TTL}
    # Stable sort keeps the controller's ranking for fresh candidates; repeated
    # fast nodes with a different exit cannot prevent trying the rest later.
    choices = [n for n in dict.fromkeys(candidates) if n != old]
    trials = sorted(choices, key=lambda n: (n in history, history.get(n, 0)))[:MAX_CANDIDATES]
    for candidate in trials:
        matching(call, slot, before)
        call('--pin', slot, candidate)
        route = matching(call, slot, before, candidate)
        try:
            verify_candidate(route['port'], before['expected'])
        except NETWORK_ERRORS:
            history[candidate] = time.time()
            previous['tried'] = dict(sorted(history.items(), key=lambda item: item[1])[-TRIAL_LIMIT:])
            save_json(PENDING, previous)
            continue
        matching(call, slot, before, candidate)
        if ordinary_healthy(before['mixed']):
            clear_failure()
            return 'healthy'
        matching(call, slot, before, candidate)
        result = call('--repair-system', slot, old, candidate, before['selector'])
        if result['changed']:
            log_event('Switched shared route after both exit services verified the approved IPv4.')
        clear_failure()
        return 'recovered' if result['changed'] else 'unchanged'
    log_event('No tested candidate verified the approved IPv4 and Google TLS.')
    return 'pending'


def sweep(call):
    mixed, owner = current_mixed(call)
    if ordinary_healthy(mixed):
        clear_failure()
        return 'healthy'
    # Scope both failed measurements to one selection. A leaf change while the
    # first pair was running cannot count as a failure on the replacement.
    identity, _ = snapshot(call, '1')
    if (identity['mixed'], identity['owner']) != (mixed, owner):
        raise Ineligible('Clash changed during health check.')
    if ordinary_healthy(mixed):
        clear_failure()
        return 'healthy'
    matching(call, '1', identity)
    if not second_failure(identity, time.time()):
        return 'pending'
    with reserve_slot() as slot:
        try:
            return recover(call, slot, identity)
        finally:
            call('--release', slot)


@contextmanager
def single_sweep():
    DATA.mkdir(parents=True, exist_ok=True)
    with (DATA / 'sweep.lock').open('a+b') as lock:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError:
            yield False
            return
        try:
            yield True
        finally:
            lock.seek(0)
            msvcrt.locking(lock.fileno(), msvcrt.LK_UNLCK, 1)


def main():
    with single_sweep() as acquired:
        if not acquired:
            return
        roots = ('LOCALAPPDATA', 'ProgramFiles', 'ProgramFiles(x86)')
        defaults = [(Path(os.environ.get(k, '')) / ('Programs' if k == 'LOCALAPPDATA' else '')
                     / 'Microsoft VS Code/bin/code.cmd') for k in roots if os.environ.get(k)]
        try:
            code = shutil.which('code.cmd') or next((str(p) for p in defaults if p.is_file()), None)
            status = sweep(controller(code))
        except Ineligible:
            clear_failure()
            status = 'skipped'
        except (KeyError, TypeError, *NETWORK_ERRORS) as exc:
            clear_failure()
            log_event('Check deferred: ' + type(exc).__name__)
            status = 'deferred'
        save_json(DATA / 'latest-status.json', {'state': status, 'checked_at': time.time()})


if __name__ == '__main__':
    main()

