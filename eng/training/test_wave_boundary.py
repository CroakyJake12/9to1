import hashlib
import json
import tempfile
import unittest
from pathlib import Path
from wave_boundary import (WavePlan, SEED_STEP, SEED_SHA, FROZEN_MANIFEST, STOP_UTC,
                           read_pinned, verified_receipt, select_resume, release_receipt)

H=lambda x: hashlib.sha256(x).hexdigest()
class BoundaryTests(unittest.TestCase):
    def setUp(self):
        self.tmp=tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root=Path(self.tmp.name).resolve()
        self.manifest=self.root/"manifest.json"
        self.manifest.write_bytes(b'{"synthetic_test":true}')
        self.req=self.root/"request.json"
        self.req.write_text(json.dumps({"dataset":{"manifest":{"path":str(self.manifest),"sha256":H(self.manifest.read_bytes())}},"profile_record_sha256":"a"*64,"settings":{"target_updates":5}}))
        self.plan=WavePlan(H(self.req.read_bytes()),H(self.manifest.read_bytes()),"a"*64,5,507,STOP_UTC)
        self.payload=self.root/"payload"
        self.payload.write_bytes(b"synthetic checkpoint fixture")
        self.receipt={"path":str(self.payload),"sha256":H(self.payload.read_bytes()),"steps":505,"wave_plan_sha256":self.plan.sha,"request_sha256":self.plan.request_sha,"dataset_manifest_sha256":self.plan.manifest_sha}
        self.status={"phase":"paused","steps":505,"checkpoint":{k:self.receipt[k] for k in ("path","sha256","steps")}}
    def test_fixed_target_survives_resume(self):
        self.assertEqual(self.plan.next_update(505),506)
        self.assertIsNone(self.plan.next_update(507))
        with self.assertRaises(ValueError):self.plan.next_update(508)
    def test_old_manifest_rejected(self):
        with self.assertRaises(ValueError): WavePlan("b"*64,FROZEN_MANIFEST,"a"*64,5,507,STOP_UTC)
    def test_overrun_rejected(self):
        for count,target,stop in [(5,508,STOP_UTC),(5,507,STOP_UTC+1),(True,503,STOP_UTC)]:
            with self.subTest(target=target,stop=stop),self.assertRaises(ValueError):WavePlan("b"*64,"c"*64,"a"*64,count,target,stop)
    def test_request_pins(self):
        self.plan.verify_request(self.req)
        self.manifest.write_bytes(b"changed")
        with self.assertRaises(ValueError):self.plan.verify_request(self.req)
    def test_verified_resume(self):
        r=select_resume(plan=self.plan,latest_receipt=self.receipt,seed_receipt={},seed_root=self.root,wave_root=self.root)
        self.assertEqual(r["steps"],505)
    def test_no_fallback_bad_latest(self):
        with self.assertRaises(ValueError):select_resume(plan=self.plan,latest_receipt={},seed_receipt={},seed_root=self.root,wave_root=self.root)
    def test_missing_latest_requires_recovery(self):
        with self.assertRaisesRegex(ValueError,"recovery required"):select_resume(plan=self.plan,latest_receipt=None,seed_receipt={},seed_root=self.root,wave_root=self.root)
    def test_unstarted_cannot_have_latest(self):
        with self.assertRaisesRegex(ValueError,"unstarted wave"):select_resume(plan=self.plan,latest_receipt=self.receipt,seed_receipt={},seed_root=self.root,wave_root=self.root,unstarted=True)
    def test_wrong_wave(self):
        with self.assertRaises(ValueError):verified_receipt(dict(self.receipt,wave_plan_sha256="b"*64),allowed_root=self.root,plan=self.plan)
    def test_tamper(self):
        self.payload.write_bytes(b"tampered")
        with self.assertRaises(ValueError):verified_receipt(self.receipt,allowed_root=self.root,plan=self.plan)
    def test_symlink(self):
        link=self.root/"link";link.symlink_to(self.payload)
        with self.assertRaises(ValueError):verified_receipt(dict(self.receipt,path=str(link)),allowed_root=self.root,plan=self.plan)
    def test_fifo(self):
        import os
        f=self.root/"fifo";os.mkfifo(f)
        with self.assertRaises(ValueError):read_pinned(f,"b"*64,100)
    def test_release(self):
        result=release_receipt(plan=self.plan,latest_receipt=self.receipt,wave_root=self.root,terminal_status=self.status,exit_code=0,trainer_absent=True,allocation_released=True)
        self.assertEqual(result["sha256"],self.receipt["sha256"])
    def test_paused_process_not_release(self):
        for args in [(0,False,True),(0,True,False),(1,True,True)]:
            with self.subTest(args=args),self.assertRaises(ValueError):release_receipt(plan=self.plan,latest_receipt=self.receipt,wave_root=self.root,terminal_status=self.status,exit_code=args[0],trainer_absent=args[1],allocation_released=args[2])
    def test_terminal_status_must_match(self):
        with self.assertRaises(ValueError):release_receipt(plan=self.plan,latest_receipt=self.receipt,wave_root=self.root,terminal_status=dict(self.status,steps=504),exit_code=0,trainer_absent=True,allocation_released=True)
    def test_seed_identity(self):
        with self.assertRaises(ValueError):verified_receipt(self.receipt,allowed_root=self.root)
if __name__=="__main__":unittest.main()
