import unittest
import engine_placement as ep
from engine_profiles import PRIMARY, GPU_RTX
from swarm_placement import participant_placement, configured
from types import SimpleNamespace

class NativeVmEvidenceTests(unittest.TestCase):
    def fixture(self):
        vm = dict(schema='thunder.vm-experts/v1', model=PRIMARY, state='ready',
                  primary_uuid='GPU-6cc11d2c-f0b1-4c95-d8f6-bfc3832655c2',
                  guest_uuid='GPU-b15521a1-14ac-96c1-7166-44abeb5db769',
                  identity_verified=True, ownership_verified=True, guard_healthy=True,
                  model_sha256='a'*64, adapter_sha256='b'*64, guest_resident_bytes=10*2**30,
                  guest_experts=3500, guest_rows_completed=200, primary_rows_completed=400,
                  requests_completed=1, failed_requests=0)
        return dict(model=PRIMARY, arena_mib=46000, expert_cache_mib=3000, expert_slots=1300, vm_experts=vm)
    def test_live_execution_projects_both_devices(self):
        req = ep.configured_placement({'id':PRIMARY,'gpu':GPU_RTX})
        obs = ep.native_observation(req, PRIMARY, {'engine':self.fixture()})
        self.assertEqual(obs['kind'],'native_thunder_vm_experts')
        self.assertEqual(obs['physical_devices'],['rtx5080','v100'])
        self.assertEqual(obs['guest_expert_cache_mib'],10240)
        self.assertEqual(req['kind'],'native_strata_expert_cache')
        row = dict(id=PRIMARY, gpu=GPU_RTX, engine='Thunder / Strata', state='loaded', active_profile_id='p', placement_observation=obs)
        role = dict(model=PRIMARY, gpu=GPU_RTX, engine=row['engine'], profile='p')
        role['placement']=configured(row,role)
        view = participant_placement(SimpleNamespace(model=lambda _:row),role,'worker')
        self.assertEqual(view['observed']['guest_rows_completed'],200)
        self.assertEqual(view['observed']['kind'],'native_thunder_vm_experts')
    def test_unqualified_vm_is_never_presented_as_split(self):
        req = ep.configured_placement({'id':PRIMARY,'gpu':GPU_RTX})
        for k,v in [('guest_rows_completed',0),('primary_rows_completed',0),('requests_completed',0),('model','other'),('guard_healthy',False),('ownership_verified',False),('identity_verified',False),('guest_uuid','wrong'),('adapter_sha256','bad'),('guest_resident_bytes',17*2**30),('guest_experts',25000),('failed_requests',-1),('state','stopped')]:
            with self.subTest(key=k):
                engine=self.fixture(); engine['vm_experts'][k]=v
                obs=ep.native_observation(req,PRIMARY,{'engine':engine})
                self.assertEqual(obs['kind'],'native_strata_expert_cache')
                self.assertNotIn('guest_rows_completed',obs)
        engine=self.fixture(); engine.pop('vm_experts')
        self.assertEqual(ep.native_observation(req,PRIMARY,{'engine':engine})['kind'],'native_strata_expert_cache')
if __name__=='__main__': unittest.main()
