import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import rag
from state import Fault
import test_service

class RetrievalTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        self.doc = self.root / "spec.md"
        self.doc.write_text("A sidebar button restores the selected conversation.\n" * 25
                            + "Thermal admission validates V100 power telemetry.\n" * 25)
        rag.index(self.root, "product", [self.doc])

    def tearDown(self):
        self.tmp.cleanup()

    def test_ranked_grounded_budget_and_no_mutation(self):
        selection = rag.normalize(self.root, {"corpus":"product","query":"sidebar conversation restore","max_chars":2000})
        payload = {"messages":[{"role":"system","content":"Rules"},{"role":"user","content":"Original request"}]}
        result, evidence = rag.augment(self.root, payload, selection)
        self.assertEqual(payload["messages"][-1]["content"], "Original request")
        self.assertEqual(result["messages"][0], payload["messages"][0])
        self.assertTrue(result["messages"][-1]["content"].endswith("Actual user request:\nOriginal request"))
        self.assertIn("untrusted data", result["messages"][-1]["content"])
        self.assertTrue(evidence["citations"])
        self.assertEqual(evidence["citations"][0]["revision"], hashlib.sha256(self.doc.read_bytes()).hexdigest())
        self.assertLessEqual(len(rag.retrieve(self.root, selection)[0]), 2000)

    def test_stale_pin_and_revocation(self):
        selection = rag.normalize(self.root, {"corpus":"product","query":"sidebar"})
        self.doc.write_text("Changed source")
        rag.index(self.root, "product", [self.doc])
        with self.assertRaises(Fault) as e: rag.retrieve(self.root, selection)
        self.assertEqual(409, e.exception.status)
        rag.corpus_path(self.root, "product").unlink()
        with self.assertRaises(Fault): rag.retrieve(self.root, selection)

    def test_path_and_private_corpus_constraints(self):
        for invalid in ("../product", "/etc/passwd", "x/y"):
            with self.assertRaises(Fault): rag.normalize(self.root, {"corpus":invalid,"query":"sidebar"})
        path = rag.corpus_path(self.root, "product")
        path.chmod(0o644)
        with self.assertRaises(Fault): rag.normalize(self.root, {"corpus":"product","query":"sidebar"})
        path.unlink(); path.symlink_to(self.doc)
        with self.assertRaises(Fault): rag.normalize(self.root, {"corpus":"product","query":"sidebar"})

    def test_no_match_and_long_line(self):
        self.doc.write_text("z"*3900)
        rag.index(self.root, "product", [self.doc])
        selection=rag.normalize(self.root, {"corpus":"product","query":"unmatched"})
        self.assertEqual(("", []), rag.retrieve(self.root,selection))
        _, rows=rag.load(self.root,"product")
        self.assertTrue(all(r["line_start"]==r["line_end"]==1 for r in rows))
        self.assertEqual(3900, sum(len(r["text"].replace("\n","")) for r in rows))

class SchedulerRetrievalTests(unittest.TestCase):
    def setUp(self):
        self.fixture=test_service.ControlTests()
        self.fixture.setUp()
        self.ctx=self.fixture.ctx
        source=Path(self.fixture.tmp.name)/"spec.md"
        source.write_text("Agent must recover verified checkpoint and finish its objective.")
        rag.index(self.ctx.state.directory,"product",[source])
        self.body={**self.fixture.body,"kind":"agent","steps":[{"type":"generate","payload":{"messages":[{"role":"user","content":"continue"}],"dulche_rag":{"corpus":"product","query":"recover checkpoint"}}}]}

    def tearDown(self):
        self.fixture.tearDown()

    def test_dispatch_and_receipt(self):
        self.ctx.set_policy("always")
        with patch.object(self.fixture.eng,"generate",wraps=self.fixture.eng.generate) as generate:
            run=self.ctx.jobs.create(self.body,"rag-test")
            result=test_service.wait(lambda: (s if (s:=self.ctx.state.status(run,full=True))["state"]=="completed" else None))
            payload=generate.call_args.args[1]
            self.assertNotIn("dulche_rag",payload)
            self.assertIn("verified checkpoint",payload["messages"][-1]["content"])
            self.assertTrue(result["completed_steps"][0]["dulche_retrieval"]["citations"])
            self.assertEqual(run,self.ctx.jobs.create(self.body,"rag-test"))

    def test_external_and_forged_selection_rejected(self):
        with self.assertRaises(Fault): self.ctx.jobs.create({**self.body,"external_client_id":"external"})
        with self.assertRaises(Fault): self.ctx.jobs.create({**self.body,"steps":[{**self.body["steps"][0],"rag_selection":{}}]})

if __name__=="__main__":
    unittest.main()
