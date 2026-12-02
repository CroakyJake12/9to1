import collections
import unittest
from depth_balanced_wave import step, checkpoint_position

class DepthBalancedTests(unittest.TestCase):
    def test_original_twenty_row_depth_trap(self):
        original={(i%20,[2,3][i%2]) for i in range(40)}
        corrected={step(20,[2,3],14,i) for i in range(40)}
        self.assertEqual(len(original),20)
        self.assertEqual(len(corrected),40)
    def test_pair_coverage_and_prefix(self):
        for n in range(1,51):
            for d in range(1,9):
                depths=list(range(2,2+d))
                for parent in (0,1,14,101):
                    pairs=[step(n,depths,parent,i) for i in range(n*d)]
                    self.assertEqual(len(set(pairs)),n*d)
                    self.assertEqual(len({r for r,_ in pairs[:n]}),n)
                    self.assertEqual(collections.Counter(dep for _,dep in pairs),{x:n for x in depths})
                    self.assertEqual([dep for _,dep in pairs],[depths[(parent+i)%d] for i in range(n*d)])
    def test_cycle_and_resume(self):
        for i in range(100):
            self.assertEqual(step(20,[2,3],14,i),step(20,[2,3],14,i+40))
            self.assertEqual(checkpoint_position(14,14+i,i),i)
    def test_invalid(self):
        for args in ((0,[2,3],14,0),(20,[],14,0),(20,[2,2],14,0),(20,[True,3],14,0),(20,[1,3],14,0),(20,[2,3],-1,0),(20,[2,3],14,False)):
            with self.subTest(args=args), self.assertRaises(ValueError):
                step(*args)
        for args in ((14,13,0),(14,15,0),(14,14,1),(True,1,0)):
            with self.assertRaises(ValueError):checkpoint_position(*args)
    def test_no_depth_limit_in_arithmetic(self):
        self.assertEqual(len({step(3,list(range(2,102)),14,i) for i in range(300)}),300)

if __name__=="__main__": unittest.main()
