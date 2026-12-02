"""Deterministic NVML/driver fixtures plus real Linux PID custody; no GPU calls."""
import copy
import ctypes as C
import os
from pathlib import Path
import subprocess
import unittest
from unittest import mock

import gpu_process_utilization as gpu
import training_budget as budget

UUID = "GPU-11111111-2222-3333-4444-555555555555"
NOW = 1_800_000_000_000_000
ROWS = "# gpu pid type sm mem fb command\n0 20 C - 2 323 trainer\n0 30 G - 1 100 desktop\n"


def sample(pid=20, sm=40, timestamp=NOW-500_000):
    return dict(pid=pid, timeStamp=timestamp, smUtil=sm, memUtil=1, encUtil=0, decUtil=0)


def document(rows=None):
    rows = rows if rows is not None else [sample(), sample(30, 2)]
    return dict(schema=gpu.SCHEMA, uuid=UUID, library=gpu.LIBRARY, driver_version="580.100",
                sample_struct_bytes=32, started_epoch_us=NOW-100_000,
                since_epoch_us=NOW-100_000-gpu.WINDOW_US, finished_epoch_us=NOW-50_000,
                duration_ns=50_000_000, size_status=7, read_status=0,
                capacity=72, count=len(rows), samples=copy.deepcopy(rows))


def identity(pid, *, ticks=100, group="/user.slice/fixture", born=NOW-10_000_000):
    return dict(pid=pid, starttime_ticks=ticks, cgroup=group, uid=1000,
                device=42, inode=1000+pid, born_upper_epoch_us=born)


class Function:
    def __init__(self, call):
        self.call = call
    def __call__(self, *args):
        return self.call(*args)


class Library:
    def __init__(self, rows=None, *, size_status=7, read_status=0, capacity=72,
                 returned=None, observed_uuid=UUID):
        self.rows = rows if rows is not None else [sample(), sample(30, 2)]
        self.size_status, self.read_status = size_status, read_status
        self.capacity, self.returned = capacity, returned
        self.uuid, self.calls, self.shutdowns = observed_uuid, [], 0
        self.nvmlInit_v2 = Function(lambda: 0)
        self.nvmlShutdown = Function(self.shutdown)
        self.nvmlDeviceGetHandleByUUID = Function(self.handle)
        self.nvmlDeviceGetUUID = Function(self.get_uuid)
        self.nvmlSystemGetDriverVersion = Function(self.driver)
        self.nvmlDeviceGetProcessUtilization = Function(self.query)

    def shutdown(self):
        self.shutdowns += 1
        return 0

    def handle(self, uuid, pointer):
        self.calls.append(("handle", uuid))
        C.cast(pointer, C.POINTER(C.c_void_p))[0] = C.c_void_p(42)
        return 0

    def get_uuid(self, handle, buffer, length):
        buffer.value = self.uuid.encode()
        return 0

    def driver(self, buffer, length):
        buffer.value = b"580.100"
        return 0

    def query(self, handle, buffer, count, since):
        target = C.cast(count, C.POINTER(C.c_uint))
        self.calls.append(("query", since, buffer is None))
        if buffer is None:
            target[0] = self.capacity
            return self.size_status
        for index, row in enumerate(self.rows[:len(buffer)]):
            for key, value in row.items():
                setattr(buffer[index], key, value)
        target[0] = len(self.rows) if self.returned is None else self.returned
        return self.read_status


