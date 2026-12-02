import copy
import hashlib
import json
import pathlib
import tempfile
import unittest

from paired_smoke_audit import ROUND2, audit, paired, verify_identity, wilson, strict_json, summarize_score, timing

# Pure scorer fixture exercises audit wiring only; it is not a training or eval dataset.
SCORER = """import json, sys
from pathlib import Path
root=Path(__file__).parent
ids=[x['id'] for x in json.loads((root/'prompts.json').read_text())]
r={x['id']:x for x in map(json.loads,Path(sys.argv[1]).read_text().splitlines())}
items=[{'id':i,'completed':i in r,'pass':i in r and r[i]['response']=='fixture-ok','finish':r[i]['finish'] if i in r else None} for i in ids]
print(json.dumps({'items':items,'planned':len(ids),'completed':len(r),'passed':sum(x['pass'] for x in items)}))
"""
def sha(x):
    return hashlib.sha256(x).hexdigest()

class AuditTests(unittest.TestCase):
    def setUp(self):
        self.t=tempfile.TemporaryDirectory()
        self.addCleanup(self.t.cleanup)
        self.root=pathlib.Path(self.t.name)
        self.suite=self.root/'suite'
        self.suite.mkdir()
        self.prompts=json.dumps([{'id':i} for i in ('a','b','c')]).encode()
        self.keys=json.dumps({i:None for i in ('a','b','c')}).encode()
        for name,raw in [('score_v1_2.py',SCORER.encode()),('prompts.json',self.prompts),('answer-key.json',self.keys)]:
            (self.suite/name).write_bytes(raw)
        self.identity={'checkpoint':{'checkpoint_sha256':ROUND2,'round2_steps':502,'native_candidate_sidecar_sha256':'c'*64},
                       'prompt_hash':sha(self.prompts),'answer_key_hash':sha(self.keys),
                       'engine_sha256':'e'*64,'tokenizer_hashes':{'tokenizer.json':'f'*64},
                       'thinking':True,'max_new_tokens':128,'max_context':256,'planned':3,
                       'sampling':'fixture','speculative_decode':'none','environment_overrides':{},
                       'loop':{'adapter_sha256':'a'*64,'depth':2,'config_sha256':'b'*64},
                       'prompt_lengths':{i:5 for i in ('a','b','c')}}
    def arm(self,name,answers,**changes):
        d=self.root/name;d.mkdir()
        ident=copy.deepcopy(self.identity);ident.update(changes);ident['arm']=name
        ib=json.dumps(ident).encode()
        rb=''.join(json.dumps({'id':i,'response':answer,'finish':'stop','prompt_tokens':5,'tokens':2,'wall_s':2.0,'decode_s':1.0})+'\n' for i,answer in answers).encode()
        (d/'identity.json').write_bytes(ib);(d/'responses.jsonl').write_bytes(rb)
        return [d,sha(ib),sha(rb)]
    def run_audit(self,a,b=None):
        return audit(self.suite,sha(SCORER.encode()),a,b,candidate_loop=('a'*64,2,'b'*64) if b else None)
    def test_baseline_coverage(self):
        a=self.arm('a',[('a','fixture-ok'),('b','bad')])
        r=self.run_audit(a)['baseline'];self.assertEqual((r['completed'],r['passed'],r['planned']),(2,1,3))
        self.assertEqual(r['planned_fraction_passed'],1/3)
        self.assertEqual(r['timing']['decode_tokens_per_second'],2)
    def test_matched(self):
        a=self.arm('a',[('a','fixture-ok'),('b','bad'),('c','bad')])
        b=self.arm('b',[('a','bad'),('b','fixture-ok'),('c','fixture-ok')])
        r=self.run_audit(a,b);self.assertTrue(r['complete_protocol_match'])
        self.assertEqual((r['comparison']['gains'],r['comparison']['losses']),(2,1))
        self.assertEqual(r['comparison']['exact_p_two_sided'],1)
    def test_partial(self):
        a=self.arm('a',[('a','fixture-ok'),('b','bad')])
        b=self.arm('b',[('a','bad'),('c','fixture-ok')])
        r=self.run_audit(a,b);self.assertEqual(r['comparison']['common_completed'],1)
        self.assertEqual(r['comparison']['baseline_only_completed'],1)
        self.assertEqual(r['comparison']['candidate_only_completed'],1)
        self.assertIsNone(r['comparison']['exact_p_two_sided'])
    def test_protocol_mismatch(self):
        a=self.arm('a',[('a','fixture-ok'),('b','bad'),('c','bad')])
        b=self.arm('b',[('a','bad'),('b','fixture-ok'),('c','fixture-ok')],speculative_decode='changed')
        r=self.run_audit(a,b);self.assertEqual(r['protocol_differences'],['speculative_decode'])
        self.assertIsNone(r['comparison']['exact_p_two_sided'])
    def test_duplicate_artifact_refused(self):
        a=self.arm('a',[('a','fixture-ok')])
        b=self.arm('b',[('a','fixture-ok')])
        with self.assertRaisesRegex(ValueError,'independently'):self.run_audit(a,b)
    def test_tampered_output(self):
        a=self.arm('a',[('a','fixture-ok')]);(a[0]/'responses.jsonl').write_text('{}')
        with self.assertRaisesRegex(ValueError,'pinned file'):self.run_audit(a)
    def test_unpinned_candidate_refused(self):
        a=self.arm('a',[('a','fixture-ok')]);b=self.arm('b',[('a','bad')])
        with self.assertRaisesRegex(ValueError,'both required'):audit(self.suite,sha(SCORER.encode()),a,b)
    def test_wrong_loop_identity(self):
        a=self.arm('a',[('a','fixture-ok')]);b=self.arm('b',[('a','bad')],loop={'adapter_sha256':'9'*64,'depth':2,'config_sha256':'b'*64})
        with self.assertRaisesRegex(ValueError,'loop adapter'):self.run_audit(a,b)
    def test_engine_mismatch(self):
        a=self.arm('a',[('a','fixture-ok'),('b','bad'),('c','bad')])
        b=self.arm('b',[('a','bad'),('b','fixture-ok'),('c','fixture-ok')],engine_sha256='d'*64)
        r=self.run_audit(a,b)
        self.assertEqual(r['protocol_differences'],['engine_sha256'])
        self.assertIsNone(r['comparison']['exact_p_two_sided'])
    def test_nonfinite_json_number(self):
        with self.assertRaisesRegex(ValueError,'nonfinite'):strict_json('{"x":1e400}')
    def test_wrong_anchor(self):
        a=self.arm('a',[('a','fixture-ok')],checkpoint={'checkpoint_sha256':'0'*64,'round2_steps':502})
        with self.assertRaisesRegex(ValueError,'Round2'):self.run_audit(a)
    def test_wrong_suite(self):
        a=self.arm('a',[('a','fixture-ok')],answer_key_hash='0'*64)
        with self.assertRaisesRegex(ValueError,'frozen suite'):self.run_audit(a)
    def test_duplicate_response(self):
        a=self.arm('a',[('a','fixture-ok'),('a','bad')])
        with self.assertRaisesRegex(ValueError,'duplicate response'):self.run_audit(a)
    def test_nonmatching_prompt_length(self):
        a=self.arm('a',[('a','fixture-ok')],prompt_lengths={'a':6,'b':5,'c':5})
        with self.assertRaisesRegex(ValueError,'prompt length'):self.run_audit(a)
    def test_score_cannot_mark_absent_correct(self):
        with self.assertRaisesRegex(ValueError,'completion'):
            summarize_score({'items':[{'id':'a','completed':False,'pass':True}]},{},{'a'})
    def test_duplicate_json(self):
        with self.assertRaisesRegex(ValueError,'duplicate'):strict_json('{"a":1,"a":2}')
    def test_no_completion_and_ci(self):
        a=self.arm('a',[]);b=self.arm('b',[('a','bad')]);r=self.run_audit(a,b)
        self.assertIsNone(r['baseline']['wilson95_descriptive'])
        self.assertIsNone(r['comparison']['accuracy_delta_common'])
        lo,hi=wilson(19,20);self.assertAlmostEqual(lo,.763869,places=5);self.assertAlmostEqual(hi,.991119,places=5)
    def test_exact_pair_sign(self):
        ids=set('abcd')
        a={i:{'completed':True,'pass':False} for i in ids}
        b={i:{'completed':True,'pass':True} for i in ids}
        self.assertEqual(paired(a,b,ids)[0]['exact_p_two_sided'],.125)
    def test_bad_timing(self):
        self.assertIsNone(timing([{'tokens':2,'wall_s':1,'decode_s':2}]))
        self.assertIsNone(timing([{'tokens':2,'wall_s':float('nan'),'decode_s':1}]))

if __name__=='__main__':unittest.main()
