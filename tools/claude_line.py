"""Optional standalone Claude Code statusLine check. No persistence or network."""
import json
import sys
import time


def format_line(data, now):
    limits = data.get('rate_limits')
    if not isinstance(limits, dict):
        return 'QuotaBar | no observed limits'
    parts = []
    for key, label in (('five_hour', '5h'), ('seven_day', '7d')):
        window = limits.get(key)
        used = window.get('used_percentage') if isinstance(window, dict) else None
        reset = window.get('resets_at') if isinstance(window, dict) else None
        if type(used) not in (int, float) or not 0 <= used <= 100:
            value = '--'
        elif reset is not None and (type(reset) is not int or reset <= 0):
            value = '--'
        elif reset is not None and reset <= now:
            value = 'awaiting confirmation'
        else:
            remaining = 100 - used
            value = '<1%' if 0 < remaining < 1 else f'{int(remaining)}%'
            if reset is not None:
                value += time.strftime(' until %Y-%m-%d %H:%M %z', time.localtime(reset))
        parts.append(f'{label} {value}')
    return 'QuotaBar | left | ' + ' | '.join(parts)


if __name__ == '__main__':
    try:
        # Never echo unrelated JSON fields, exceptions, prompts or project paths.
        payload = sys.stdin.buffer.read(1024 * 1024 + 1)
        if len(payload) > 1024 * 1024:
            raise ValueError
        print(format_line(json.loads(payload), time.time()))
    except (ValueError, AttributeError, OSError, OverflowError, RecursionError):
        print('QuotaBar | unreadable input')
