"""Supervise a verified IPv4 bridge using the active local proxy."""
import argparse
import ctypes
from ctypes import wintypes
from contextlib import contextmanager
from datetime import datetime, timezone
import http.client
import json
import msvcrt
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import threading
import time

from ipv4_proxy import Server, Resolver, ExitMismatch, ExitMonitor, check_exit, get_observed, public_ipv4
import auto_proxy

ROOT = Path(__file__).resolve().parent
NETWORK_ERRORS = (OSError, ValueError, http.client.HTTPException, subprocess.SubprocessError)


def log(message):
    print(datetime.now(timezone.utc).isoformat(timespec='seconds'), message, flush=True)


def save_json(path, value):
    with tempfile.NamedTemporaryFile(mode='w', encoding='utf-8', dir=path.parent, delete=False) as f:
        tmp = Path(f.name)
        json.dump(value, f, ensure_ascii=False)
    try:
        for attempt in range(5):
            try:
                os.replace(tmp, path)
                return
            except PermissionError:
                if attempt == 4:
                    raise
                time.sleep(.05)
    finally:
        tmp.unlink(missing_ok=True)


@contextmanager
def reserve_slot():
    location = Path(os.environ['LOCALAPPDATA']) / 'AntigravityIPv4' / 'slots'
    location.mkdir(parents=True, exist_ok=True)
    for slot in range(1, 4):
        with (location / f'{slot}.lock').open('a+b') as f:
            f.seek(0)
            try:
                msvcrt.locking(f.fileno(), msvcrt.LK_NBLCK, 1)
            except OSError:
                continue
            try:
                yield str(slot)
            finally:
                f.seek(0)
                msvcrt.locking(f.fileno(), msvcrt.LK_UNLCK, 1)
            return
    raise OSError('All three app sessions are in use. Reuse an existing assisted window.')


def controller(code_cmd):
    runner = shutil.which('node')
    env = os.environ.copy()
    if not runner:
        cmd = code_cmd or shutil.which('code.cmd')
        if not cmd or not (Path(cmd).parent.parent / 'Code.exe').is_file():
            raise OSError('Cannot find Node.js or the VS Code Node runtime.')
        runner = str(Path(cmd).parent.parent / 'Code.exe')
        env['ELECTRON_RUN_AS_NODE'] = '1'

    def request(*args):
        timeout = 45 if args and args[0] in ('--healthy', '--healthy-us', '--healthy-jp', '--healthy-shared') else 15
        p = subprocess.run([runner, str(ROOT / 'selected-node.cjs'), *args], capture_output=True,
                           env=env, timeout=timeout,
                           creationflags=subprocess.CREATE_NO_WINDOW)
        if p.returncode:
            raise OSError(p.stderr.decode('utf-8', 'replace').strip()[:280] or 'Clash controller unavailable')
        return json.loads(p.stdout)
    return request


def listener_owner(port, mixed):
    # The Windows owner-PID table matches both loopback endpoints to the same core.
    import socket
    table = ctypes.WinDLL('iphlpapi').GetExtendedTcpTable
    size = wintypes.DWORD(0)
    for _ in range(4):
        buf = ctypes.create_string_buffer(size.value or 4)
        rc = table(buf, ctypes.byref(size), False, socket.AF_INET, 3, 0)
        if rc == 122:
            continue
        if rc:
            raise ctypes.WinError(rc)
        data = buf.raw
        import struct
        owners = {}
        for row in struct.iter_unpack('<6I', data[4:4 + 24 * struct.unpack_from('<I', data)[0]]):
            local = socket.ntohs(row[2] & 65535)
            if row[1] == 0x0100007f or (local == mixed and row[1] == 0):
                owners[local] = row[5]
        if not owners.get(port) or owners[port] != owners.get(mixed):
            raise OSError('Private loopback listener is missing or belongs to another process.')
        return owners[port]
    raise OSError('Could not verify Clash listener ownership.')


class ExitDeclined(Exception):
    """The user explicitly declined to remember a new exit."""


def confirm_exit(node, candidate, previous):
    message = f"当前节点：{node}\n两个独立服务核实的 IPv4：{candidate}\n上次认可的出口：{previous or '尚未设置'}\n\n是否保存新的出口？"
    if ctypes.windll.user32.MessageBoxW(None, message, '确认新的代理出口', 0x124) != 6:
        raise ExitDeclined('New exit declined.')
    save_json(ROOT / 'ipv4-policy.json', {'expected_ipv4': candidate})


def app_region(name):
    match = re.match(r'^(us|jp)[.-]', name, re.I) if isinstance(name, str) else None
    return match.group(1).lower() if match else None


def app_candidates(call, slot, selected=None, failed=None):
    """Try the current selection first within its region at startup only."""
    tried = {failed}
    for region in ('us', 'jp'):
        if app_region(selected) == region and selected not in tried:
            tried.add(selected)
            yield selected, True
        try:
            candidates = call('--healthy-' + region, slot)['candidates']
        except NETWORK_ERRORS as exc:
            log(f'{region.upper()} candidate discovery unavailable: {exc}')
            continue
        for name in candidates:
            if app_region(name) == region and name not in tried:
                tried.add(name)
                yield name, False


