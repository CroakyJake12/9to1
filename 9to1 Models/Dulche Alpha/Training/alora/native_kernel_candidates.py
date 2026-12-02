"""Opt-in native Torch kernel candidates; never import an unqualified extension."""
from __future__ import annotations

import hashlib
import inspect
from pathlib import Path
from types import MethodType

import torch
from torch.nn import functional as F

# Exact inspected Qwen4Exp implementation, not a version-range assumption.
QWEN4EXP_SOURCE = "87c27c88424cea73d5d8d9179f76a77a97e6e4249ce43ecff79a8b255fab0504"
OPTIONS = frozenset({"causal_conv_left_pad", "gated_delta_joint_solve"})


def causal_conv_left_pad(x, weight, bias=None, activation=None):
    """Depthwise causal convolution: avoid computing the discarded right tail."""
    out = F.conv1d(F.pad(x.to(weight.dtype), (weight.shape[-1] - 1, 0)),
                   weight.unsqueeze(1), bias, groups=x.shape[1])
    if activation == "silu":
        out = F.silu(out)
    elif activation is not None:
        raise ValueError("Unsupported candidate activation")
    return out.to(x.dtype)


def gated_delta_joint_solve(query, key, value, g, beta, *, chunk_size=64,
                            initial_state=None, output_final_state=False,
                            use_qk_l2norm_in_kernel=False):
    """Batched UT transform with one joint RHS solve, not two solves per chunk.

    Matches the pinned native FP32 recurrence, including final-state semantics.
    The joint RHS has the same total element count as the two original RHSs;
    actual transient memory and GPU speed still require qualification.
    """
    dtype = query.dtype
    b, length, h, dk = key.shape
    dv = value.shape[-1]
    q, k, v, decay, beta = [x.transpose(1, 2).float().contiguous()
                            for x in (query, key, value, g, beta)]
    if use_qk_l2norm_in_kernel:
        q = q * torch.rsqrt(q.square().sum(-1, keepdim=True) + 1e-6)
        k = k * torch.rsqrt(k.square().sum(-1, keepdim=True) + 1e-6)
    q = q * (dk ** -0.5)
    pad = (-length) % chunk_size
    q, k, v = [F.pad(x, (0, 0, 0, pad)) for x in (q, k, v)]
    decay, beta = [F.pad(x, (0, pad)) for x in (decay, beta)]
    kb, vb = k * beta.unsqueeze(-1), v * beta.unsqueeze(-1)
    q, k, kb, vb = [x.reshape(b, h, -1, chunk_size, x.shape[-1])
                    for x in (q, k, kb, vb)]
    cum = decay.reshape(b, h, -1, chunk_size).cumsum(-1)
    mask = torch.ones(chunk_size, chunk_size, dtype=torch.bool, device=q.device).triu(1)
    pair = (cum.unsqueeze(-1) - cum.unsqueeze(-2)).masked_fill(mask, -torch.inf).exp()
    kt = k.transpose(-1, -2)
    system = (kb @ kt) * pair
    intra = (q @ kt) * pair
    e = cum.exp().unsqueeze(-1)
    solved = torch.linalg.solve_triangular(system, torch.cat((vb, kb * e), dim=-1),
                                          upper=False, unitriangular=True)
    u, kc = solved.split((dv, dk), dim=-1)
    state = (q.new_zeros((b, h, dk, dv)) if initial_state is None
             else initial_state.to(q))
    q = q * e
    k = k * (cum[..., -1:] - cum).exp().unsqueeze(-1)
    end_decay = cum[..., -1].exp()[..., None, None]
    out = []
    for i in range(q.shape[2]):
        correction = u[:, :, i] - kc[:, :, i] @ state
        out.append(q[:, :, i] @ state + intra[:, :, i] @ correction)
        state = state * end_decay[:, :, i] + k[:, :, i].transpose(-1, -2) @ correction
    result = torch.cat(out, dim=2)[:, :, :length].transpose(1, 2).contiguous().to(dtype)
    return result, state if output_final_state else None


