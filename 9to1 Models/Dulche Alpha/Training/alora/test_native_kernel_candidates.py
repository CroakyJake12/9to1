import unittest
from unittest.mock import patch
import torch
from torch.nn import functional as F
from .native_kernel_candidates import causal_conv_left_pad, gated_delta_joint_solve


def sequential(q, k, v, g, beta, state, norm):
    if norm:
        q, k = [t * torch.rsqrt(t.square().sum(-1, keepdim=True) + 1e-6) for t in (q, k)]
    q = q * q.shape[-1] ** -0.5
    out = []
    for i in range(q.shape[1]):
        qi, ki, vi = q[:, i], k[:, i], v[:, i]
        state = state * g[:, i].exp()[..., None, None]
        correction = (vi - (state * ki.unsqueeze(-1)).sum(-2)) * beta[:, i].unsqueeze(-1)
        state = state + ki.unsqueeze(-1) * correction.unsqueeze(-2)
        out.append((state * qi.unsqueeze(-1)).sum(-2))
    return torch.stack(out, 1), state


class KernelTests(unittest.TestCase):
    def setUp(self):
        torch.manual_seed(42)

    def test_conv_outputs_and_gradients(self):
        for n in (1, 3, 17):
            for activation in (None, "silu"):
                x = torch.randn(2, 5, n, requires_grad=True)
                w = torch.randn(5, 4, requires_grad=True)
                bias = torch.randn(5, requires_grad=True)
                ref = F.conv1d(x, w.unsqueeze(1), bias, padding=3, groups=5)[..., :n]
                if activation:
                    ref = F.silu(ref)
                got = causal_conv_left_pad(x, w, bias, activation)
                torch.testing.assert_close(got, ref)
                for a, b in zip(torch.autograd.grad(got.square().sum(), (x,w,bias)),
                                torch.autograd.grad(ref.square().sum(), (x,w,bias))):
                    torch.testing.assert_close(a,b,atol=2e-5,rtol=2e-5)

    def test_delta_outputs_state_and_gradients(self):
        for n in (1, 7, 16, 19):
            for norm in (False, True):
                shapes = [(2,n,3,4),(2,n,3,4),(2,n,3,5),(2,n,3),(2,n,3),(2,3,4,5)]
                q,k,v,g,b,s = [(torch.randn(shape)*.2).requires_grad_() for shape in shapes]
                g = -g.square(); b = b.sigmoid()
                args = (q,k,v,g,b,s)
                ref, rs = sequential(q,k,v,g,b,s,norm)
                got, gs = gated_delta_joint_solve(q,k,v,g,b,chunk_size=8,initial_state=s,
                    output_final_state=True,use_qk_l2norm_in_kernel=norm)
                torch.testing.assert_close(got,ref,atol=2e-6,rtol=2e-5)
                torch.testing.assert_close(gs,rs,atol=2e-6,rtol=2e-5)
                actual = torch.autograd.grad(got.square().sum()+gs.square().sum(),args,retain_graph=True)
                expected = torch.autograd.grad(ref.square().sum()+rs.square().sum(),args)
                for a,e in zip(actual,expected):
                    torch.testing.assert_close(a,e,atol=1e-5,rtol=2e-4)

    def test_joint_solve_single_call_and_optional_state(self):
        q = torch.rand(1,9,2,3); v = torch.rand(1,9,2,4)
        with patch.object(torch.linalg,"solve_triangular",wraps=torch.linalg.solve_triangular) as solve:
            out,state = gated_delta_joint_solve(q,q,v,-torch.rand(1,9,2),torch.rand(1,9,2),chunk_size=4)
        self.assertEqual(solve.call_count,1)
        self.assertEqual(tuple(out.shape),tuple(v.shape)); self.assertIsNone(state)

    def test_dispatch_local_and_fallback(self):
        from types import SimpleNamespace
        from . import native_kernel_candidates as kernels
        from torch import nn

        class Layer(nn.Module):
            def __init__(self):
                super().__init__()
                self.activation = "silu"
                self.key_dim = 3; self.value_dim = 4
                self.head_k_dim = 3; self.head_v_dim = 4
                self.num_k_heads = self.num_v_heads = 1
                self.in_proj_qkv = nn.Linear(5,10)
                self.in_proj_z = nn.Linear(5,4)
                self.in_proj_b = nn.Linear(5,1)
                self.in_proj_a = nn.Linear(5,1)
                self.conv1d = nn.Conv1d(10,10,3,groups=10)
                self.A_log = nn.Parameter(torch.zeros(1))
                self.dt_bias = nn.Parameter(torch.ones(1))
                self.out_proj = nn.Linear(4,5)
                self.norm = lambda x,z: x * z.sigmoid()
            def forward(self, hidden_states, **kwargs):
                return hidden_states + 123

        native = SimpleNamespace(Qwen4ExpTextGatedDeltaNet=Layer,
                                 apply_mask_to_padding_states=lambda x,m:x if m is None else x*m[:,:,None])
        model = nn.Sequential(Layer()); other = Layer(); x = torch.rand(1,5,5)
        verify = lambda **kwargs: None
        with patch.object(kernels.inspect,"getfile",return_value=kernels.__file__), \
             patch.object(kernels,"QWEN4EXP_SOURCE",kernels.hashlib.sha256(kernels.Path(kernels.__file__).read_bytes()).hexdigest()):
            with self.assertRaises(ValueError):
                kernels.install_qwen4exp_candidates(model,native,sorted(kernels.OPTIONS),device="cuda:0",check_compute=verify)
            receipt = kernels.install_qwen4exp_candidates(model,native,sorted(kernels.OPTIONS),device="cpu",check_compute=verify)
        self.assertEqual(receipt["bound_layers"],1)
        self.assertEqual(model(x).shape,x.shape)
        self.assertFalse(torch.equal(model(x),x+123))
        self.assertTrue(torch.equal(other(x),x+123))
        self.assertTrue(torch.equal(model[0](x,cache_params=object()),x+123))
        self.assertTrue(torch.equal(model[0](x,cu_seq_lens_q=object()),x+123))
        model[0].conv1d._hf_hook = object()
        self.assertTrue(torch.equal(model(x),x+123))

    def test_source_mismatch_never_binds(self):
        from types import SimpleNamespace
        from . import native_kernel_candidates as kernels
        with patch.object(kernels.inspect,"getfile",return_value=kernels.__file__):
            with self.assertRaisesRegex(ValueError,"source identity"):
                kernels.install_qwen4exp_candidates(torch.nn.Identity(),SimpleNamespace(),
                    ["gated_delta_joint_solve"],device="cpu",check_compute=lambda **kw:None)
