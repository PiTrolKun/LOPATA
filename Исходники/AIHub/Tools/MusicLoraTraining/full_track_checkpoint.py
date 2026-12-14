"""Atomic, versioned training checkpoints for the full-track FTW stand."""

import json
import math
import os
from pathlib import Path
import tempfile

import torch


VERSION = 1
KIND = "ftw-full-track-adamw"


def _json_object(value, label):
    if not isinstance(value, dict):
        raise ValueError(f"{label} must be a JSON object.")
    try:
        return json.dumps(value, sort_keys=True, allow_nan=False, separators=(",", ":"))
    except (TypeError, ValueError) as exc:
        raise ValueError(f"{label} must contain finite JSON data.") from exc


def _named_parameters(contract, params, optimizer):
    names = contract.get("parameter_names")
    if (
        not isinstance(names, list)
        or not names
        or len(names) != len(params)
        or not all(isinstance(name, str) and name for name in names)
        or len(set(names)) != len(names)
    ):
        raise ValueError("The checkpoint contract requires unique ordered parameter_names.")
    if type(optimizer) is not torch.optim.AdamW:
        raise ValueError("The full-track checkpoint requires native AdamW.")
    expected_order = [id(p) for p in params]
    optimizer_order = [id(p) for group in optimizer.param_groups for p in group["params"]]
    if expected_order != optimizer_order or len(set(expected_order)) != len(expected_order):
        raise ValueError("Trainable parameter order differs from the AdamW parameter groups.")
    for parameter in params:
        if (
            not isinstance(parameter, torch.nn.Parameter)
            or parameter.device.type != "cpu"
            or parameter.dtype != torch.float32
            or parameter.layout != torch.strided
            or not parameter.requires_grad
        ):
            raise ValueError("Full-track trainable parameters must be CPU FP32 tensors.")
    return names


def _valid_tensor(tensor, shape):
    return (
        isinstance(tensor, torch.Tensor)
        and tensor.device.type == "cpu"
        and tensor.dtype == torch.float32
        and tensor.layout == torch.strided
        and tensor.shape == shape
        and bool(torch.isfinite(tensor).all())
    )


def _scalar(value):
    if isinstance(value, torch.Tensor) and value.device.type == "cpu" and value.ndim == 0:
        value = value.item()
    if type(value) not in (int, float) or not math.isfinite(value):
        raise ValueError("Invalid AdamW scalar.")
    return value


def _validate_group(saved, live):
    if not isinstance(saved, dict) or saved.keys() != live.keys() or saved["params"] != live["params"]:
        raise ValueError("The checkpoint AdamW groups do not match the live parameter mapping.")
    if any(_scalar(saved[key]) < 0 for key in ("lr", "eps", "weight_decay")):
        raise ValueError("AdamW rates and coefficients must be nonnegative.")
    betas = saved["betas"]
    if not isinstance(betas, (list, tuple)) or len(betas) != 2 or not all(0 <= _scalar(beta) < 1 for beta in betas):
        raise ValueError("Invalid AdamW betas.")
    if any(type(saved[key]) is not bool for key in ("amsgrad", "maximize", "capturable", "differentiable")):
        raise ValueError("Invalid AdamW mode.")
    if any(saved[key] is not None and type(saved[key]) is not bool for key in ("foreach", "fused")):
        raise ValueError("Invalid AdamW execution option.")
    if "decoupled_weight_decay" in saved and saved["decoupled_weight_decay"] is not True:
        raise ValueError("The checkpoint does not use decoupled AdamW weight decay.")
    if "param_names" in saved and saved["param_names"] != live["param_names"]:
        raise ValueError("The checkpoint optimizer parameter names do not match.")


