"""Native engine counters over a shared monotonic window; no extra inference."""
from collections import deque
import math
import threading
import time

class AggregateSpeed:
    def __init__(self, window=30, clock=time.monotonic):
        self.window, self.clock = window, clock
        self.lock = threading.Lock()
        self.samples = deque()

    def sample(self, loaded, readings):
        now = self.clock()
        loaded = frozenset(loaded)
        valid = {}
        for mid in loaded:
            r = readings.get(mid)
            if not isinstance(r, dict):
                continue
            vals = [r.get(k) for k in ('decode_tokens', 'decode_busy_s', 'written')]
            if all(type(v) in (int,float) and math.isfinite(v) and v >= 0 for v in vals) and r.get('pid'):
                valid[mid] = dict(r)
        with self.lock:
            self.samples.append((now, loaded, valid))
            while len(self.samples)>1 and self.samples[1][0] < now-self.window:
                self.samples.popleft()

    @staticmethod
    def _same_engine(a,b):
        x,y=a.get('engine_start'),b.get('engine_start')
        if x is None and y is None:
            return True
        return type(x) in (int,float) and type(y) in (int,float) and math.isfinite(x) and math.isfinite(y) and abs(x-y)<2

    def get_aggregate_speed(self):
        with self.lock:
            rows = list(self.samples)
        now = self.clock()
        result = dict(window_seconds=self.window, aggregate_decode_window_tps=None, completed_output_tps=None, engines=[], complete=False, basis='Native decode windows over common elapsed wall time; excludes prompt reads and first solo windows. Completed outputs are accounted at request end, not instantaneous.', reason='no fresh native samples')
        if not rows or now-rows[-1][0]>8:
            return result
        end, loaded, b = rows[-1]
        result['sample_age_seconds']=round(now-end,3)
        if not loaded:
            result.update(aggregate_decode_window_tps=0.0,completed_output_tps=0.0,complete=True,reason=None)
            return result
        # Never carry a baseline across an engine restart, model-set change or missing counter.
        start=end; a=b
        for t, ids, obs in reversed(rows[:-1]):
            if ids!=loaded or set(obs)!=loaded or set(b)!=loaded:
                break
            if any(obs[m]['pid']!=b[m]['pid'] or not self._same_engine(obs[m],b[m]) or any(obs[m][k]>a[m][k] for k in ('decode_tokens','decode_busy_s','written')) for m in loaded):
                break
            start,a=t,obs
        dt=end-start
        if dt<=0 or set(a)!=loaded or set(b)!=loaded:
            result['reason']='warming or unsupported/missing native counters'
            result['missing_models']=sorted(loaded-set(b))
            return result
        for mid in sorted(loaded):
            tokens=b[mid]['decode_tokens']-a[mid]['decode_tokens']; busy=b[mid]['decode_busy_s']-a[mid]['decode_busy_s']; written=b[mid]['written']-a[mid]['written']
            result['engines'].append(dict(model=mid,decode_window_tps=tokens/dt,active_decode_tps=tokens/busy if busy>0 else None,completed_output_tps=written/dt,active_slots=b[mid].get('active_slots'),expert_cache_mib=b[mid].get('expert_cache_mib'),ram_experts_mib=b[mid].get('ram_experts_mib')))
        result.update(complete=True,reason=None,elapsed_seconds=dt,aggregate_decode_window_tps=sum(r['decode_window_tps'] for r in result['engines']),completed_output_tps=sum(r['completed_output_tps'] for r in result['engines']))
        return result