class NativeContractTests(unittest.TestCase):
    def probe(self, lib):
        return gpu.probe(UUID, library=lib,
                         wall=mock.Mock(side_effect=[(NOW-100_000)*1000, (NOW-50_000)*1000]),
                         monotonic=mock.Mock(side_effect=[0, 50_000_000]))

    def test_exact_abi_and_two_query_contract_keep_distinct_requested_and_returned_counts(self):
        lib = Library()
        result = self.probe(lib)
        self.assertEqual({20, 30}, set(gpu.validate(result, UUID, NOW)))
        self.assertEqual((72, 2, 32), (result["capacity"], result["count"], result["sample_struct_bytes"]))
        self.assertEqual([("handle", UUID.encode()),
                          ("query", NOW-100_000-gpu.WINDOW_US, True),
                          ("query", NOW-100_000-gpu.WINDOW_US, False)], lib.calls)
        self.assertEqual(1, lib.shutdowns)

    def test_not_found_unsupported_and_driver_loss_never_become_zero(self):
        for code in (3, 6, 15, 999):
            with self.subTest(code=code):
                lib = Library(size_status=code)
                with self.assertRaisesRegex(ValueError, "size-query status"):
                    self.probe(lib)
                self.assertEqual(1, lib.shutdowns)
                self.assertEqual(1, sum(call[0] == "query" for call in lib.calls))

    def test_oversized_capacity_refuses_before_allocation_and_changing_count_refuses(self):
        for capacity in (0, gpu.MAX_PROCESSES+1, 2**32-1):
            lib = Library(capacity=capacity)
            with self.subTest(capacity=capacity), self.assertRaisesRegex(ValueError, "capacity"):
                self.probe(lib)
            self.assertEqual(1, sum(call[0] == "query" for call in lib.calls))
        lib = Library(returned=73)
        with self.assertRaisesRegex(ValueError, "sample count"):
            self.probe(lib)
        self.assertEqual(1, lib.shutdowns)

    def test_failed_second_read_has_no_partial_result(self):
        for code in (3, 6, 7, 15):
            with self.subTest(code=code), self.assertRaisesRegex(ValueError, "process-read"):
                self.probe(Library(read_status=code))

    def test_uuid_is_verified_from_the_actual_handle_and_shutdown_always_runs(self):
        lib = Library(observed_uuid=UUID[:-1]+"6")
        with self.assertRaisesRegex(ValueError, "different physical"):
            self.probe(lib)
        self.assertEqual(1, lib.shutdowns)
        self.assertEqual(0, sum(call[0] == "query" for call in lib.calls))

    def test_initializer_failure_does_not_shutdown_a_foreign_owner(self):
        lib = Library()
        lib.nvmlInit_v2 = Function(lambda: 3)
        with self.assertRaisesRegex(ValueError, "initialization"):
            self.probe(lib)
        self.assertEqual(0, lib.shutdowns)

    def test_malformed_stale_future_duplicate_and_unavailable_values_refuse(self):
        mutations = [
            lambda d: d.update(uuid=UUID[:-1]+"6"),
            lambda d: d.update(read_status=6),
            lambda d: d.update(count=True),
            lambda d: d.update(count=1),
            lambda d: d.update(sample_struct_bytes=24),
            lambda d: d.update(started_epoch_us=NOW-3_000_000),
            lambda d: d.update(finished_epoch_us=NOW+1),
            lambda d: d.update(duration_ns=1_900_000_000),
            lambda d: d["samples"][0].update(timeStamp=d["since_epoch_us"]),
            lambda d: d["samples"][0].update(timeStamp=NOW+1),
            lambda d: d["samples"][0].update(timeStamp=NOW-2_000_001),
            lambda d: d["samples"][1].update(pid=20),
            lambda d: d["samples"][0].update(pid=0),
            lambda d: d["samples"][0].update(smUtil=2**32-1),
            lambda d: d["samples"][0].update(memUtil=101),
            lambda d: d["samples"][0].update(encUtil=float("nan")),
            lambda d: d["samples"][0].update(decUtil=True),
        ]
        for index, mutate in enumerate(mutations):
            value = document()
            mutate(value)
            with self.subTest(index=index), self.assertRaises(ValueError):
                gpu.validate(value, UUID, NOW)

    def test_empty_success_and_zero_only_rows_do_not_establish_zero_activity(self):
        for value in (document([]), document([dict(pid=20, timeStamp=NOW-500_000,
                                                 smUtil=0, memUtil=0, encUtil=0, decUtil=0)])):
            with self.assertRaises(ValueError):
                gpu.validate(value, UUID, NOW)

    def test_subprocess_driver_hang_is_bounded_and_failure_reason_is_retained(self):
        with mock.patch.object(gpu.subprocess, "run", side_effect=subprocess.TimeoutExpired("nvml", 2)) as run:
            with self.assertRaises(subprocess.TimeoutExpired):
                gpu.read(UUID)
        self.assertEqual(2.0, run.call_args.kwargs["timeout"])
        self.assertEqual(["-I", "-B"], run.call_args.args[0][1:3])
        self.assertNotIn("shell", run.call_args.kwargs)
        failed = subprocess.CompletedProcess([], 1, b"", b"ValueError: NVML size-query status 3\n")
        with mock.patch.object(gpu.subprocess, "run", return_value=failed), \
             self.assertRaisesRegex(ValueError, "status 3"):
            gpu.read(UUID)

    def test_duplicate_json_and_nonfinite_values_are_rejected(self):
        for raw in ('{"x":1,"x":2}', '{"x":NaN}', '{"x":Infinity}'):
            with self.subTest(raw=raw), self.assertRaises(ValueError):
                gpu._json(raw)


