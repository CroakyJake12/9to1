"""CPU fixtures for the live qualifier; these tests do not qualify a real model."""
import contextlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time
import unittest
from unittest.mock import patch

import qualify_live_harness as q
from recipe_inputs import sealed_execution
from swarm_recipe_grants import recipe_digest


class LiveHarnessFixtureTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.root=Path(self.temp.name)/"qualification"
        self.pin=q.prepare(self.root,"fixture-model")
        self.manifest=q.load_manifest(self.pin["path"],self.pin["sha256"])

    def tearDown(self):
        self.temp.cleanup()

    def recipe(self,case,operation):
        return next(r for r in self.manifest["recipes"].values() if r["argv"][-1]==operation and
                    r["argv"][-3]==case)

    @contextlib.contextmanager
    def child(self,case,operation,*,sealed=True):
        recipe=self.recipe(case,operation)
        log=self.root/case/(operation+"-test.log")
        with log.open("xb") as output:
            with sealed_execution(recipe) if sealed else contextlib.nullcontext(None) as execution:
                options={k:execution[k] for k in ("executable","pass_fds")} if execution else {}
                process=subprocess.Popen(recipe["argv"],cwd=recipe["cwd"],start_new_session=True,
                                         stdout=output,stderr=subprocess.STDOUT,**options)
        process.fixture_log=log
        try:
            yield process
        finally:
            if process.poll() is None:process.terminate()
            process.wait(timeout=5)

    def finish(self,process):
        process.wait(timeout=5)
        return process.fixture_log.read_text()

    def wait_marker(self):
        path=self.root/"worker-termination"/"worker.json"
        finish=time.monotonic()+5
        while time.monotonic()<finish:
            if path.exists():return json.loads(path.read_text())
            time.sleep(.02)
        self.fail("Actual sealed worker did not publish its marker")

    def status(self,case):
        request=json.loads(json.dumps(self.manifest["requests"][case]))
        request["kind"]="agent"
        for step in request["steps"]:
            if step["type"]=="generate":
                step["payload"]["adapter_binding_id"]=""
            else:
                step["recipe_hash"]=recipe_digest(self.manifest["recipes"][step["name"]])
                for alternative in step.get("alternatives",[]):
                    alternative["recipe_hash"]=recipe_digest(self.manifest["recipes"][alternative["name"]])
        return {"id":"a"*32,"state":"running","step":1,"reason":"recipe dispatched","created":time.time(),
                "request":request}

    def dispatch(self,case,operation,log):
        name=next(n for n,r in self.manifest["recipes"].items() if r==self.recipe(case,operation))
        return {"recipe":name,"hash":recipe_digest(self.manifest["recipes"][name]),"log":str(log),
                "execution":"sealed-memfd-script-v1","executable_sha256":self.manifest["worker"]["sha256"]}

    def waiting_get(self,process,*,log=None):
        def get(_socket,path):
            if "/events?" in path:
                return {"items":[{"seq":1,"kind":"dispatch",
                                  "data":self.dispatch("worker-termination","wait",log or process.fixture_log)}]}
            return self.status("worker-termination")
        return get

    def test_prepare_has_no_process_or_live_registry_effect(self):
        self.assertEqual(len(self.manifest["recipes"]),6)
        self.assertEqual(list(self.root.glob("*/receipt.json")),[])
        self.assertTrue(all(r["input_pins"]==[self.manifest["worker"]] for r in self.manifest["recipes"].values()))
        self.assertEqual(self.root.stat().st_mode&0o777,0o700)

    def test_unsupported_operation_cannot_write_outside_case(self):
        with self.assertRaisesRegex(ValueError,"Unsupported case operation"):
            q.worker(str(self.root),self.manifest["nonce"],"tool-failure","../outside")
        self.assertFalse((self.root/"outside-dispatch.json").exists())
        self.assertEqual(list((self.root/"tool-failure").iterdir()),[])

    def test_real_missing_dependency_then_sealed_alternative(self):
        with self.child("tool-failure","fail") as process:
            output=self.finish(process)
            self.assertNotEqual(process.returncode,0)
            self.assertIn("ModuleNotFoundError",output)
        with self.child("tool-failure","recover") as process:
            output=self.finish(process)
            self.assertEqual(process.returncode,0,output)
            self.assertTrue(json.loads(output)["completed"])

    def test_pidfd_terminates_only_exact_waiting_fixture_and_alternative_runs(self):
        with self.child("worker-termination","wait") as process:
            marker=self.wait_marker()
            self.assertEqual(marker["pid"],process.pid)
            with patch.object(q,"get",side_effect=self.waiting_get(process)):
                result=q.terminate(self.manifest,"worker-termination","a"*32,"fixture-socket")
            self.finish(process)
            self.assertEqual(process.returncode,-15)
            self.assertEqual(json.loads(Path(result["path"]).read_text())["mechanism"],"pidfd")
        with self.child("worker-termination","recover") as process:
            output=self.finish(process)
            self.assertEqual(process.returncode,0,output)
            self.assertTrue(json.loads(output)["completed"])

    def test_wrong_run_does_not_signal_actual_fixture(self):
        with self.child("worker-termination","wait") as process:
            self.wait_marker()
            with patch.object(q,"get",side_effect=self.waiting_get(process)):
                with self.assertRaisesRegex(ValueError,"does not belong"):
                    q.terminate(self.manifest,"worker-termination","b"*32,"fixture-socket")
            self.assertIsNone(process.poll())

    def test_another_runs_dispatch_log_does_not_authorize_signal(self):
        with self.child("worker-termination","wait") as process:
            self.wait_marker()
            other=self.root/"another-run.log";other.write_text("")
            with patch.object(q,"get",side_effect=self.waiting_get(process,log=other)):
                with self.assertRaisesRegex(ValueError,"another run"):
                    q.terminate(self.manifest,"worker-termination","a"*32,"fixture-socket")
            self.assertIsNone(process.poll())

    def test_unsealed_process_is_not_signalled(self):
        with self.child("worker-termination","wait",sealed=False) as process:
            self.wait_marker()
            with patch.object(q,"get",side_effect=self.waiting_get(process)):
                with self.assertRaisesRegex(ValueError,"sealed interpreter"):
                    q.terminate(self.manifest,"worker-termination","a"*32,"fixture-socket")
            self.assertIsNone(process.poll())

    def test_live_prior_worker_prevents_false_recovery(self):
        with self.child("worker-termination","wait") as process:
            self.wait_marker()
            with self.child("worker-termination","recover") as fallback:
                output=self.finish(fallback)
                self.assertNotEqual(fallback.returncode,0)
                self.assertIn("Original fixture process still exists",output)
            self.assertIsNone(process.poll())
            self.assertFalse((self.root/"worker-termination"/"receipt.json").exists())

    def test_changed_manifest_fails_before_runtime_observation(self):
        path=Path(self.pin["path"])
        path.chmod(0o600);path.write_text("{}")
        with self.assertRaisesRegex(ValueError,"input changed"):
            q.load_manifest(str(path),self.pin["sha256"])

    def test_changed_generation_or_policy_cannot_qualify_another_request(self):
        status=self.status("tool-failure")
        status["request"]["steps"][0]["payload"]["max_tokens"]=100
        with patch.object(q,"get",return_value=status):
            with self.assertRaisesRegex(ValueError,"Exact admitted"):
                q.observed(self.manifest,"tool-failure","a"*32,"fixture-socket")
        status=self.status("tool-failure")
        status["request"]["recovery"]["max_retries"]=8
        with patch.object(q,"get",return_value=status):
            with self.assertRaisesRegex(ValueError,"recovery policy"):
                q.observed(self.manifest,"tool-failure","a"*32,"fixture-socket")

    def test_verify_requires_sealed_dispatch_and_actual_completed_checkpoint_restart(self):
        case="checkpoint-restart"
        with self.child(case,"fail") as process:
            self.finish(process);self.assertNotEqual(process.returncode,0)
            initial=self.dispatch(case,"fail",process.fixture_log)
        with self.child(case,"recover") as process:
            self.finish(process);self.assertEqual(process.returncode,0)
            final=self.dispatch(case,"recover",process.fixture_log)
        receipt={k:v for k,v in final.items() if k!="hash"};receipt["exit_code"]=0
        status={**self.status(case),"state":"completed","step":2,
                "completed_steps":[{"choices":[{"finish_reason":"stop","message":{"content":"CHECKPOINT_CHECKPOINT_RESTART"}}]},receipt]}
        events=[{"seq":1,"kind":"generation_start","data":{}},
                {"seq":2,"kind":"dispatch","data":initial},
                {"seq":3,"kind":"retry_scheduled","data":{"strategy":1}},
                {"seq":4,"kind":"restart_recovery","data":{"state":"queued","from_step":1}},
                {"seq":5,"kind":"dispatch","data":final}]
        def get(_socket,path):
            if "/events?" not in path:return status
            return {"items":events if path.endswith("after=0") else []}
        with patch.object(q,"get",side_effect=get):
            events[4]["data"]["execution"]="unsealed"
            with self.assertRaisesRegex(ValueError,"reviewed sealed"):
                q.verify(self.manifest,case,"a"*32,"fixture-socket")
            events[4]["data"]["execution"]="sealed-memfd-script-v1"
            events[3]["data"]["from_step"]=0
            with self.assertRaisesRegex(ValueError,"completed-checkpoint"):
                q.verify(self.manifest,case,"a"*32,"fixture-socket")
            events[3]["data"]["from_step"]=1
            pin=q.verify(self.manifest,case,"a"*32,"fixture-socket")
            self.assertTrue(json.loads(Path(pin["path"]).read_text())["qualified"])


if __name__=="__main__":
    unittest.main()