def _validate_optimizer(saved, optimizer, params):
    if not isinstance(saved, dict) or saved.keys() != {"state", "param_groups"}:
        raise ValueError("Invalid AdamW checkpoint.")
    live_groups = optimizer.state_dict()["param_groups"]
    saved_groups = saved["param_groups"]
    if not isinstance(saved_groups, list) or len(saved_groups) != len(live_groups):
        raise ValueError("The number of AdamW groups differs from the checkpoint.")
    entries = []
    for saved_group, live_group in zip(saved_groups, live_groups, strict=True):
        _validate_group(saved_group, live_group)
        entries.extend((index, saved_group["amsgrad"]) for index in live_group["params"])
    by_index = {index: (parameter.shape, amsgrad) for (index, amsgrad), parameter in zip(entries, params, strict=True)}
    states = saved["state"]
    if not isinstance(states, dict) or any(type(index) is not int or index not in by_index for index in states):
        raise ValueError("The checkpoint optimizer state refers to unknown parameters.")
    for index, state in states.items():
        shape, amsgrad = by_index[index]
        moments = {"exp_avg", "exp_avg_sq", "max_exp_avg_sq"} if amsgrad else {"exp_avg", "exp_avg_sq"}
        if not isinstance(state, dict) or state.keys() != moments | {"step"}:
            raise ValueError("Missing or unexpected AdamW state tensors.")
        if not _valid_tensor(state["step"], torch.Size([])):
            raise ValueError("Invalid AdamW step tensor.")
        step = state["step"].item()
        if step < 0 or int(step) != step:
            raise ValueError("Invalid AdamW step counter.")
        if any(not _valid_tensor(state[key], shape) for key in moments):
            raise ValueError("Invalid AdamW moment tensors.")
        if any(bool((state[key] < 0).any()) for key in moments - {"exp_avg"}):
            raise ValueError("AdamW second moments must be nonnegative.")


def save_full_checkpoint(destination: Path, contract: dict, params: list, optimizer, progress: dict):
    contract_json = _json_object(contract, "Checkpoint contract")
    progress_json = _json_object(progress, "Checkpoint progress")
    names = _named_parameters(contract, params, optimizer)
    tensors = {name: parameter.detach().clone() for name, parameter in zip(names, params, strict=True)}
    if any(not _valid_tensor(tensor, tensor.shape) for tensor in tensors.values()):
        raise ValueError("The live parameters contain non-finite checkpoint data.")
    optimizer_state = optimizer.state_dict()
    _validate_optimizer(optimizer_state, optimizer, params)
    payload = {
        "version": VERSION,
        "kind": KIND,
        "contract": json.loads(contract_json),
        "progress": json.loads(progress_json),
        "parameters": tensors,
        "optimizer": optimizer_state,
        "cpu_rng": torch.get_rng_state(),
    }

    destination = Path(destination)
    fd, part = tempfile.mkstemp(prefix=destination.name + ".", suffix=".part", dir=destination.parent)
    try:
        with os.fdopen(fd, "wb") as stream:
            torch.save(payload, stream)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(part, destination)
    finally:
        Path(part).unlink(missing_ok=True)


def load_full_checkpoint(source: Path, contract: dict, params: list, optimizer) -> dict:
    contract_json = _json_object(contract, "Checkpoint contract")
    names = _named_parameters(contract, params, optimizer)
    payload = torch.load(source, weights_only=True, map_location="cpu")
    if (
        not isinstance(payload, dict)
        or payload.get("kind") != KIND
        or type(payload.get("version")) is not int
        or payload["version"] != VERSION
    ):
        raise ValueError("Unsupported full-track checkpoint format.")
    if _json_object(payload.get("contract"), "Stored checkpoint contract") != contract_json:
        raise ValueError("The checkpoint contract differs from this training run.")
    progress = json.loads(_json_object(payload.get("progress"), "Stored checkpoint progress"))
    tensors = payload.get("parameters")
    if not isinstance(tensors, dict) or list(tensors) != names:
        raise ValueError("The stored trainable parameter names or order do not match.")
    if any(not _valid_tensor(tensors[name], parameter.shape) for name, parameter in zip(names, params, strict=True)):
        raise ValueError("Invalid trainable parameter data in the checkpoint.")

    optimizer_state = payload.get("optimizer")
    _validate_optimizer(optimizer_state, optimizer, params)
    probe_groups = [{"params": group["params"]} for group in optimizer.param_groups]
    probe_optimizer = torch.optim.AdamW(probe_groups)
    probe_optimizer.load_state_dict(optimizer_state)

    rng = payload.get("cpu_rng")
    if not isinstance(rng, torch.Tensor) or rng.dtype != torch.uint8 or rng.ndim != 1 or rng.layout != torch.strided:
        raise ValueError("Invalid CPU random state in the checkpoint.")
    torch.Generator(device="cpu").set_state(rng)

    optimizer.load_state_dict(optimizer_state)
    with torch.no_grad():
        for name, parameter in zip(names, params, strict=True):
            parameter.copy_(tensors[name])
    torch.set_rng_state(rng)
    return progress