def refresh_request(ready):
    file = ready.with_name('refresh')
    try:
        token = file.read_text(encoding='ascii').strip()
        file.unlink()
        return token if re.fullmatch('[0-9a-f]{32}', token) else None
    except FileNotFoundError:
        return None


def serve_local(args, source, stopping):
    proxy = auto_proxy.LocalProxy(source, listener_owner)
    config = json.loads((ROOT / 'ipv4-policy.json').read_bytes())['expected_ipv4']
    expected = public_ipv4(config) if config is not None else None
    ready = Path(args.ready_file)
    label = f'{proxy.kind} · {proxy.port}'
    log('Checking local proxy ' + label)
    server = Server(('127.0.0.1', args.listen_port), proxy)
    server.paused = True
    started = False
    token = None

    def write(state, observed=None, reason=None):
        save_json(ready, {'port': server.server_address[1], 'worker_pid': os.getpid(),
                          'backend_pid': proxy.owner, 'expected_ipv4': expected, 'state': state,
                          'node': label, 'observed': observed or [], 'last_error': reason,
                          'refresh': token, 'last_check': datetime.now(timezone.utc).isoformat(timespec='seconds')})

    def google(resolver):
        name = 'daily-cloudcode-pa.googleapis.com'
        resolver.invalidate(name, 443)
        resolver.addresses(name, 443)

    def probe(resolver, fixed):
        owner = proxy.check()
        if owner != proxy.owner:
            server.pause_for_repin()
            proxy.owner = owner
        observed = check_exit(resolver, fixed)
        google(resolver)
        proxy.validate()
        return observed

    try:
        observed = get_observed(server.resolver)
        google(server.resolver)
        proxy.validate()
        if stopping():
            return
        if observed[0] != expected:
            confirm_exit(label, observed[0], expected)
            expected = observed[0]
            proxy.validate()
            observed = probe(server.resolver, expected)
        if stopping():
            return
        server.activate()
        threading.Thread(target=server.serve_forever, daemon=True).start()
        started = True
        monitor = ExitMonitor(server, expected, probe)
        write('active', observed)
        log('READY verified IPv4 exit ' + expected)
        while not stopping():
            request = refresh_request(ready)
            if request:
                token = request
            if not server.paused and not request:
                try:
                    proxy.validate()
                except OSError:
                    server.pause_for_repin()
                    write('paused', reason='Local proxy changed')
                    monitor.next_check = 0
            result = monitor.poll(force=bool(request))
            if result:
                write(result['state'], result.get('observed'), result.get('reason'))
                if result['state'] == 'paused':
                    log('PAUSED: ' + result['reason'])
                elif request or result.get('recovered'):
                    log('RECHECK verified IPv4 exit ' + expected)
            time.sleep(.6)
    finally:
        server.paused = True
        server.close_tunnels()
        if started:
            server.shutdown()
        server.server_close()
        ready.unlink(missing_ok=True)


def use_dedicated(args, source):
    # Only use the optional integration when the corresponding core owns
    # both listeners. Never change the proxy source on a failed exit check.
    hint = Path(os.environ.get('APPDATA', '')) / 'io.github.clash-verge-rev.clash-verge-rev' / 'clash-verge.yaml'
    try:
        if not hint.is_file() or b'AG-PIN-1' not in hint.read_bytes():
            return False
        routes = controller(args.code_cmd)('--routes', '1')
        mixed = routes['mixedPort']
        if source and source[1] != mixed:
            return False
        listener_owner(routes['port'], mixed)
        return bool(app_region(routes['node']) and routes.get('candidates'))
    except NETWORK_ERRORS + (KeyError, TypeError):
        return False


