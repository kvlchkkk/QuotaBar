"""Windows validation tool for QuotaBar. Python 3.11+, no third-party packages."""
import argparse
import asyncio
import datetime as dt
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time


class Problem(Exception):
    """Only constant, non-sensitive diagnostic codes may be raised here."""


def environment():
    keys = ('SYSTEMROOT', 'WINDIR', 'USERPROFILE', 'LOCALAPPDATA', 'APPDATA',
            'TEMP', 'TMP', 'PATH', 'PATHEXT', 'PROGRAMDATA', 'HOMEDRIVE',
            'HOMEPATH', 'COMSPEC', 'PROGRAMFILES', 'PROGRAMFILES(X86)',
            'NUMBER_OF_PROCESSORS', 'USERNAME', 'USERDOMAIN', 'PROCESSOR_ARCHITECTURE')
    return {k: os.environ[k] for k in keys if k in os.environ}


def windows(groups):
    parsed = []
    for group in groups:
        for name in ('primary', 'secondary'):
            value = group.get(name)
            if value is None:
                continue
            used = value['usedPercent']
            duration = value.get('windowDurationMins')
            reset = value.get('resetsAt')
            if type(used) not in (int, float) or not 0 <= used <= 100:
                raise Problem('invalid_percent')
            if duration is not None and (type(duration) is not int or duration <= 0):
                raise Problem('invalid_duration')
            if reset is not None and (type(reset) is not int or reset <= 0):
                raise Problem('invalid_reset')
            when = dt.datetime.fromtimestamp(reset, dt.timezone.utc) if reset else None
            parsed.append((duration, 100 - used, when))
    return parsed


def extract(response):
    groups = response.get('rateLimitsByLimitId')
    return windows(groups.values() if groups else [response['rateLimits']])


async def rpc(app, method, params, number=None):
    msg = {'jsonrpc': '2.0', 'method': method, 'params': params}
    if number is not None:
        msg['id'] = number
    app.stdin.write((json.dumps(msg) + '\n').encode())
    await app.stdin.drain()
    if number is None:
        return
    while line := await app.stdout.readline():
        resp = json.loads(line)
        if 'method' in resp or resp.get('id') != number:
            continue
        if 'error' in resp:
            raise Problem('rpc_error')
        return resp['result']
    raise Problem('client_closed')


async def identity(app, number):
    data = await rpc(app, 'account/read', {'refreshToken': False}, number)
    account = data.get('account') or {}
    if account.get('type') != 'chatgpt':
        raise Problem('no_chatgpt_session')
    return (account.get('email') or '').strip().casefold(), account.get('workspaceName')


class Gate:
    """Release live participants together, including when a peer cannot log in."""

    def __init__(self, total):
        self.pending = total
        self.go = asyncio.Event()

    def arrive(self):
        self.pending -= 1
        if self.pending == 0:
            self.go.set()

    async def wait(self):
        try:
            await asyncio.wait_for(self.go.wait(), 4)
        except TimeoutError:
            self.go.set()


def validate(before, after, snapshot):
    if before != after:
        raise Problem('identity_changed')
    account_id = snapshot.get('accountId')
    if not before[0] or not isinstance(account_id, str) or not account_id.strip():
        raise Problem('unconfirmed_identity')
    rows = extract(snapshot)
    if not rows:
        raise Problem('no_windows')
    return before[0], account_id, rows


async def measure(client, home, cwd, gate):
    start = time.perf_counter()
    env = environment()
    env['CODEX_HOME'] = str(home)
    arrived = False
    app = None
    try:
        async with asyncio.timeout(25):
            app = await asyncio.create_subprocess_exec(
                client, 'app-server', '--stdio', '-c', 'analytics.enabled=false',
                env=env, cwd=cwd, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW,
                limit=4 * 1024 * 1024)
            info = {'name': 'quotabar_probe', 'title': 'QuotaBar Probe', 'version': '0.1.0'}
            await rpc(app, 'initialize', {'clientInfo': info}, 1)
            await rpc(app, 'initialized', {})
            before = await identity(app, 2)
            gate.arrive()
            arrived = True
            await gate.wait()
            sent = time.perf_counter()
            snapshot = await rpc(app, 'account/rateLimits/read',
                                 {'excludeResetCreditDetails': True}, 3)
            received = time.perf_counter()
            after = await identity(app, 4)
            login, uid, rows = validate(before, after, snapshot)
            return {'state': 'ok', 'login': login, 'uid': uid, 'rows': rows,
                    'sent': sent, 'received': received, 'elapsed': received - start}
    except Problem as error:
        return {'state': str(error)}
    except TimeoutError:
        return {'state': 'timeout'}
    except Exception:
        return {'state': 'unexpected_client_or_schema_error'}
    finally:
        if not arrived:
            gate.arrive()
        if app:
            app.stdin.close()
            try:
                await asyncio.wait_for(app.wait(), 3)
            except TimeoutError:
                if app.returncode is None:
                    app.kill()
                await app.wait()


