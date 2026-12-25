"""Runs worker.py the way the game does and prints how long a line takes: check.py <models> <voice.wav> <output folder>"""
import base64
import json
import os
import platform
import struct
import subprocess
import sys
import time
import wave

import numpy as np

models, voice, folder = sys.argv[1:4]
here = os.path.dirname(os.path.abspath(__file__))
print(platform.platform(), platform.machine(), os.cpu_count(), "cores", flush=True)
with open(voice, "rb") as f:
    data = f.read()
at, kind, pcm = 12, None, b""
while at + 8 <= len(data):
    name, size = data[at:at + 4], int.from_bytes(data[at + 4:at + 8], "little")
    part = data[at + 8:at + 8 + size]
    if name == b"fmt ":
        kind = struct.unpack("<HHIIHH", part[:16])
    elif name == b"data":
        pcm = part
    at += 8 + size + size % 2
if kind is None or kind[1] != 1 or kind[2] != 24000 or (kind[0], kind[5]) not in ((1, 16), (3, 32)):
    sys.exit("The voice has to be mono at 24000 Hz, 16-bit or float.")
if kind[0] == 3:  # the model's own sample is stored as float
    pcm = (np.clip(np.frombuffer(pcm, "<f4"), -1, 1) * 32767).astype("<i2").tobytes()
pcm = pcm[:10 * 24000 * 2]

start = time.time()
worker = subprocess.Popen([sys.executable, "-I", os.path.join(here, "worker.py"), "--models", os.path.join(models, "chatterbox-v3"),
                           "--checker", os.path.join(models, "whisper-small"), "--device", "cpu"],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, encoding="utf-8")


def answer():
    line = worker.stdout.readline()
    if not line:
        sys.exit("FAILED: the voice program ended. The reason is above.")
    reply = json.loads(line)
    if reply["event"] == "error":
        sys.exit("FAILED: " + reply["message"])
    return reply


def ask(**message):
    worker.stdin.write(json.dumps(message) + "\n")
    worker.stdin.flush()
    return answer()


answer()
print(f"Voice program ready after {time.time() - start:.0f} s.", flush=True)
ask(op="voice", player="me", pcm=base64.b64encode(pcm).decode(), langs=["tr", "en"])
for n, (lang, text) in enumerate((("tr", "Buraya gel, bir \u015fey buldum."), ("en", "Wait for me, I am coming."))):
    made = ask(op="say", player="me", id=str(n), text=text, lang=lang)
    print(f"Line {n + 1} in {lang}: {made['took']} s, clarity {made['score']}", flush=True)
    with wave.open(os.path.join(folder, f"line{n}.wav"), "wb") as w:
        w.setparams((1, 2, 24000, 0, "NONE", ""))
        w.writeframes(base64.b64decode(made["pcm"]))
worker.stdin.close()
worker.wait()
print("PASSED")
