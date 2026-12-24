"""Offline tests only. No local accounts, files, or model requests."""
import asyncio
import datetime as dt
import json
import unittest

from probe import Gate, Problem, extract, summarize, validate
from claude_line import format_line


class TestClaude(unittest.TestCase):
    def test_partial(self):
        data = {'rate_limits': {'seven_day': {'used_percentage': 15}}, 'cwd': 'private'}
        self.assertEqual(format_line(data, 10), 'QuotaBar | left | 5h -- | 7d 85%')

    def test_missing(self):
        self.assertEqual(format_line({}, 10), 'QuotaBar | no observed limits')

    def test_expired(self):
        data = {'rate_limits': {'five_hour': {'used_percentage': 100, 'resets_at': 10}}}
        self.assertIn('awaiting confirmation', format_line(data, 10))

    def test_percentage_and_reset(self):
        data = {'rate_limits': {'five_hour': {'used_percentage': 99.1, 'resets_at': 1893456000},
                                'seven_day': {'used_percentage': 100}}}
        line = format_line(data, 10)
        self.assertIn('5h <1% until', line)
        self.assertIn('7d 0%', line)


def sample(key):
    future = dt.datetime.now(dt.timezone.utc) + dt.timedelta(days=1)
    return dict(state='ok', login='synthetic-login-' + key, uid='synthetic-id-' + key,
                sent=1.0, received=1.25, elapsed=0.5,
                rows=[(300, 80, future), (10080, 5, future)])


class TestOutput(unittest.TestCase):
    def test_three_profiles_default(self):
        rows = list(map(sample, 'abc'))
        self.assertTrue(summarize(rows)['all_independent_pairs'])
        self.assertFalse(summarize(rows, expected=4)['all_independent_pairs'])

    def test_missing_one_window(self):
        rows = list(map(sample, 'abc'))
        rows[1]['rows'].pop()
        self.assertFalse(summarize(rows)['all_independent_pairs'])

    def test_four_profiles(self):
        summary = summarize(list(map(sample, 'abcd')), expected=4)
        self.assertTrue(summary['all_independent_pairs'])
        self.assertEqual(summary['overlap_ms'], 250)
        text = json.dumps(summary)
        for word in ('synthetic-login', 'synthetic-id', 'remaining_pct', 'local_display'):
            self.assertNotIn(word, text)

    def test_same_id_twice(self):
        rows = list(map(sample, 'abca'))
        rows[-1]['login'] = 'another-login'
        self.assertEqual(summarize(rows)['distinct_account_ids'], 3)
        self.assertFalse(summarize(rows, expected=4)['all_independent_pairs'])

    def test_same_login_different_workspace(self):
        rows = list(map(sample, 'abcd'))
        rows[-1]['login'] = rows[0]['login']
        self.assertFalse(summarize(rows, expected=4)['all_independent_pairs'])

    def test_identical_numbers_do_not_merge_accounts(self):
        summary = summarize(list(map(sample, 'abcd')), details=True)
        self.assertEqual(summary['distinct_account_ids'], 4)
        self.assertEqual(summary['slots'][0]['local_display'][0]['remaining_pct'], 80)

    def test_no_session(self):
        rows = [{'state': 'no_chatgpt_session'}, *map(sample, 'bcd')]
        result = summarize(rows)
        self.assertEqual(result['responses'], 3)
        self.assertNotIn('durations_min', result['slots'][0])
        self.assertFalse(result['all_independent_pairs'])

    def test_non_overlapping(self):
        rows = list(map(sample, 'abcd'))
        rows[-1].update(sent=2, received=3)
        self.assertFalse(summarize(rows, expected=4)['all_independent_pairs'])

    def test_expired_or_missing_reset(self):
        for reset in (None, dt.datetime.now(dt.timezone.utc) - dt.timedelta(minutes=1)):
            rows = list(map(sample, 'abcd'))
            rows[1]['rows'][0] = (300, 0, reset)
            self.assertFalse(summarize(rows, expected=4)['all_independent_pairs'])


class TestProtocol(unittest.TestCase):
    def test_map_precedence_and_zero(self):
        item = {'primary': {'usedPercent': 100, 'windowDurationMins': 300}}
        self.assertEqual(extract({'rateLimits': item, 'rateLimitsByLimitId': {'x': item}}),
                         [(300, 0, None)])

    def test_invalid_percent(self):
        for n in (False, None, -1, 101, float('nan'), '9'):
            with self.assertRaises(Problem):
                extract({'rateLimits': {'primary': {'usedPercent': n}}})

    def test_no_id(self):
        with self.assertRaisesRegex(Problem, 'unconfirmed_identity'):
            validate(('one', None), ('one', None), {})

    def test_changed_login(self):
        with self.assertRaisesRegex(Problem, 'identity_changed'):
            validate(('one', None), ('two', None), {})

    def test_absent_windows(self):
        with self.assertRaisesRegex(Problem, 'no_windows'):
            validate(('one', None), ('one', None), {'accountId': 'x', 'rateLimits': {}})


class TestGate(unittest.IsolatedAsyncioTestCase):
    async def test_release_after_last_arrival(self):
        gate = Gate(2)
        gate.arrive()
        self.assertFalse(gate.go.is_set())
        gate.arrive()
        await asyncio.wait_for(gate.wait(), 1)


if __name__ == '__main__':
    unittest.main()