def summarize(results, details=False, expected=3):
    # Allowlist the output. Never serialize the raw internal results.
    successes = [r for r in results if r['state'] == 'ok']
    ids, logins, entries = {}, {}, []
    now = dt.datetime.now(dt.timezone.utc)
    for index, result in enumerate(results, 1):
        entry = {'slot': index, 'state': result['state']}
        entries.append(entry)
        if result['state'] != 'ok':
            continue
        rows = result['rows']
        entry.update(
            account_group=ids.setdefault(result['uid'], len(ids) + 1),
            login_group=logins.setdefault(result['login'], len(logins) + 1),
            request_ms=round((result['received'] - result['sent']) * 1000),
            elapsed_ms=round(result['elapsed'] * 1000),
            durations_min=[d for d, _, _ in rows],
            resets_current=all(t is not None and t > now for _, _, t in rows),
            both_windows=all(any(d == expected and t and t > now for d, _, t in rows)
                             for expected in (300, 10080)))
        if details:
            entry['local_display'] = [
                {'minutes': d, 'remaining_pct': p, 'reset': t.astimezone().isoformat() if t else None}
                for d, p, t in rows]
    overlap = None
    if len(successes) > 1:
        overlap = max(0, round(1000 * (min(r['received'] for r in successes)
                                       - max(r['sent'] for r in successes))))
    passed = (len(results) == len(ids) == len(logins) == expected
              and (expected == 1 or bool(overlap))
              and all(e.get('both_windows') for e in entries))
    return {'responses': len(successes), 'distinct_account_ids': len(ids),
            'distinct_logins': len(logins), 'overlap_ms': overlap,
            'expected': expected, 'all_independent_pairs': passed, 'slots': entries}


async def codex(client, homes, cwd):
    gate = Gate(len(homes))
    return await asyncio.gather(*(measure(client, h, cwd, gate) for h in homes))


def claude_status(client, homes, cwd):
    # This is a prerequisite check only. No model request, login or config change.
    entries, login_groups = [], {}
    for index, home in enumerate(homes, 1):
        env = environment()
        env['CLAUDE_CONFIG_DIR'] = str(home)
        entry = {'slot': index, 'limits_verified': False}
        try:
            proc = subprocess.run([client, 'auth', 'status', '--json'], cwd=cwd, env=env,
                                  stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                  stderr=subprocess.DEVNULL, timeout=15,
                                  creationflags=subprocess.CREATE_NO_WINDOW)
            data = json.loads(proc.stdout)
            login = (data.get('email') or '').strip().casefold()
            if data.get('loggedIn') is False:
                entry['state'] = 'not_signed_in'
            elif proc.returncode != 0 or data.get('loggedIn') is not True:
                entry['state'] = 'unknown'
            elif data.get('authMethod') != 'claude.ai':
                entry['state'] = 'not_confirmed_subscription'
            else:
                entry['state'] = 'signed_in_statusline_required'
                if login:
                    entry['login_group'] = login_groups.setdefault(login, len(login_groups) + 1)
        except Exception:
            entry['state'] = 'status_unavailable'
        entries.append(entry)
    return entries


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--codex-home', action='append', type=Path, default=[])
    parser.add_argument('--claude-dir', action='append', type=Path, default=[])
    parser.add_argument('--expected', type=int, choices=range(1, 5), default=3,
                        help='Required distinct Codex profiles, default 3')
    parser.add_argument('--local-details', action='store_true',
                        help='Print private quota numbers and dates to this console only.')
    args = parser.parse_args()
    if os.name != 'nt' or not (args.codex_home or args.claude_dir):
        parser.error('Windows and explicit existing profile directories required')
    for paths, limit in ((args.codex_home, 4), (args.claude_dir, 2)):
        if (len(paths) > limit or any(not p.is_absolute() or not p.is_dir() for p in paths)
                or len({p.resolve() for p in paths}) != len(paths)):
            parser.error('Use distinct absolute paths, up to 4 Codex and 2 Claude Code profiles')
    report = {}
    with tempfile.TemporaryDirectory(prefix='quota-probe-') as cwd:
        if args.codex_home:
            client = shutil.which('codex.exe')
            if not client:
                parser.error('Codex CLI unavailable')
            report['codex'] = summarize(asyncio.run(codex(client, args.codex_home, cwd)),
                                        args.local_details, args.expected)
        if args.claude_dir:
            client = shutil.which('claude.exe')
            if not client:
                parser.error('Claude Code CLI unavailable')
            report['claude_preflight'] = claude_status(client, args.claude_dir, cwd)
    print(json.dumps(report, indent=2))
    if args.codex_home and not report['codex']['all_independent_pairs']:
        return 2
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
