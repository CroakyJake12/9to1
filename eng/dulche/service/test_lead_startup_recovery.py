"""Cross-component startup restoration regressions using disposable SQLite."""
import json
import tempfile
import unittest
from state import State
from run_recovery import RunRecovery


class StartupIntegration(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.state = State(self.tmp.name)
        self.addCleanup(lambda: self.state.db.close())

    def seed(self, run, raw=None, *, state='running', reason=None, step=0):
        if raw is None:
            raw = json.dumps({'kind': 'agent', 'model': 'm', 'steps': [{'type': 'generate'}],
                              'recovery': {'resume_on_restart': True, 'max_retries': 2, 'backoff_seconds': .05}})
        self.state.db.execute('INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?)',
                              (run, 'key-'+run, raw, 'm', state, step, reason, 10, 11))

    def restore(self):
        self.state.db.close()
        self.state = State(self.tmp.name)
        RunRecovery(self.state).restore()

    def status(self, run):
        return self.state.summary(run)['state']

    def test_corrupt_sibling_does_not_rollback_healthy_recovery(self):
        self.seed('broken', '{bad')
        self.seed('good')
        self.restore()
        self.assertEqual(self.status('broken'), 'review')
        self.assertEqual(self.status('good'), 'queued')
        self.assertEqual(self.state.status('good')['recovery']['retries'], 1)

    def test_ambiguous_dispatched_action_preserves_receipt(self):
        self.seed('tool', '[]', reason='recipe dispatched', step=1)
        self.state.db.execute('INSERT INTO steps VALUES(?,?,?)', ('tool',0,'{"receipt":"confirmed"}'))
        self.restore()
        self.assertEqual(self.status('tool'), 'review')
        self.assertIn('effects', self.state.summary('tool')['reason'])
        self.assertEqual(self.state.db.execute('SELECT result FROM steps WHERE run=?', ('tool',)).fetchone()[0], '{"receipt":"confirmed"}')

    def test_corrupt_journal_cannot_replay_partial_output(self):
        self.seed('partial')
        attempt = self.state.begin_generation('partial',0)
        self.state.record('partial',attempt,'chunks',[{'text':'visible'}])
        self.state.db.execute('UPDATE events SET data=? WHERE seq=?', ('{"step":true}', attempt))
        self.restore()
        self.assertEqual(self.status('partial'), 'review')
        self.assertEqual(self.state.db.execute("SELECT count(*) FROM events WHERE kind='chunks'").fetchone()[0],1)

    def test_global_stop_and_manual_checkpoint_preserved(self):
        self.seed('running')
        self.seed('paused',state='checkpointed',reason='Owner paused')
        self.seed('stopped',state='stopped')
        self.state.set('stop_all',True)
        self.restore()
        self.assertEqual(self.status('running'),'checkpointed')
        self.assertEqual(self.status('paused'),'checkpointed')
        self.assertEqual(self.state.summary('paused')['reason'],'Owner paused')
        self.assertEqual(self.status('stopped'),'stopped')

    def test_queued_retry_preserves_original_due_time(self):
        self.seed('queued',state='checkpointed',reason='Service shutdown queued checkpoint')
        self.state.db.execute('INSERT INTO run_recovery VALUES(?,?,?,?,?,?)',('queued',0,1,0,123,'prior'))
        self.restore()
        self.assertEqual(self.status('queued'),'queued')
        r=self.state.summary('queued')['recovery']
        self.assertEqual((r['retries'],r['retry_at'],r['last_error']),(1,123,'prior'))

    def test_completed_receipt_reconciled_without_new_attempt(self):
        self.seed('complete',step=1)
        self.state.db.execute('INSERT INTO steps VALUES(?,?,?)',('complete',0,'{"receipt":"saved"}'))
        self.restore()
        self.assertEqual(self.status('complete'),'completed')
        self.assertNotIn('recovery',self.state.summary('complete'))
        self.assertEqual(len(self.state.events('complete')),1)
