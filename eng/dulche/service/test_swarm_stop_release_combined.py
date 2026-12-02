import json
import sqlite3
import threading
import time
import unittest
from types import SimpleNamespace
from unittest.mock import Mock

from state import Fault
from swarm import Swarm, TERMINAL

class CombinedStopReleaseTests(unittest.TestCase):
    def setUp(self):
        self.db = sqlite3.connect(':memory:')
        self.addCleanup(self.db.close)
        self.db.executescript('CREATE TABLE parent (doc TEXT); CREATE TABLE child (id TEXT PRIMARY KEY, state TEXT, receipt TEXT);')
        self.d = dict(id='s',state='running',reason=None,reservations=['model'],jobs={},tasks={},errors=[])
        self.db.execute('INSERT INTO parent VALUES (?)',(json.dumps(self.d),))
        self.s = Swarm.__new__(Swarm)
        self.s.lock = threading.RLock()
        self.active = {}
        self.residency = Mock(return_value={'state':'unloaded'})
        self.s.ctx = SimpleNamespace(state=SimpleNamespace(status=self.status),jobs=SimpleNamespace(active=self.active,stop=self.stop),swarm_residency=self.residency)
        self.s._save = self.save
        self.s._all = lambda: [self.load()]
        self.s._error = lambda d,msg,run=None:d['errors'].append([msg,run])
        self.s._reconcile_intents = Mock()
        self.s._retire_counts = Mock()
        self.s._prune_retiring_counts = Mock()
        self.s._retire_unadmitted = lambda d,e:e.update(handled=True,outcome='not_admitted') if not e.get('run') else None
        self.s._capture_tool_receipts = Mock(side_effect=lambda d,t,steps:t.update(verification=steps))
        self.s._record_result = Mock(side_effect=AssertionError('Late result interpretation'))
        self.s._step = lambda d:self.s._stop(d,d['reason'],state=d['state'])
    def save(self,d):
        self.db.execute('UPDATE parent SET doc=?',(json.dumps(d),))
        self.db.commit()
    def load(self):
        return json.loads(self.db.execute('SELECT doc FROM parent').fetchone()[0])
    def status(self,run,*,full=False):
        r=self.db.execute('SELECT state,receipt FROM child WHERE id=?',(run,)).fetchone()
        if r is None: raise Fault(404, 'Unknown child')
        return dict(state=r[0],completed_steps=json.loads(r[1]))
    def stop(self,*,run,emergency):
        if self.status(run)['state'] in {'running','queued','checkpointed','failed'}:
            self.db.execute("UPDATE child SET state='stopped' WHERE id=?",(run,))
            self.db.commit()
    def child(self,run,state='running',kind='worker',receipt=None,handled=False):
        self.d['jobs'][run]=dict(run=run,worker=run,kind=kind,handled=handled)
        self.d['tasks'][run]=dict(state='tools' if kind=='tools' else 'generating',verified=False)
        if state is not None:self.db.execute('INSERT INTO child VALUES(?,?,?)',(run,state,json.dumps(receipt or [])))
        self.save(self.d)
    def end(self):
        self.s._stop(self.d,'owner stop')
        self.assertEqual('stopped',self.load()['state'])
        self.assertTrue(self.load()['stop_latched'])
        self.s._record_result.assert_not_called()
    def test_live_child_defers_release_until_cleanup_and_tick(self):
        self.child('worker');self.active['worker']={}
        self.end();self.residency.assert_not_called()
        self.assertFalse(self.load()['jobs']['worker']['handled'])
        end=self.load()['ended_mono'];self.active.clear();self.s.tick()
        d=self.load();self.assertEqual(end,d['ended_mono']);self.assertEqual([],d['reservations']);self.assertTrue(d['jobs']['worker']['handled']);self.residency.assert_called_once_with('model','release',None,'s')
    def test_missing_child_does_not_strand_other_child_or_release(self):
        self.child('missing',None);self.child('valid','queued');self.end()
        self.assertEqual('stopped',self.status('valid')['state']);self.assertTrue(self.load()['jobs']['valid']['handled']);self.residency.assert_not_called()
    def test_handled_but_active_child_defers_release(self):
        self.child('worker','completed',handled=True);self.active['worker']={};self.end();self.residency.assert_not_called()
        self.active.clear();self.s.tick();self.assertEqual([],self.load()['reservations'])
    def test_late_mentor_never_interpreted(self):
        self.child('mentor','completed','mentor_review');self.end();self.assertEqual('completed',self.load()['jobs']['mentor']['outcome']);self.residency.assert_called_once()
    def test_uncertain_tool_effect_and_receipt_survive_stop(self):
        r=[{'recipe':'verify','exit_code':0,'log':'receipt'}];self.child('tool','review','tools',r);self.end();d=self.load();self.assertEqual('review',d['tasks']['tool']['state']);self.assertEqual(r,d['tasks']['tool']['verification']);self.assertEqual(r,self.status('tool')['completed_steps']);self.assertFalse(d['tasks']['tool']['verified'])
    def test_projection_failure_keeps_raw_receipt_and_retryable_child(self):
        r=[{'recipe':'verify'}];self.child('tool','completed','tools',r);self.s._capture_tool_receipts.side_effect=Fault(409, 'projection failed');self.end();self.assertFalse(self.load()['jobs']['tool']['handled']);self.assertEqual(r,self.status('tool')['completed_steps'])
        self.s._capture_tool_receipts.side_effect=lambda d,t,steps:t.update(verification=steps);self.s.tick();self.assertTrue(self.load()['jobs']['tool']['handled']);self.assertEqual(r,self.load()['tasks']['tool']['verification'])
    def test_transitional_release_retries_without_extending_duration(self):
        self.child('worker','completed');self.residency.side_effect=[{'state':'unloading'},{'state':'unloaded'}];self.end();end=self.load()['ended_mono'];self.assertEqual(['model'],self.load()['reservations']);self.s.tick();self.assertEqual(end,self.load()['ended_mono']);self.assertEqual([],self.load()['reservations']);self.assertEqual(2,self.residency.call_count)
    def test_terminal_tick_error_never_reopens(self):
        for state in TERMINAL:
            with self.subTest(state=state):
                self.d.update(state=state,reason='original');self.save(self.d);self.s._step=Mock(side_effect=Fault(409, 'cleanup failed'));self.s.tick();self.assertEqual(state,self.load()['state']);self.assertEqual('original',self.load()['reason'])
    def test_running_tick_error_blocks(self):
        self.s._step=Mock(side_effect=Fault(409, 'failure'));self.s.tick();self.assertEqual('blocked',self.load()['state'])
    def test_unadmitted_intent_is_retired_without_false_ownership(self):
        self.d['jobs']['intent']=dict(handled=False,worker='x',kind='worker');self.save(self.d);self.end();self.assertEqual('not_admitted',self.load()['jobs']['intent']['outcome']);self.residency.assert_called_once()

if __name__=='__main__': unittest.main()