class AttributionTests(unittest.TestCase):
    def setUp(self):
        self.identities = {20: identity(20), 30: identity(30)}
        self.identity_patch = mock.patch.object(gpu, "process_identity",
                                               side_effect=lambda pid: dict(self.identities[pid]))
        self.identity_patch.start()
        self.addCleanup(self.identity_patch.stop)
        self.clock = mock.patch.object(gpu.time, "time_ns", return_value=NOW*1000)
        self.clock.start()
        self.addCleanup(self.clock.stop)
        self.owned = gpu.OwnedPids({20}, "/user.slice/fixture")

    def attributed(self, value=None, owned=None):
        with mock.patch.object(gpu, "read", return_value=value or document()):
            return gpu.attribute(UUID, {20, 30}, self.owned if owned is None else owned)

    def test_returned_unknown_rows_separate_worker_from_actual_competitor(self):
        values, proof = self.attributed()
        actual = budget.parse_process_samples(ROWS, self.owned, 42, attribution=values)
        self.assertEqual((40, 2, 323), (actual["worker_sm_pct"], actual["other_sm_pct"], actual["worker_vram_mib"]))
        self.assertEqual("attributed", actual["worker_measurement"])
        self.assertEqual([20], actual["visible_gpu_pids"])
        self.assertEqual("returned-samples", proof["status"])
        self.assertEqual([], proof["omitted_pids"])
        self.assertEqual(100, proof["samples"][0]["starttime_ticks"])

    def test_numeric_pmon_is_never_reduced_by_an_unsynchronized_nvml_sample(self):
        values, _ = self.attributed()
        lines = ROWS.replace("20 C -", "20 C 60").replace("30 G -", "30 G 5")
        actual = budget.parse_process_samples(lines, self.owned, 42, attribution=values)
        self.assertEqual((60, 5), (actual["worker_sm_pct"], actual["other_sm_pct"]))
        self.assertTrue(actual["attribution_sources"]["pmon_numeric_preserved"])

    def test_omitted_unknown_pid_retains_physical_upper_bound_not_zero(self):
        values, proof = self.attributed(document([sample()]))
        actual = budget.parse_process_samples(ROWS, self.owned, 42, attribution=values)
        self.assertEqual(42, actual["other_sm_pct"])
        self.assertEqual("total-gpu-upper-bound", actual["other_measurement"])
        self.assertEqual([30], proof["omitted_pids"])

    def test_original_worker_generation_or_cgroup_change_refuses_attribution(self):
        for changes in ({"starttime_ticks": 101}, {"cgroup": "/user.slice/foreign"},
                        {"inode": 999}, {"uid": 999}):
            with self.subTest(changes=changes):
                self.identities[20] = {**identity(20), **changes}
                values, proof = self.attributed()
                self.assertEqual({}, values)
                self.assertIn("custody", proof["reason"])
        self.identities[20] = identity(20)

    def test_reuse_or_migration_during_read_preserves_unknown_upper_bound(self):
        def read(uuid):
            self.identities[30] = identity(30, ticks=200)
            return document()
        with mock.patch.object(gpu, "read", side_effect=read):
            values, proof = gpu.attribute(UUID, {20, 30}, self.owned)
        self.assertEqual({}, values)
        self.assertIn("changed during", proof["reason"])

    def test_retained_sample_from_an_older_numeric_pid_generation_refuses(self):
        self.identities[30] = identity(30, born=NOW-100_000)
        values, proof = self.attributed()
        self.assertEqual({}, values)
        self.assertIn("predates", proof["reason"])

    def test_new_or_cross_cohort_pid_cannot_be_silently_dropped(self):
        values, proof = self.attributed(document([sample(), sample(999, 2)]))
        self.assertEqual({}, values)
        self.assertIn("outside", proof["reason"])

    def test_plain_owned_pid_set_has_no_authority_to_exclude_a_foreign_pid(self):
        values, proof = self.attributed(owned={20})
        self.assertEqual({}, values)
        self.assertIn("custody", proof["reason"])

    def test_empty_owned_set_can_measure_competitors_at_admission(self):
        values, proof = self.attributed(owned=set())
        actual = budget.parse_process_samples(ROWS, set(), 90, attribution=values)
        self.assertEqual(42, actual["other_sm_pct"])
        self.assertEqual([], actual["visible_gpu_pids"])
        self.assertEqual("returned-samples", proof["status"])

    def test_unreadable_process_and_probe_timeout_keep_original_behavior(self):
        with mock.patch.object(gpu, "process_identity", side_effect=PermissionError("hidden")):
            values, proof = self.attributed()
        self.assertEqual({}, values)
        self.assertEqual("fallback", proof["status"])
        with mock.patch.object(gpu, "read", side_effect=subprocess.TimeoutExpired("nvml", 2)):
            values, proof = gpu.attribute(UUID, {20, 30}, self.owned)
        self.assertEqual({}, values)
        actual = budget.parse_process_samples(ROWS, self.owned, 42, attribution=values)
        self.assertEqual((42, 42), (actual["worker_sm_pct"], actual["other_sm_pct"]))

    def test_gpu_sample_uses_verified_attribution_only_for_unknown_rows(self):
        measured = subprocess.CompletedProcess([], 0, f"0, {UUID}, 15000, 1000, 40, 42\n", "")
        pmon = subprocess.CompletedProcess([], 0, ROWS, "")
        with mock.patch.object(budget.subprocess, "run", side_effect=[measured, pmon]), \
             mock.patch.object(gpu, "attribute", return_value=({20:40, 30:2}, {"status":"fixture"})) as observed:
            value = budget.gpu_sample(UUID, self.owned)
        observed.assert_called_once_with(UUID, {20, 30}, self.owned)
        self.assertEqual((40, 2, 40, 15000),
                         (value["worker_sm_pct"], value["other_sm_pct"], value["temperature_c"], value["free_vram_mib"]))
        pmon.stdout = ROWS.replace("20 C -", "20 C 40").replace("30 G -", "30 G 2")
        with mock.patch.object(budget.subprocess, "run", side_effect=[measured, pmon]), \
             mock.patch.object(gpu, "attribute") as observed:
            budget.gpu_sample(UUID, self.owned)
        observed.assert_not_called()

    def test_wrong_gpu_duplicate_pid_and_unknown_memory_cannot_be_admitted(self):
        for text in (ROWS.replace("0 30 G", "1 30 G"), ROWS.replace("0 30 G", "0 20 G"),
                     ROWS.replace("2 323", "2 -")):
            with self.subTest(text=text), self.assertRaises(ValueError):
                budget.parse_process_samples(text, self.owned, 42, device_index=0)
        with self.assertRaises(ValueError):
            budget.parse_process_samples(ROWS, self.owned, 42, attribution={999:1})
        with self.assertRaises(ValueError):
            budget.parse_process_samples("# pid sm fb command gpu\n20 1 323 trainer\n",
                                         self.owned, 42, device_index=0)

    def test_competition_temperature_and_compute_guards_are_still_real_limits(self):
        limits = dict(checkpoint_reserve_bytes=0, min_free_ram_mib=4096, ram_mib=1024,
                      vram_mib=1024, max_gpu_temperature_c=68)
        host = dict(available_disk_bytes=100*budget.GiB, available_ram_bytes=8*budget.GiB,
                    full_psi_10s=0, swapped_pages=0)
        group = dict(memory_bytes=1, cgroup_oom_kills=0, cpu_usec=0)
        actual = budget.parse_process_samples(ROWS, self.owned, 42, attribution={20:40,30:6})
        actual.update(temperature_c=40, free_vram_mib=2048)
        guard = budget.ComputeBudget()
        self.assertEqual("gpu-temperature-or-competing-work", guard.assess(limits, host, group, actual, 0)[1])
        actual["other_sm_pct"] = 5
        self.assertEqual("measuring", budget.ComputeBudget().assess(limits, host, group, actual, 0)[1])
        actual["temperature_c"] = 68
        self.assertEqual("gpu-temperature-or-competing-work", guard.assess(limits, host, group, actual, 1)[1])
        actual.update(temperature_c=40, other_sm_pct=0, worker_sm_pct=40)
        guard = budget.ComputeBudget()
        guard.origin = 0
        for second in range(17):
            result = guard.assess(limits, host, group, actual, second)
        self.assertEqual("measured-compute-overrun", result[1])


class LinuxCustodyTests(unittest.TestCase):
    def test_actual_current_process_starttime_and_cgroup_are_descriptor_bound(self):
        one = gpu.process_identity(os.getpid())
        two = gpu.process_identity(os.getpid())
        self.assertTrue(gpu.same_process(one, two))
        self.assertEqual(os.getuid(), one["uid"])
        self.assertGreater(one["starttime_ticks"], 0)
        owned = gpu.OwnedPids({os.getpid()}, one["cgroup"])
        self.assertTrue(gpu.same_process(one, owned.identities[os.getpid()]))


if __name__ == "__main__":
    unittest.main()
