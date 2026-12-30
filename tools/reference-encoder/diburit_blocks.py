#!/usr/bin/env python3
"""Reference encoder for Diburit block format v2 (docs/BLOCK-FORMAT.md). No dependencies.

usage: python diburit_blocks.py INPUT OUTPUT.wav [--size 32|64|128] [--blocks 3,7,8]
--blocks re-renders the manifest and only the listed data block numbers (what the receiver reports as missing).
"""
import argparse
import hashlib
import math
import os
import re
import struct
import sys
import wave
from array import array

RATE, SYMBOL, UNIT = 8000, 160, 32
TONES = (1000, 1400, 1800, 2200)
GRAY = (0, 1, 3, 2)
PARITY = {32: 16, 64: 24, 128: 40}
SYNC = {32: "031202321321313020302310", 64: "301230102310202303123201", 128: "123031301012012132012303"}
MANIFEST, DATA = 1, 2

EXP, LOG = [0] * 510, [0] * 256
_value = 1
for _power in range(255):
    EXP[_power] = EXP[_power + 255] = _value
    LOG[_value] = _power
    _value <<= 1
    if _value > 255:
        _value ^= 0x11D


def _multiply(a, b):
    return EXP[LOG[a] + LOG[b]] if a and b else 0


def _scrambler(length):
    state, out = 0xACE1, []
    for _ in range(length):
        byte = 0
        for _ in range(8):
            byte = ((byte << 1) | (state & 1)) & 0xFF
            feedback = (state ^ (state >> 2) ^ (state >> 3) ^ (state >> 5)) & 1
            state = (state >> 1) | (feedback << 15)
        out.append(byte)
    return out


SCRAMBLE = _scrambler(255)


def crc16(data):
    crc = 0xFFFF
    for byte in data:
        crc ^= byte << 8
        for _ in range(8):
            crc = ((crc << 1) ^ 0x1021 if crc & 0x8000 else crc << 1) & 0xFFFF
    return crc


def rs_encode(data, parity):
    generator = [1]
    for root in range(parity):
        following = generator + [0]
        for i, coefficient in enumerate(generator):
            following[i + 1] ^= _multiply(coefficient, EXP[root])
        generator = following
    remainder = list(data) + [0] * parity
    for i in range(len(data)):
        factor = remainder[i]
        for j in range(1, parity + 1):
            remainder[i + j] ^= _multiply(generator[j], factor)
    return list(data) + remainder[len(data):]


def encode_block(kind, tag, unit, payload):
    data = struct.pack(">BHH", 0x20 | kind, tag, unit) + payload
    data += struct.pack(">H", crc16(data))
    return bytes(a ^ b for a, b in zip(rs_encode(data, PARITY[len(payload)]), SCRAMBLE))


def file_to_blocks(content, name, size=64):
    """Returns (kind, tag, unit, payload) tuples: manifest blocks, then data blocks."""
    encoded_name = name.encode("utf-8")
    digest = hashlib.sha256(content).digest()
    tag = int.from_bytes(digest[:2], "big")
    manifest = struct.pack(">BI32sH", 1, len(content), digest, len(encoded_name)) + encoded_name
    return [(kind, tag, offset // UNIT, blob[offset:offset + size].ljust(size, b"\0"))
            for kind, blob in ((MANIFEST, manifest), (DATA, content))
            for offset in range(0, len(blob), size)]


def safe_name(name):
    """A name the Windows receiver accepts: no reserved characters, at most 180 characters."""
    stem, extension = os.path.splitext(re.sub(r'[<>:"|?*\\/\x00-\x1f]', "_", name).strip())
    return stem[:180 - len(extension)] + extension


def modulate(blocks, amplitude=0.6, lead_in=20, tail=10):
    symbols = [i % 2 * 2 for i in range(lead_in)]
    for kind, tag, unit, payload in blocks:
        symbols += [int(c) for c in SYNC[len(payload)]]
        for byte in encode_block(kind, tag, unit, payload):
            symbols += [GRAY[(byte >> shift) & 3] for shift in (6, 4, 2, 0)]
    pcm = array("h", bytes((len(symbols) + tail) * SYMBOL * 2))
    phase, cursor, turn = 0.0, 0, 2 * math.pi
    for symbol in symbols:
        step = turn * TONES[symbol] / RATE
        for _ in range(SYMBOL):
            pcm[cursor] = round(math.sin(phase) * amplitude * 32767)
            cursor += 1
            phase = (phase + step) % turn
    return pcm


def write_wav(path, pcm):
    if sys.byteorder == "big":
        pcm.byteswap()
    with wave.open(path, "wb") as out:
        out.setnchannels(1)
        out.setsampwidth(2)
        out.setframerate(RATE)
        out.writeframes(pcm.tobytes())


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("input")
    parser.add_argument("output")
    parser.add_argument("--size", type=int, choices=(32, 64, 128), default=64)
    parser.add_argument("--blocks", help="comma separated data block numbers to render again")
    options = parser.parse_args()
    with open(options.input, "rb") as source:
        content = source.read()
    if len(content) > 65536 * UNIT:
        parser.error("file is larger than the 2 MiB block limit")
    blocks = file_to_blocks(content, safe_name(os.path.basename(options.input)), options.size)
    if options.blocks:
        wanted = {int(n) for n in options.blocks.split(",")}
        blocks = [b for b in blocks if b[0] == MANIFEST or b[2] * UNIT // options.size in wanted]
    pcm = modulate(blocks)
    write_wav(options.output, pcm)
    print(f"{len(blocks)} blocks, {len(pcm) / RATE:.0f} seconds")


if __name__ == "__main__":
    main()
