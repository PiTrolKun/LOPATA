"""Build the weight-free packing map for one pinned Filmier release.

Developer tool. Give it the upstream ckpt_best_alesha_v3.safetensors and
the official NInfer v4 conversion from ninfer-all 2a09a2a47c81. In an
isolated directory put that checkpoint and its .json in models/1, the
Qwen/Qwen4-35B-A3B base configuration in models/5, and run the converter
with --model models/5 --recipe loop_adapter --components loop --source
loop=models/1/ckpt_best_alesha_v3.safetensors --device cpu --name
Filmier-Director-local --out models/1/Filmier.ninfer (Windows).

Match every output object to a slice of the source by digest. Only the
NInfer directory, hashes, sizes and seek offsets go into the application.
No checkpoint data or model code is bundled. Reject any other directory
before writing, including a converter that captured local absolute paths.
"""
import argparse
import gzip
import hashlib
import json
import struct
from pathlib import Path

SOURCE = "f0c97f1c884e3bcb677495519c8e9f165d148a2a6c26acf550697d1aef01f438"
OUTPUT = "85b2667f17625cb6c8f4702841b49873557a8cc7c2ce4285e1d194fa173924ca"
DIRECTORY = 151552
OBJECTS = 823


def source_ranges(raw):
    size, = struct.unpack_from("<Q", raw)
    entry = 8 + size
    fields = json.loads(raw[8:entry])
    fields.pop("__metadata__")
    lookup = {}
    for key, tensor in fields.items():
        first, last = tensor["data_offsets"]
        start, length = entry + first, last - first
        # The Q and gate outputs alternate, 16 heads of 256 x 16 FP32 each.
        parts = 2 if key.endswith(".q_proj.lora_b") else 1
        rows = 16 if parts == 2 else 1
        block = length // (parts * rows)
        stride = block * parts
        for part in range(parts):
            begin = start + part * block
            value = b"".join(raw[pos:pos + block] for pos in range(begin, begin + rows * stride, stride))
            lookup[hashlib.sha256(value).digest()] = (begin, stride, rows, block)
    if len(lookup) != OBJECTS:
        raise ValueError("Missing or repeated source tensors")
    return lookup


def recipe(source, converted):
    if hashlib.sha256(source).hexdigest() != SOURCE:
        raise ValueError("Wrong Filmier checkpoint")
    # v4 artifacts receive a new UUID at conversion. Reuse the one fixed in
    # the fixture, preserving the original NInfer directory and checksum.
    converted[16:32] = bytes.fromhex("d60c8b1979d94778a995d94f5ffa400d")
    if hashlib.sha256(converted).hexdigest() != OUTPUT:
        raise ValueError("Mismatched NInfer packaging")
    records = source_ranges(source)
    result = converted[:DIRECTORY]
    # NInfer v4 section 3: typed object records. Each offset is relative
    # to the beginning of the aligned payload.
    table, length = struct.unpack_from("<QQ", converted, 48 + 2 * 24 + 8)
    if length != OBJECTS * 48:
        raise ValueError("Unexpected object count")
    for row in range(32 + table, 32 + table + length, 48):
        start, length = struct.unpack_from("<QQ", converted, row + 24)
        value = converted[DIRECTORY + start:DIRECTORY + start + length]
        src, stride, count, block = records.pop(hashlib.sha256(value).digest())
        result += struct.pack("<5I", start, src, stride, count, block)
    if records:
        raise ValueError("Unconsumed tensors")
    return gzip.compress(result, mtime=0)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("checkpoint", type=Path)
    parser.add_argument("ninfer", type=Path)
    parser.add_argument("layout", type=Path)
    args = parser.parse_args()
    args.layout.write_bytes(recipe(args.checkpoint.read_bytes(), bytearray(args.ninfer.read_bytes())))
