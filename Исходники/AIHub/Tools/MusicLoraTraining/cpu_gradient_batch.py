"""Compute the CPU portion of a mixed-device optimizer step."""

from copy import deepcopy

import torch


def create_cpu_twin(model):
    # Keep frozen AR storage shared. Use optimized FP32 GEMM for CPU NAR on AVX2.
    frozen = {id(value): value for value in model.ar.parameters()}
    frozen.update({
        id(value): torch.nn.Parameter(value.detach().float(), requires_grad=False)
        for value in model.nar.parameters() if not value.requires_grad
    })
    return deepcopy(model, frozen)


def cpu_gradients(loss_for_sample, parameters, samples, should_stop, weights=None):
    total = [torch.zeros_like(parameter) for parameter in parameters]
    losses = []
    if weights is None:
        weights = [1] * len(samples)
    for sample, weight in zip(samples, weights, strict=True):
        if should_stop():
            raise InterruptedError("Stopped at a CPU sample boundary.")
        loss = loss_for_sample(sample)
        if not torch.isfinite(loss):
            raise ValueError("The CPU flow loss is not finite.")
        gradients = torch.autograd.grad(loss, parameters)
        for accumulated, gradient in zip(total, gradients, strict=True):
            accumulated.add_(gradient, alpha=weight)
        losses.append(float(loss.detach()))
    return total, losses