def install_qwen4exp_candidates(model, native, options, *, device, check_compute):
    """Bind only a private training graph, never mutate module globals.

    Candidates are CPU-only until reviewed physical parity and transient
    memory admission are available. Unknown native builds/graphs fail closed.
    Cached decode, packed sequences, foreign hooks and unfamiliar call options
    retain the native path. Runtime failures are not retried after submission.
    """
    if type(options) not in (list, tuple) or any(type(x) is not str for x in options):
        raise ValueError("Kernel options must be a list of explicit names")
    chosen = frozenset(options)
    if chosen - OPTIONS or len(chosen) != len(options):
        raise ValueError("Unknown or repeated kernel candidate")
    if not chosen:
        return {"options": [], "bound_layers": 0}
    if str(device) != "cpu":
        raise ValueError("Kernel candidates require CPU qualification; GPU activation is not admitted")
    if hashlib.sha256(Path(inspect.getfile(native)).read_bytes()).hexdigest() != QWEN4EXP_SOURCE:
        raise ValueError("Unqualified native kernel source identity")
    cls = native.Qwen4ExpTextGatedDeltaNet
    layers = [m for m in model.modules() if type(m) is cls]
    if not layers:
        raise ValueError("No compatible gated-delta layers")
    for layer in layers:
        if (getattr(layer, "_hf_hook", None) is not None
                or getattr(layer.conv1d, "_hf_hook", None) is not None or "forward" in layer.__dict__
                or layer.activation not in (None, "silu")):
            raise ValueError("Incompatible layer hook, forward, or activation")
    def make_forward(original):
        def forward(self, hidden_states, cache_params=None, attention_mask=None, **kwargs):
            if (cache_params is not None or kwargs or getattr(self, "_hf_hook", None) is not None
                    or getattr(self.conv1d, "_hf_hook", None) is not None
                    or hidden_states.device.type != "cpu" or hidden_states.ndim != 3
                    or hidden_states.shape[1] == 0):
                return original(hidden_states, cache_params=cache_params,
                                 attention_mask=attention_mask, **kwargs)
            check_compute(device=hidden_states.device)
            x = native.apply_mask_to_padding_states(hidden_states, attention_mask)
            b, n, _ = x.shape
            mixed = self.in_proj_qkv(x).transpose(1, 2)
            z = self.in_proj_z(x).reshape(b, n, -1, self.head_v_dim)
            beta = self.in_proj_b(x).sigmoid()
            a = self.in_proj_a(x)
            conv = causal_conv_left_pad if "causal_conv_left_pad" in chosen else native.causal_conv1d_fn
            mixed = conv(mixed, self.conv1d.weight.squeeze(1), self.conv1d.bias,
                         activation=self.activation).transpose(1, 2)
            q, k, v = mixed.split((self.key_dim, self.key_dim, self.value_dim), dim=-1)
            q, k = [t.reshape(b, n, -1, self.head_k_dim) for t in (q, k)]
            v = v.reshape(b, n, -1, self.head_v_dim)
            ratio = self.num_v_heads // self.num_k_heads
            if ratio > 1:
                q, k = [t.repeat_interleave(ratio, dim=2) for t in (q, k)]
            g = -self.A_log.float().exp() * F.softplus(a.float() + self.dt_bias)
            delta = (gated_delta_joint_solve if "gated_delta_joint_solve" in chosen
                     else native.torch_chunk_gated_delta_rule)
            out, _ = delta(q, k, v, g=g, beta=beta, use_qk_l2norm_in_kernel=True)
            out = self.norm(out.reshape(-1, self.head_v_dim), z.reshape(-1, self.head_v_dim))
            result = self.out_proj(out.reshape(b, n, -1))
            check_compute(device=result.device)
            return result

        return forward

    for layer in layers:
        layer.forward = MethodType(make_forward(layer.forward), layer)
    return {"options": sorted(chosen), "bound_layers": len(layers),
            "native_source_sha256": QWEN4EXP_SOURCE, "device": "cpu"}
