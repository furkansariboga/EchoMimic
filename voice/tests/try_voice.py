"""Drives worker.py like the mod does: try_voice.py <models> <out dir> <auto|cpu> <ref.wav>...

For every recording: learns the voice, says lines in Turkish and English, then listens to phrases cut from the recording.
"""
import base64, json, subprocess, sys, time, wave
from pathlib import Path
import numpy as np

SR = 24000
LINES = [("tr", "Tamam, geliyorum."), ("tr", "Canavar var, kaç!"), ("tr", "Aynen öyle."),
         ("en", "Wait up, I'm coming."), ("en", "Really?"), ("tr", "Hahahaha!")]


def read(path):
    with wave.open(str(path)) as w:
        assert w.getsampwidth() == 2, "16-bit wav needed"
        x = np.frombuffer(w.readframes(w.getnframes()), "<i2").reshape(-1, w.getnchannels()).mean(1)
        t = np.arange(0, len(x) / w.getframerate(), 1 / SR)[:10 * SR]
        return np.interp(t, np.arange(len(x)) / w.getframerate(), x).astype("<i2")


models, out, device, refs = sys.argv[1], Path(sys.argv[2]), sys.argv[3], sys.argv[4:]
out.mkdir(parents=True, exist_ok=True)
t0 = time.time()
p = subprocess.Popen([sys.executable, str(Path(__file__).parents[1] / "worker.py"), "--models", models, "--device", device,
                      "--checker", str(Path(models).parent / "whisper-small")],
                     stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8")


def ask(op, pcm=None, **kw):
    if pcm is not None:
        kw.update(pcm=base64.b64encode(pcm.tobytes()).decode(), langs=["tr", "en"])
    p.stdin.write(json.dumps(dict(kw, op=op)) + "\n"); p.stdin.flush()
    t = time.time()
    r = json.loads(p.stdout.readline())
    pcm = np.frombuffer(base64.b64decode(r.pop("pcm", "")), "<i2")
    print(dict(r, waited=round(time.time() - t, 1)), flush=True)
    return pcm


print(json.loads(p.stdout.readline()), "load", round(time.time() - t0, 1), "s", flush=True)
for ref in refs:
    name, pcm = Path(ref).stem, read(ref)
    ask("voice", pcm, player=name)
    for n, (lang, text) in enumerate(LINES):
        made = ask("say", player=name, id=f"{lang}{n} {text}", text=text, lang=lang)
        if len(made) == 0:
            continue
        with wave.open(str(out / f"{name}_{lang}{n}.wav"), "wb") as w:
            w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR); w.writeframes(made.tobytes())
        if text.startswith("Haha"):
            ask("listen", made, player=name, id="laugh")
    ask("listen", pcm[2 * SR:5 * SR], player=name, id="phrase")
ask("listen", (np.random.default_rng(0).normal(0, 600, 2 * SR)).astype("<i2"), player="x", id="noise")
p.stdin.close(); p.wait()
