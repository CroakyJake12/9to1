import hashlib
import json
import os
import sys
import subprocess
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

    def test_expected_pin_rejects_silent_repinning(self):
        request = {"corpus": "product", "query": "sidebar"}
        pin = rag.normalize(self.root, request)["pin"]
        self.assertEqual(pin, rag.normalize(self.root, {**request, "expected_pin": pin})["pin"])
        for malformed in (None, 123, "", "a" * 63, "G" * 64):
            with self.subTest(pin=malformed), self.assertRaises(Fault) as error:
                rag.normalize(self.root, {**request, "expected_pin": malformed})
            self.assertEqual(400, error.exception.status)
        self.doc.write_text("Replacement content")
        rag.index(self.root, "product", [self.doc])
        with self.assertRaises(Fault) as error:
            rag.normalize(self.root, {**request, "expected_pin": pin})
        self.assertEqual(409, error.exception.status)
        self.assertNotEqual(pin, rag.normalize(self.root, request)["pin"])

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

    def test_catalog_reports_pins_without_excerpts_or_unsafe_entries(self):
        expected = rag.normalize(self.root, {"corpus": "product", "query": "sidebar"})["pin"]
        self.assertEqual({"corpora": [], "unavailable": []}, rag.catalog(self.root / "empty"))
        rag.index(self.root, "second", [self.doc])
        root = self.root / "rag"
        (root / "bad.json").write_text("invalid")
        (root / "bad.json").chmod(0o600)
        (root / "link.json").symlink_to(root / "product.json")
        (root / "Invalid.json").write_text("ignored")
        result = rag.catalog(self.root)
        self.assertEqual(["product", "second"], [r["corpus"] for r in result["corpora"]])
        self.assertEqual(expected, result["corpora"][0]["pin"])
        self.assertEqual(1, result["corpora"][0]["sources"])
        self.assertEqual("text", result["corpora"][0]["kind"])
        self.assertEqual(["bad", "link"], [r["corpus"] for r in result["unavailable"]])
        self.assertNotIn("sidebar", json.dumps(result))
        self.assertNotIn(str(self.root), json.dumps(result))
        with patch.object(rag, "MAX_CATALOG_ENTRIES", 2), self.assertRaises(Fault) as error:
            rag.catalog(self.root)
        self.assertEqual(413, error.exception.status)
        root.chmod(0o755)
        with self.assertRaises(Fault) as error:
            rag.catalog(self.root)
        self.assertEqual(403, error.exception.status)

    def test_read_and_catalog_reject_symlink_directory(self):
        root = self.root / "rag"
        moved = self.root / "moved"
        root.rename(moved)
        root.symlink_to(moved, target_is_directory=True)
        for action in (lambda: rag.load(self.root, "product"),
                       lambda: rag.catalog(self.root)):
            with self.assertRaises(Fault) as error:
                action()
            self.assertEqual(403, error.exception.status)

    def test_read_stays_bound_to_validated_directory(self):
        root = self.root / "rag"
        moved = self.root / "moved"
        expected = rag.load(self.root, "product")
        real_open = os.open
        def replace_before_child(name, flags, *args, **kwargs):
            if name == "product.json" and "dir_fd" in kwargs and root.exists():
                root.rename(moved)
                root.mkdir(mode=0o700)
                (root / "product.json").write_text("replacement")
            return real_open(name, flags, *args, **kwargs)
        with patch.object(rag.os, "open", side_effect=replace_before_child):
            self.assertEqual(expected, rag.load(self.root, "product"))

    def test_index_refuses_directory_swap_before_publication(self):
        root = self.root / "rag"
        moved = self.root / "moved"
        expected = (root / "product.json").read_bytes()
        self.doc.write_text("new content")
        real_fsync = os.fsync
        def replace_after_flush(fd):
            real_fsync(fd)
            if not moved.exists():
                root.rename(moved)
                root.mkdir(mode=0o700)
        with patch.object(rag.os, "fsync", side_effect=replace_after_flush):
            with self.assertRaises(Fault) as error:
                rag.index(self.root, "product", [self.doc])
        self.assertEqual(409, error.exception.status)
        self.assertEqual(expected, (moved / "product.json").read_bytes())
        self.assertEqual(["product.json"], [p.name for p in moved.iterdir()])
        self.assertEqual([], list(root.iterdir()))

    def test_file_import_refuses_fifo_and_symlink_without_replacing_index(self):
        expected = rag.load(self.root, "product")
        fifo = self.root / "fifo.md"
        os.mkfifo(fifo)
        link = self.root / "link.md"
        link.symlink_to(self.doc)
        for path in (fifo, link):
            with self.assertRaises(Fault) as error:
                rag.index(self.root, "product", [path])
            self.assertEqual(400, error.exception.status)
            self.assertEqual(expected, rag.load(self.root, "product"))

    def test_malformed_line_coordinates_are_not_accepted(self):
        path = rag.corpus_path(self.root, "product")
        data = json.loads(path.read_bytes())
        for invalid in (True, 1.5, "1"):
            data["chunks"][0]["line_start"] = invalid
            path.write_text(json.dumps(data))
            with self.assertRaises(Fault) as error:
                rag.load(self.root, "product")
            self.assertEqual(422, error.exception.status)

    def test_reference_order_is_identical_across_hash_seeds(self):
        self.doc.write_text(" ".join("alpha bravo charlie delta echo foxtrot golf hotel".split()) + "\n"
                            + ("padding " * 170) + "\n"
                            + "hotel golf foxtrot echo delta charlie bravo alpha")
        rag.index(self.root, "product", [self.doc])
        command = [sys.executable, "-B", "-c",
                   "import json,sys,rag; s=rag.normalize(sys.argv[1], "
                   "{'corpus':'product','query':'alpha bravo charlie delta echo foxtrot golf hotel'}); "
                   "print(json.dumps(rag.retrieve(sys.argv[1],s)))", str(self.root)]
        # The strict qualification runner is invoked from the repository root.
        # Bind the child import to this exact service source, not the caller's
        # working directory or an unrelated PYTHONPATH installation.
        env = {k: v for k, v in os.environ.items() if k != "PYTHONPATH"}
        outputs = [subprocess.check_output(
            command, cwd=Path(__file__).resolve().parent, timeout=15,
            env={**env, "PYTHONHASHSEED": str(seed)})
            for seed in (1, 2, 3, 4, 99)]
        self.assertTrue(json.loads(outputs[0])[1])
        self.assertTrue(all(value == outputs[0] for value in outputs))

    def test_no_match_and_long_line(self):
        self.doc.write_text("z"*3900)
        rag.index(self.root, "product", [self.doc])
        selection=rag.normalize(self.root, {"corpus":"product","query":"unmatched"})
        self.assertEqual(("", []), rag.retrieve(self.root,selection))
        _, rows=rag.load(self.root,"product")
        self.assertTrue(all(r["line_start"]==r["line_end"]==1 for r in rows))
        self.assertEqual(3900, sum(len(r["text"].replace("\n","")) for r in rows))

class RepositoryRetrievalTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        self.repo = self.root / "repo"
        self.repo.mkdir()
        self.state = self.root / "state"
        self.git("init", "-q")
        for folder, source in (("engine", "Thermal power admission"),
                               ("ui", "Sidebar conversation restoration")):
            (self.repo / folder).mkdir()
            (self.repo / folder / "common.py").write_text(source)
        (self.repo / "link.py").symlink_to("engine/common.py")
        (self.repo / "binary.py").write_bytes(b"abc\0def")
        (self.repo / "bad.py").write_bytes(b"\xff")
        (self.repo / "large.py").write_text("large " * 200)
        self.git("add", ".")
        self.git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                 "commit", "-qm", "fixture")
        self.rev = self.git("rev-parse", "HEAD")

    def tearDown(self):
        self.tmp.cleanup()

    def git(self, *args):
        return subprocess.check_output(["git", "-C", str(self.repo), *args],
                                       text=True).strip()

    def test_exact_commit_and_distinct_relative_sources(self):
        (self.repo / "engine/common.py").write_text("Uncommitted modification")
        (self.repo / "ui/common.py").unlink()
        rag.index_git(self.state, "code", self.repo, self.rev,
                      ["engine/common.py", "ui/common.py"])
        _, rows = rag.load(self.state, "code")
        self.assertEqual({"engine/common.py", "ui/common.py"}, {r["source"] for r in rows})
        self.assertIn("Thermal power admission", rows[0]["text"])
        self.assertEqual("git:" + self.rev + ":" + self.git("rev-parse", self.rev + ":engine/common.py"),
                         rows[0]["revision"])
        request = rag.normalize(self.state, {"corpus":"code", "query":"sidebar conversation"})
        context, refs = rag.retrieve(self.state, request)
        self.assertEqual("ui/common.py", refs[0]["source"])
        self.assertIn("Sidebar conversation restoration", context)

    def test_reject_paths_non_commit_and_symlinks_without_replacing_corpus(self):
        rag.index_git(self.state, "code", self.repo, self.rev, ["engine/common.py"])
        old = rag.corpus_path(self.state, "code").read_bytes()
        (self.repo / "untracked.py").write_text("Untracked")
        for paths in (["../engine/common.py"], ["/tmp/test.py"], ["*.py"],
                      ["link.py"], ["untracked.py"], ["engine"],
                      ["engine/common.py", "engine/common.py"],
                      ["engine/common.py", "binary.py"], ["bad.py"],
                      ["engine/../ui/common.py"], [".git/config"]):
            with self.subTest(paths=paths), self.assertRaises(Fault):
                rag.index_git(self.state, "code", self.repo, self.rev, paths)
            self.assertEqual(old, rag.corpus_path(self.state, "code").read_bytes())
        for revision in ("HEAD", self.rev[:8], self.git("rev-parse", self.rev + "^{tree}")):
            with self.assertRaises(Fault):
                rag.index_git(self.state, "code", self.repo, revision, ["engine/common.py"])
        with self.assertRaises(Fault):
            rag.index_git(self.state, "code", self.repo / "engine", self.rev, ["common.py"])
        self.assertEqual(old, rag.corpus_path(self.state, "code").read_bytes())

    def test_cumulative_budget_preserves_original_index(self):
        rag.index_git(self.state, "code", self.repo, self.rev, ["engine/common.py"])
        path = rag.corpus_path(self.state, "code")
        old = path.read_bytes()
        with patch.object(rag, "MAX_BYTES", 40), self.assertRaises(Fault) as error:
            rag.index_git(self.state, "code", self.repo, self.rev,
                          ["engine/common.py", "ui/common.py"])
        self.assertEqual(413, error.exception.status)
        self.assertEqual(old, path.read_bytes())
        with patch.object(rag, "MAX_BYTES", 100), self.assertRaises(Fault) as error:
            rag.index_git(self.state, "code", self.repo, self.rev, ["large.py"])
        self.assertEqual(413, error.exception.status)
        self.assertEqual(old, path.read_bytes())

    def test_code_identifier_components_rank_without_changing_text_corpora(self):
        (self.repo / "engine/common.py").write_text("def restoreGPUContext(): pass")
        (self.repo / "ui/common.py").write_text("class SidebarConversation: pass")
        self.git("add", "engine/common.py", "ui/common.py")
        self.git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                 "commit", "-qm", "code identifiers")
        rag.index_git(self.state, "code", self.repo, self.git("rev-parse", "HEAD"),
                      ["engine/common.py", "ui/common.py"])
        for query in ("restore gpu context", "restoreGPUContext", "gpu context"):
            selection = rag.normalize(self.state, {"corpus": "code", "query": query})
            context, refs = rag.retrieve(self.state, selection)
            self.assertEqual("engine/common.py", refs[0]["source"])
            self.assertIn("restoreGPUContext", context)
        selection = rag.normalize(self.state, {"corpus": "code", "query": "sidebar conversation"})
        self.assertEqual("ui/common.py", rag.retrieve(self.state, selection)[1][0]["source"])
        rag.index(self.state, "plain", [self._plain_identifier_fixture()])
        selection = rag.normalize(self.state, {"corpus": "plain", "query": "gpu context"})
        self.assertEqual(("", []), rag.retrieve(self.state, selection))

    def _plain_identifier_fixture(self):
        file = self.root / "plain.txt"
        file.write_text("restoreGPUContext")
        return file

    def test_code_identifiers_keep_whole_spelling_and_existing_components(self):
        cases = {
            "normalize_path": ["normalize_path", "normalize", "path"],
            "restoreGPU_context": ["restoregpu_context", "restoregpu", "restore", "gpu", "context"],
            "restoreGPUContext": ["restoregpucontext", "restore", "gpu", "context"],
            "HTTPServer_parseJSON": ["httpserver_parsejson", "httpserver", "http", "server",
                                     "parsejson", "parse", "json"],
            "SidebarConversation": ["sidebarconversation", "sidebar", "conversation"],
            "__normalize_path__": ["__normalize_path__", "normalize", "path"],
            "___": [],
        }
        for value, expected in cases.items():
            with self.subTest(identifier=value):
                self.assertEqual(expected, rag.code_terms(value))
        self.assertEqual(["normalize", "path"], rag.terms("normalize_path"))

    def _exact_identifier_corpus(self):
        sources = {"implementation.py": "def normalize_path(value):\n    return value\n",
                   "unrelated.py": "# normalize path\n" * 8}
        for name, content in sources.items():
            (self.repo / name).write_text(content)
        self.git("add", *sources)
        self.git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                 "commit", "-qm", "exact identifier retrieval")
        revision = self.git("rev-parse", "HEAD")
        rag.index_git(self.state, "code", self.repo, revision, list(sources))
        return revision, sources

    def test_exact_identifier_ranks_above_repeated_components_only_in_code(self):
        revision, sources = self._exact_identifier_corpus()
        index_before = rag.corpus_path(self.state, "code").read_bytes()
        for query in ("normalize_path", "NORMALIZE_PATH"):
            with self.subTest(query=query):
                selection = rag.normalize(self.state, {"corpus": "code", "query": query,
                                                       "top_k": 1, "max_chars": 1200})
                context, citations = rag.retrieve(self.state, selection)
                self.assertEqual(1, len(citations))
                self.assertEqual("implementation.py", citations[0]["source"])
                self.assertIn("def normalize_path(value)", context)
                self.assertEqual("git:" + revision + ":" + self.git(
                    "rev-parse", revision + ":implementation.py"), citations[0]["revision"])
                self.assertEqual((1, 2), (citations[0]["line_start"], citations[0]["line_end"]))
                self.assertEqual(hashlib.sha256(sources["implementation.py"].strip().encode()).hexdigest(),
                                 citations[0]["sha256"])
                self.assertLessEqual(len(context), selection["max_chars"])
        components = rag.normalize(self.state, {"corpus": "code", "query": "normalize path", "top_k": 1})
        self.assertEqual("unrelated.py", rag.retrieve(self.state, components)[1][0]["source"])
        self.assertEqual(index_before, rag.corpus_path(self.state, "code").read_bytes())

        files = []
        for name, content in sources.items():
            file = self.root / Path(name).with_suffix(".txt")
            file.write_text(content)
            files.append(file)
        rag.index(self.state, "plain", files)
        selection = rag.normalize(self.state, {"corpus": "plain", "query": "normalize_path", "top_k": 1})
        self.assertEqual("unrelated.txt", rag.retrieve(self.state, selection)[1][0]["source"])

    def test_git_identifier_references_are_identical_across_hash_seeds(self):
        self._exact_identifier_corpus()
        selection = rag.normalize(self.state, {"corpus": "code", "query": "normalize_path", "top_k": 2})
        command = [sys.executable, "-B", "-c",
                   "import json,sys,rag; print(json.dumps(rag.retrieve(sys.argv[1],json.loads(sys.argv[2]))))",
                   str(self.state), json.dumps(selection)]
        env = {k: v for k, v in os.environ.items() if k != "PYTHONPATH"}
        outputs = [subprocess.check_output(
            command, cwd=Path(__file__).resolve().parent, timeout=15,
            env={**env, "PYTHONHASHSEED": str(seed)})
            for seed in (1, 2, 3, 4, 99)]
        context, citations = json.loads(outputs[0])
        self.assertIn("normalize_path", context)
        self.assertEqual(["implementation.py", "unrelated.py"], [row["source"] for row in citations])
        self.assertTrue(all(value == outputs[0] for value in outputs))

    def test_new_commit_revokes_previous_selection(self):
        rag.index_git(self.state, "code", self.repo, self.rev, ["engine/common.py"])
        request = rag.normalize(self.state, {"corpus":"code", "query":"thermal"})
        (self.repo / "engine/common.py").write_text("New checkpoint policy")
        self.git("add", "engine/common.py")
        self.git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                 "commit", "-qm", "updated fixture")
        rag.index_git(self.state, "code", self.repo, self.git("rev-parse", "HEAD"),
                      ["engine/common.py"])
        with self.assertRaises(Fault) as error:
            rag.retrieve(self.state, request)
        self.assertEqual(409, error.exception.status)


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

