import copy, hashlib, json, math, struct, tempfile, unittest, zipfile
from pathlib import Path
import loop_parameter_audit as a

def native():
    shapes=((1,4),(1,4),(1,20480),(10240,1))
    chunks=[struct.pack("<f",0.001)*math.prod(s) for s in shapes]
    return a.HEADER.pack(b"Q45LOOP1",10240,4,1,2,a.ROUND2.encode())+b"".join(chunks),shapes,chunks

def encode(x):
    if isinstance(x,dict):
        if set(x)=={"tensor"}: return x
        return {"map":[[k,encode(v)] for k,v in x.items()]}
    if isinstance(x,list):return {"list":[encode(v) for v in x]}
    return x

class Tests(unittest.TestCase):
    def test_native(self):
        raw,_,_=native()
        groups,geom=a.unpack_native(raw)
        self.assertEqual(geom,(10240,4,1,2))
        self.assertEqual(len(groups["entry_a"][2]),20480)
    def test_native_bad(self):
        raw,_,_=native()
        for bad in (raw[:-1],raw+b"x",b"BADMAGIC"+raw[8:],raw[:24]+b"0"*64+raw[88:],raw[:-4]+struct.pack("<f",float("nan"))):
            with self.subTest(length=len(bad)),self.assertRaises(ValueError):a.unpack_native(bad)
    def test_json(self):
        for raw in ('{"a":1,"a":2}','{"x":NaN}'):
            with self.assertRaises(ValueError):a.strict_json(raw)
        with self.assertRaises(ValueError):a.decode_meta({"map":[["x",1],["x",2]]})
        self.assertEqual(a.decode_meta({"tuple":[1,2]}),(1,2))
    def test_stats(self):
        s=a.stats((1.,2.),(1.,0.),(0.,2.))
        self.assertEqual(s["changed_from_initial"],1)
        self.assertAlmostEqual(s["rms_delta_from_initial"],math.sqrt(2))
    def fixture(self,root, mismatch=False):
        raw,shapes,chunks=native()
        ad=root/"adapter.bin";ad.write_bytes(raw)
        ident={"round2_checkpoint_sha256":a.ROUND2,"round2_steps":502,
          "config":{"hidden_size":2560,"hc_count":4,"rank":1,"max_passes":2},
          "depth_schedule":[2],"optimizer":{"max_grad_norm":1.}}
        snap={"kind":"frozen-round2-loop-training","purpose":"real_training","failed":False,
              "identity":ident,"completed_updates":0,"sampler_cursor":0,
              "depth_updates":{"2":0},"update_seconds":[],
              "adapter":{k:{"tensor":i} for i,k in enumerate(a.NAMES)}}
        ck=root/"payload"
        with zipfile.ZipFile(ck,"w") as z:
            z.writestr("snapshot.json",json.dumps({"snapshot":encode(snap),"tensors":[
                {"dtype":"float32","shape":list(s),"bytes":len(b)} for s,b in zip(shapes,chunks)]}))
            for i,b in enumerate(chunks):
                z.writestr(f"tensors/{i:05d}.bin", bytes(len(b)) if mismatch and i==1 else b)
        pin=lambda p:{"path":str(p),"sha256":a.sha(p.read_bytes()),"size_bytes":p.stat().st_size}
        return {"schema":1,"path":str(ck),"checkpoint":pin(ck),"adapter":{**pin(ad),"round2_checkpoint_sha256":a.ROUND2},
          "completed_updates":0,"trained_depths":[],"identity_sha256":a.canonical_sha(ident)}
    def test_snapshot_parity(self):
        with tempfile.TemporaryDirectory() as d:
            r=self.fixture(Path(d));self.assertEqual(a.inspect_receipt(r)["step"],0)
    def test_snapshot_mismatch(self):
        with tempfile.TemporaryDirectory() as d:
            with self.assertRaisesRegex(ValueError,"export and snapshot"):a.inspect_receipt(self.fixture(Path(d),True))
    def test_receipt_mismatch(self):
        with tempfile.TemporaryDirectory() as d:
            r=self.fixture(Path(d))
            for key,val in (("completed_updates",1),("identity_sha256","0"*64),("trained_depths",[2])):
                bad={**r,key:val}
                with self.assertRaises(ValueError):a.inspect_receipt(bad)
            bad=copy.deepcopy(r);bad["adapter"]["sha256"]="0"*64
            with self.assertRaises(ValueError):a.inspect_receipt(bad)
    def test_history_empty_and_progress_mismatch(self):
        with tempfile.TemporaryDirectory() as d:
            root=Path(d); p=root/"000000.json";p.write_text(json.dumps(self.fixture(root)));log=root/"progress.jsonl";log.write_text("")
            self.assertEqual(a.audit([p],log)["updates"],0)
            log.write_text("{}\n")
            with self.assertRaisesRegex(ValueError,"history mismatch"):a.audit([p],log)
            with self.assertRaises(ValueError):a.audit([],log)

if __name__=="__main__":unittest.main()
