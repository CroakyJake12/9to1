import copy
import unittest

from games_geometry_receipt import ANCHORS, NOOP, REJECTED, RESIZE, validate_geometry_receipt


def fixture(names):
    cases = []
    for name in names:
        case = {"name": name, "passed": True}
        if name in RESIZE:
            case.update(proposalCount=0 if name in NOOP else 1, savedAndReopened=name not in NOOP)
        elif name in ANCHORS:
            case["savedAndReopened"] = True
        elif name in REJECTED:
            case["rejectedBeforeConfiguration"] = True
        cases.append(case)
    return {"status": "passed", "failures": [], "cases": cases}


class GamesGeometryReceiptTests(unittest.TestCase):
    def setUp(self):
        self.names = sorted(RESIZE | ANCHORS | REJECTED)
        self.receipt = fixture(self.names)

    def rejects(self, receipt, names=None):
        count, error = validate_geometry_receipt(receipt, self.names if names is None else names)
        self.assertIsInstance(count, int)
        self.assertIsInstance(error, str)

    def test_complete_existing_contract(self):
        self.assertEqual((20, None), validate_geometry_receipt(self.receipt, self.names))

    def test_malformed_shapes(self):
        for value in (None, [], False, {}, {"cases": None}, {"cases": {}}, {"cases": "abc"}):
            with self.subTest(value=value):
                self.rejects(value)
        for value in (None, 1, "case", [], False):
            receipt = copy.deepcopy(self.receipt)
            receipt["cases"][0] = value
            with self.subTest(value=value):
                self.rejects(receipt)

    def test_missing_duplicate_reordered_and_extra_cases(self):
        for operation in (lambda c: c.pop(), lambda c: c.append(c[0]), lambda c: c.reverse(), lambda c: c.__setitem__(1, c[0])):
            receipt = copy.deepcopy(self.receipt)
            operation(receipt["cases"])
            self.rejects(receipt)
        self.rejects(fixture(["top_left", "top_left"]), ["top_left", "top_left"])
        self.rejects(fixture([]), [])

    def test_unqualified_status_and_missing_failures(self):
        for key, value in (("status", "failed"), ("failures", ["error"]), ("failures", None)):
            receipt = copy.deepcopy(self.receipt)
            receipt[key] = value
            self.rejects(receipt)

    def test_every_case_requires_explicit_pass_and_its_own_witness(self):
        for i, case in enumerate(self.receipt["cases"]):
            for key in case.keys() - {"name"}:
                with self.subTest(name=case["name"], field=key):
                    receipt = copy.deepcopy(self.receipt)
                    del receipt["cases"][i][key]
                    self.rejects(receipt)

    def test_noop_and_positive_proposals_are_not_interchangeable(self):
        for name in RESIZE:
            for value in (True, False, "1", 2, -1, None, 1 if name in NOOP else 0):
                receipt = fixture([name])
                receipt["cases"][0]["proposalCount"] = value
                self.rejects(receipt, [name])
            receipt = fixture([name])
            receipt["cases"][0]["savedAndReopened"] = name in NOOP
            self.rejects(receipt, [name])

    def test_godot_numeric_proposal_representation(self):
        for name in RESIZE:
            receipt = fixture([name])
            receipt["cases"][0]["proposalCount"] = float(receipt["cases"][0]["proposalCount"])
            self.assertEqual((1, None), validate_geometry_receipt(receipt, [name]))

    def test_truthy_strings_and_unknown_cases_refused(self):
        for key in ("passed", "savedAndReopened"):
            receipt = fixture(["top_left"])
            receipt["cases"][0][key] = "true"
            self.rejects(receipt, ["top_left"])
        self.rejects(fixture(["future_case"]), ["future_case"])


if __name__ == "__main__":
    unittest.main()
