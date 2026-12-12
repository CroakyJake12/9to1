import unittest
from aggregate_speed import AggregateSpeed

class NativeAggregateSpeedTests(unittest.TestCase):
    def setUp(self):
        self.now=0
        self.s=AggregateSpeed(clock=lambda:self.now)
    def put(self,t,rows,loaded=None):
        self.now=t
        self.s.sample(rows if loaded is None else loaded,{m:dict(pid=p,decode_tokens=n,decode_busy_s=d,written=w) for m,(p,n,d,w) in rows.items()})
    def test_common_interval_and_separate_busy_rate(self):
        self.put(0,{'a':(1,100,1,100),'b':(2,50,1,50)})
        self.put(5,{'a':(1,200,2,210),'b':(2,100,3,90)})
        r=self.s.get_aggregate_speed();self.assertTrue(r['complete']);self.assertEqual(r['aggregate_decode_window_tps'],30);self.assertEqual(r['completed_output_tps'],30);self.assertEqual(r['engines'][0]['active_decode_tps'],100)
    def test_unavailable_reset_and_stale(self):
        self.put(0,{'a':(1,100,1,100)})
        self.put(2,{'a':(1,120,2,120)},['a','unsupported']);self.assertIsNone(self.s.get_aggregate_speed()['aggregate_decode_window_tps'])
        self.put(4,{'a':(2,5,.1,5)});self.assertFalse(self.s.get_aggregate_speed()['complete'])
        self.put(6,{'a':(2,25,.2,25)});self.assertEqual(self.s.get_aggregate_speed()['aggregate_decode_window_tps'],10)
        self.now=15;self.assertIsNone(self.s.get_aggregate_speed()['aggregate_decode_window_tps'])
    def test_idle_and_counter_regression(self):
        self.put(0,{});self.assertEqual(self.s.get_aggregate_speed()['aggregate_decode_window_tps'],0)
        self.put(2,{'a':(1,100,1,100)})
        self.put(4,{'a':(1,10,.1,10)});self.assertFalse(self.s.get_aggregate_speed()['complete'])