def serve(args, slot, stopping):
    call = controller(args.code_cmd)
    routes = call('--routes', slot)
    port = routes['port']
    owner = listener_owner(port, routes['mixedPort'])
    configured = json.loads((ROOT / 'ipv4-policy.json').read_bytes())['expected_ipv4']
    expected = public_ipv4(configured) if configured is not None else None
    selected = routes['node']
    if expected is None and not app_region(selected):
        raise ExitDeclined('First setup requires a manually selected US or JP node.')
    ready = Path(args.ready_file)
    server = Server(('127.0.0.1', args.listen_port), port)
    server.paused = True
    serving = False
    node = None
    token = None

    def write(state, observed=None, reason=None):
        save_json(ready, {'port': server.server_address[1], 'worker_pid': os.getpid(),
                          'backend_pid': owner, 'expected_ipv4': expected, 'state': state, 'node': node,
                          'slot': int(slot), 'refresh': token, 'observed': observed or [], 'last_error': reason,
                          'last_check': datetime.now(timezone.utc).isoformat(timespec='seconds')})

    def verify(candidate, *, initial=False):
        nonlocal expected, owner
        if app_region(candidate) is None:
            raise OSError('Antigravity requires a US or JP node.')
        call('--pin', slot, candidate)
        view = call('--routes', slot)
        if view['pinned'] != candidate:
            raise OSError('Clash slot changed during pin.')
        owner = listener_owner(port, view['mixedPort'])
        resolver = Resolver(port)
        can_confirm = (initial and candidate == selected == view['node']
                       and view['chain'] == routes['chain']
                       and all(g in ('GLOBAL', 'DNS-OUT', '常用线路') for g in view['chain']))
        if expected is None and not can_confirm:
            raise ExitDeclined('First setup requires a manually selected US or JP node. Confirm the IPv4 exit first.')
        observed = get_observed(resolver) if can_confirm else check_exit(resolver, expected)
        resolver.addresses('daily-cloudcode-pa.googleapis.com', 443)
        final = call('--routes', slot)
        if final['pinned'] != candidate or listener_owner(port, final['mixedPort']) != owner:
            raise OSError('Clash slot changed during verification.')
        if can_confirm and observed[0] != expected:
            if final['node'] != candidate or final['chain'] != view['chain']:
                raise OSError('Manual selection changed during exit verification.')
            confirm_exit(candidate, observed[0], expected)
            expected = observed[0]
        server.resolver = resolver
        return observed

    def find_verified(*, selected_node=None, failed=None):
        for candidate, initial in app_candidates(call, slot, selected_node, failed):
            if stopping():
                raise InterruptedError('Launcher closed.')
            try:
                observed = verify(candidate, initial=initial)
            except NETWORK_ERRORS as exc:
                log(f'Skipped {candidate}: {exc}')
                continue
            return candidate, observed
        raise OSError('No reachable US or JP candidate verified with the approved IPv4 exit.')

    try:
        log('Checking US routes first, then Japan, through the private Clash slot.')
        if expected is None:
            node, observed = selected, verify(selected, initial=True)
        else:
            node, observed = find_verified(selected_node=selected)
        if stopping():
            return
        server.activate()
        threading.Thread(target=server.serve_forever, daemon=True).start()
        serving = True
        write('active', observed)
        log(f'READY IPv4 exit verified: {expected} via {node}')
        next_check = time.monotonic() + 45
        failures = 0
        while not stopping():
            request = refresh_request(ready)
            if request:
                token = request
            if not request and time.monotonic() < next_check:
                time.sleep(.5)
                continue
            try:
                view = call('--routes', slot)
                if view['pinned'] != node or listener_owner(port, view['mixedPort']) != owner:
                    server.pause_for_repin()
                    observed = verify(node)
                else:
                    observed = check_exit(server.resolver, expected)
                    if request:
                        host = 'daily-cloudcode-pa.googleapis.com'
                        server.resolver.invalidate(host, 443)
                        server.resolver.addresses(host, 443)
            except NETWORK_ERRORS as exc:
                failures += 1
                server.paused = True
                if isinstance(exc, ExitMismatch) or not server.tunnels_valid():
                    server.close_tunnels()
                write('paused', reason=str(exc))
                log(f'PAUSED: {exc}')
                if failures < 2:
                    next_check = time.monotonic() + 4
                    continue
                server.pause_for_repin()
                try:
                    node, observed = find_verified(failed=node)
                except NETWORK_ERRORS as recovery:
                    log(f'Retrying same-exit recovery: {recovery}')
                    next_check = time.monotonic() + 15
                    continue
            server.activate()
            write('active', observed)
            log(('RECOVERED' if failures else 'RECHECK') + f' IPv4 exit verified: {expected} via {node}')
            failures = 0
            next_check = time.monotonic() + 45
    finally:
        server.paused = True
        server.close_tunnels()
        if serving:
            server.shutdown()
        server.server_close()
        ready.unlink(missing_ok=True)
        try:
            call('--release', slot)
        except NETWORK_ERRORS:
            log('Slot release unavailable; next owner must re-pin and verify before use.')


def main():
    p = argparse.ArgumentParser()
    p.add_argument('--ready-file', required=True)
    p.add_argument('--stop-file', required=True)
    p.add_argument('--parent-pid', type=int, required=True)
    p.add_argument('--listen-port', type=int, default=0)
    p.add_argument('--code-cmd')
    args = p.parse_args()
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    kernel.OpenProcess.restype = wintypes.HANDLE
    kernel.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    parent = kernel.OpenProcess(0x100000, False, args.parent_pid)
    if not parent:
        raise OSError('Launcher parent is unavailable.')
    stop = Path(args.stop_file)
    def stopping():
        return stop.exists() or kernel.WaitForSingleObject(parent, 0) != 258
    try:
        source = auto_proxy.configured()
        if use_dedicated(args, source):
            with reserve_slot() as slot:
                serve(args, slot, stopping)
        elif source:
            serve_local(args, source, stopping)
        else:
            raise OSError('No enabled local system proxy')
    finally:
        kernel.CloseHandle(parent)


if __name__ == '__main__':
    try:
        main()
    except Exception as exc:
        log(f'STOPPED: {exc}')
        raise SystemExit(1)

