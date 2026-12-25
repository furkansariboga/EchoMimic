"""Local voice-cloning worker for the mod.

Protocol: one JSON object per line on stdin, one JSON object per line on stdout.
With --connect the same lines travel over a connection to a port on this computer instead (CrossOver on a Mac).
Audio is base64 16-bit mono PCM at 24 kHz. Nothing is written to disk and no network is used.

  in : {"op":"voice","player":"id","pcm":"<b64>","langs":["tr","en"]}
  in : {"op":"listen","player":"id","id":"7","pcm":"<b64>","langs":["tr","en"],"expected":"tr"}
  in : {"op":"say","player":"id","id":"greet_01","text":"...","lang":"tr"}
  in : {"op":"forget","player":"id"}   {"op":"quit"}
  out: {"event":"ready","device":"gpu","listens":true}
       {"event":"voice","player":"id","lang":"tr","sure":0.99}
       {"event":"heard","player":"id","id":"7","lang":"tr","sure":0.99,"text":"...","clear":true,"laugh":false}
       {"event":"audio","player":"id","id":"greet_01","pcm":"<b64>","seconds":1.8,"took":3.1,"score":0.97,"tries":1}
       {"event":"error","message":"...", ...}
"""
import argparse
import base64
import difflib
import json
import os
import re
import queue
import socket
import subprocess
import sys
import threading
import time
import unicodedata

import numpy as np
import onnxruntime as ort
from tokenizers import Tokenizer

SR = 24000
START, STOP = 6561, 6562
LAYERS, HEADS, HEAD_DIM = 30, 16, 64
TOKENS_PER_SECOND = 25


def pcm_to_float(b64):
    return np.frombuffer(base64.b64decode(b64), dtype="<i2").astype(np.float32) / 32768.0


def float_to_pcm(x):
    return base64.b64encode((np.clip(x, -1, 1) * 32767).astype("<i2").tobytes()).decode("ascii")


def lower(text, lang):
    if lang == "tr":  # Python lowers a dotted capital I to two characters and I to i
        text = text.replace("\u0130", "i").replace("I", "\u0131")
    return text.lower()


def letters(text, lang):
    return " ".join("".join(c if c.isalnum() else " " for c in lower(text, lang)).split())


def trim_silence(wav, threshold=0.01, pad=0.06):
    loud = np.flatnonzero(np.abs(wav) > threshold)
    if len(loud) == 0:
        return wav[:0]
    p = int(pad * SR)
    return wav[max(0, loud[0] - p):loud[-1] + p]


def free_gpu_memory():
    """Free memory of the first NVIDIA card in MiB, 0 without one."""
    try:
        out = subprocess.run(["nvidia-smi", "--query-gpu=memory.free", "--format=csv,noheader,nounits"], capture_output=True,
                             text=True, timeout=10, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)).stdout
        return int(out.split()[0])
    except (OSError, ValueError, IndexError, subprocess.SubprocessError):
        return 0


class Cloner:
    # The decoder needs about 0.9 GB on the card. Below this the game would run out of memory.
    GPU_FREE_MB = 1400
    LOOK_AGAIN = 60  # seconds
    # On the processor a shorter prompt saves a third of the time. The words stay as clear, the voice loses very little.
    CPU_PROMPT_SECONDS = 2.5

    def __init__(self, model_dir, threads, prompt_seconds=4.0, device="auto"):
        self.prompt_seconds = prompt_seconds
        opts = ort.SessionOptions()
        opts.intra_op_num_threads = threads
        opts.inter_op_num_threads = 1
        opts.log_severity_level = 3
        # Do not spin between runs: the game needs those CPU cycles.
        opts.add_session_config_entry("session.intra_op.allow_spinning", "0")

        def load(name):
            return ort.InferenceSession(os.path.join(model_dir, "onnx", name + ".onnx"), opts,
                                        providers=["CPUExecutionProvider"])

        self.encoder = load("speech_encoder")
        self.embed = load("embed_tokens")
        self.lm = load("language_model_q4")
        # Only the decoder gains from a graphics card; the language model is as fast on the CPU.
        self.load_cpu_decoder = lambda: load("conditional_decoder")
        self.model_dir = model_dir
        self.may_use_gpu = device != "cpu" and "CUDAExecutionProvider" in ort.get_available_providers()
        self.next_look = time.monotonic() + self.LOOK_AGAIN
        self.decoder = (self.gpu_decoder(model_dir) if self.may_use_gpu else None) or self.load_cpu_decoder()
        self.tok = Tokenizer.from_file(os.path.join(model_dir, "tokenizer.json"))
        self.lm_outputs = [o.name for o in self.lm.get_outputs()]
        self.voices = {}
        self.rng = np.random.default_rng()

    @property
    def device(self):
        return "gpu" if self.decoder.get_providers()[0] == "CUDAExecutionProvider" else "cpu"

    def gpu_decoder(self, model_dir):
        if free_gpu_memory() < self.GPU_FREE_MB:
            return None
        try:
            ort.set_default_logger_severity(4)
            ort.preload_dlls()
            opts = ort.SessionOptions()
            opts.log_severity_level = 4
            session = ort.InferenceSession(
                os.path.join(model_dir, "onnx", "conditional_decoder.onnx"), opts,
                providers=[("CUDAExecutionProvider", {"arena_extend_strategy": "kSameAsRequested",
                                                      "cudnn_conv_algo_search": "HEURISTIC"}), "CPUExecutionProvider"])
            session.disable_fallback()  # decode() does this, without printing to stdout
            return session if session.get_providers()[0] == "CUDAExecutionProvider" else None
        except Exception as e:
            print(f"graphics card not used: {e}", file=sys.stderr)
            return None

    def look_for_gpu(self):
        """Other programs come and go, so a card that was full at the start may have room later."""
        if not self.may_use_gpu or self.device == "gpu" or time.monotonic() < self.next_look:
            return
        self.next_look = time.monotonic() + self.LOOK_AGAIN
        self.decoder = self.gpu_decoder(self.model_dir) or self.decoder

    def decode(self, prompt_token, tokens, xvector, prompt_feat):
        def run(skip=0):  # skip: leave out this many tokens of the prompt
            speech = np.concatenate((prompt_token[:, skip:], tokens), axis=1)
            return self.decoder.run(None, {"speech_tokens": speech, "speaker_embeddings": xvector,
                                           "speaker_features": prompt_feat[:, 2 * skip:]})[0]
        if self.device == "gpu":
            # The NVIDIA library has no fast convolution for 128 to 131 tokens, and finding that out takes 10 seconds.
            total = prompt_token.shape[1] + tokens.shape[1]
            for skip in ((4,) if 128 <= total <= 131 else (0, 4)):
                try:
                    return run(skip)
                except Exception as e:
                    print(f"graphics card, prompt -{skip}: {str(e)[:200]}", file=sys.stderr)
            # Most likely the game took the graphics memory. Stay on the CPU for some minutes.
            self.decoder = None
            self.decoder = self.load_cpu_decoder()
            self.next_look = time.monotonic() + 5 * self.LOOK_AGAIN
        n = int(self.CPU_PROMPT_SECONDS * TOKENS_PER_SECOND)
        prompt_token, prompt_feat = prompt_token[:, :n], prompt_feat[:, :2 * n]
        return run()

    def add_voice(self, player, wav):
        if len(wav) < 3 * SR:
            raise ValueError("reference clip is shorter than 3 seconds")
        peak = float(np.max(np.abs(wav)))
        if peak < 0.01:
            raise ValueError("reference clip is silent")
        wav = (wav * (0.9 / peak))[None, :].astype(np.float32)
        cond, prompt_token, xvector, prompt_feat = self.encoder.run(None, {"audio_values": wav})
        # The decoder re-reads the prompt for every line. A shorter prompt is much faster, and the
        # voice itself comes from cond and xvector, which still use the whole clip.
        n = min(prompt_token.shape[1], int(self.prompt_seconds * TOKENS_PER_SECOND))
        self.voices[player] = (cond, prompt_token[:, :n], xvector, prompt_feat[:, :2 * n])

    def sample(self, logits, history, temperature, min_p, penalty):
        ids = np.unique(history)
        s = logits[ids]
        logits[ids] = np.where(s < 0, s * penalty, s / penalty)
        logits[START] = -np.inf  # above the speech codebook only STOP is meaningful
        logits[STOP + 1:] = -np.inf
        if temperature <= 0:
            return int(np.argmax(logits))
        logits = logits / temperature
        p = np.exp(logits - logits.max())
        p[p < min_p] = 0.0  # p is relative to the most likely token
        p /= p.sum()
        return int(self.rng.choice(len(p), p=p))

    def say(self, player, text, lang, exaggeration=0.5, temperature=0.0, cfg=0.0):
        cond, prompt_token, xvector, prompt_feat = self.voices[player]
        text = unicodedata.normalize("NFKD", text.strip())
        ids = np.array([self.tok.encode(f"[{lang}]{text}").ids], dtype=np.int64)
        pos = np.where(ids >= START, 0, np.arange(ids.shape[1])[None, :] - 1).astype(np.int64)
        exag = np.array([exaggeration], dtype=np.float32)
        emb = self.embed.run(None, {"input_ids": ids, "position_ids": pos, "exaggeration": exag})[0]
        # Second row without the text: guidance away from it makes the words clearer.
        batch = 2 if cfg > 0 else 1
        emb = np.repeat(emb, batch, axis=0)
        if cfg > 0:
            emb[1, ids[0] < START] = 0.0
        emb = np.concatenate((np.repeat(cond, batch, axis=0), emb), axis=1)
        past = {f"past_key_values.{l}.{k}": np.zeros((batch, HEADS, 0, HEAD_DIM), np.float32)
                for l in range(LAYERS) for k in ("key", "value")}
        mask = np.ones((batch, emb.shape[1]), np.int64)
        # Generous cap: Turkish speech is about 14 characters per second.
        limit = int(TOKENS_PER_SECOND * (2.0 + len(text) / 7.0))
        tokens = [START]
        finished = False
        for i in range(limit):
            out = self.lm.run(None, {"inputs_embeds": emb, "attention_mask": mask, **past})
            logits = out[0][0, -1].astype(np.float64)
            if cfg > 0:
                logits += cfg * (logits - out[0][1, -1])
            token = self.sample(logits, np.array(tokens), temperature, 0.05, 1.2)
            if token == STOP:
                finished = True
                break
            tokens.append(token)
            emb = self.embed.run(None, {
                "input_ids": np.array([[token]], np.int64),
                "position_ids": np.array([[i + 1]], np.int64),
                "exaggeration": exag})[0]
            emb = np.repeat(emb, batch, axis=0)
            mask = np.ones((batch, mask.shape[1] + 1), np.int64)
            for name, value in zip(self.lm_outputs[1:], out[1:]):  # the order differs between exports
                past[name.replace("present", "past_key_values")] = value
        if not finished:
            raise RuntimeError("generation did not stop")
        if len(tokens) < 6:
            raise RuntimeError("generation stopped too early")
        wav = self.decode(prompt_token, np.array([tokens[1:]], np.int64), xvector, prompt_feat)
        return trim_silence(np.squeeze(wav)[:-SR // TOKENS_PER_SECOND])  # the last token is only the end of the line


class Checker:
    """Listens to every new line with a small speech recognizer, so garbled ones never reach the game."""

    # (exaggeration, temperature, text guidance) for each attempt
    ATTEMPTS = ((0.5, 0.8, 0.5), (0.5, 0.7, 0.0), (0.7, 0.6, 0.3), (0.3, 0.5, 0.5))
    GOOD = 0.85
    REJECT = 0.75  # below this another line is made instead

    def __init__(self, model_dir, threads):
        from faster_whisper import WhisperModel
        self.model = WhisperModel(model_dir, device="cpu", compute_type="int8", cpu_threads=threads, num_workers=2)

    LAUGH = re.compile(r"(h[aeiou])\1\1|\b[ae]?(h[aeiou])\2h?\b|\b(h[aeiou])h?\W+\3h?\b|laugh|g\u00fcl(?:\u00fc\u015f|me sesi)")
    # What the recognizer writes for noise, because it learned from video subtitles.
    INVENTED = ("altyaz", "abone ol", "izledi\u011finiz i\u00e7in", "subtitle", "for watching", "subscribe")

    def transcribe(self, wav, lang):
        wav16 = np.interp(np.arange(0, len(wav), SR / 16000), np.arange(len(wav)), wav).astype(np.float32)
        parts, info = self.model.transcribe(wav16, language=lang, beam_size=1, condition_on_previous_text=False)
        return list(parts), info

    WINDOW = 1000  # 10 seconds. The model normally looks at 30, which takes almost four times as long.

    # Shown to the recognizer as if it was said just before. Without it, short orders are often misheard, above all in Turkish.
    HINTS = dict(tr=" Neredesin? Buraya gel. E\u011fil, e\u011filsene! \u00c7\u00f6mel. Z\u0131pla bakay\u0131m. Feneri kapat. Ka\u00e7 ka\u00e7! Dur, beni bekle. Kap\u0131 a\u00e7\u0131k m\u0131? Nas\u0131ls\u0131n?",
                 en=" Where are you? Come here. Crouch! Jump. Turn off your light. Wait for me.")

    def hear(self, wav, langs, expected=None, hint=False):
        """Fast recognition of a short recording: (language, how sure among langs, text, log probability, no speech)."""
        from faster_whisper.tokenizer import Tokenizer
        wav16 = np.interp(np.arange(0, len(wav), SR / 16000), np.arange(len(wav)), wav).astype(np.float32)
        if hint:
            wav16 = np.concatenate((np.zeros(3200, np.float32), wav16))  # a word right at the start is easily lost
        wav16 = wav16[:self.WINDOW * 160]
        wav16 = np.concatenate((wav16, np.zeros(self.WINDOW * 160 - len(wav16), np.float32)))
        sound = self.model.encode(self.model.feature_extractor(wav16, padding=0)[:, :self.WINDOW])
        lang, sure = langs[0], 1.0
        if len(langs) > 1:
            found = {code.strip("<|>"): p for code, p in self.model.model.detect_language(sound)[0]}
            odds = {code: found.get(code, 0.0) for code in langs}
            lang = max(odds, key=odds.get)
            sure = round(odds[lang] / max(sum(odds.values()), 1e-6), 2)
            if expected in odds and lang != expected and sure < 0.95:  # a short sentence often sounds like another language
                lang, sure = expected, 0.0
        words = Tokenizer(self.model.hf_tokenizer, True, task="transcribe", language=lang)
        before = [words.sot_prev] + words.encode(self.HINTS[lang]) if hint and lang in self.HINTS else []
        out = self.model.model.generate(sound, [before + words.sot_sequence + [words.no_timestamps]], beam_size=5 if hint else 1, max_length=80 + len(before),
                                        return_scores=True, return_no_speech_prob=True)[0]
        return lang, sure, words.decode(out.sequences_ids[0]).strip(), out.scores[0], out.no_speech_prob

    def listen(self, wav, langs, expected=None):
        lang, sure, text, odds, silence = self.hear(wav, langs, expected, hint=True)
        low = lower(text, lang)
        if any(w in low for w in self.INVENTED):
            text = low = ""
        laugh = bool(self.LAUGH.search(re.sub(r"(.)\1+", r"\1", low)))  # "ahahhaa" counts as "ahaha"
        clear = len(letters(text, lang)) >= 2 and odds > -0.9 and silence < 0.6
        return dict(lang=lang, sure=sure, text=text, clear=clear, laugh=laugh)

    def score(self, wav, text, lang):
        wanted = letters(text, lang).replace(" ", "")

        def match(heard):
            return difflib.SequenceMatcher(None, wanted, letters(heard, lang).replace(" ", "")).ratio()
        quick = match(self.hear(wav, [lang])[2])
        if quick >= self.GOOD:
            return quick
        return max(quick, match(" ".join(p.text for p in self.transcribe(wav, lang)[0])))


def make_line(cloner, checker, player, text, lang):
    if checker is None:
        return cloner.say(player, text, lang), None, 1
    best, best_score = None, 0.0
    for n, (exaggeration, temperature, cfg) in enumerate(checker.ATTEMPTS, 1):
        try:
            wav = cloner.say(player, text, lang, exaggeration, temperature, cfg)
        except RuntimeError:
            continue
        score = checker.score(wav, text, lang)
        if score > best_score:
            best, best_score = wav, score
        if score >= checker.GOOD:
            break
    if best is None or best_score < checker.REJECT:
        raise RuntimeError(f"line was not clear enough ({best_score:.2f})")
    return best, round(best_score, 2), n


def lower_priority():
    if os.name == "nt":
        import ctypes
        k = ctypes.windll.kernel32
        k.GetCurrentProcess.restype = ctypes.c_void_p
        k.SetPriorityClass(ctypes.c_void_p(k.GetCurrentProcess()), 0x4000)  # BELOW_NORMAL
    else:
        os.nice(10)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--models", required=True)
    ap.add_argument("--checker", help="folder of a faster-whisper model; lines are not checked without it")
    ap.add_argument("--threads", type=int, default=4)
    ap.add_argument("--device", choices=("auto", "cpu"), default="auto", help="auto uses an NVIDIA card when it has room")
    ap.add_argument("--rest", type=float, default=0, help="rest this many times as long as a line took, once the first lines are made; keeps a computer without a fan cool")
    ap.add_argument("--connect", type=int, metavar="PORT", help="talk to this local port instead of stdin and stdout; the first line of stdin is the password")
    ap.add_argument("--hello", action="store_true", help="only show that the connection works, then end")
    args = ap.parse_args()
    sys.stdin.reconfigure(encoding="utf-8")
    # Keep the real stdout for the protocol: native libraries print to it as well.
    source = sys.stdin
    if args.connect:
        line = socket.create_connection(("127.0.0.1", args.connect), timeout=10)
        line.settimeout(None)
        line.sendall((sys.stdin.readline().strip() + "\n").encode("ascii"))
        source, out = line.makefile("r", encoding="utf-8"), line.makefile("w", encoding="utf-8", newline="\n")
        if args.hello:
            out.write('{"event":"hello"}\n')
            out.flush()
            return 0
    else:
        out = os.fdopen(os.dup(1), "w", encoding="utf-8", newline="\n")
    os.dup2(2, 1)
    lower_priority()

    speaking = threading.Lock()

    def send(**kw):
        with speaking:
            out.write(json.dumps(kw, ensure_ascii=True) + "\n")
            out.flush()

    try:
        cloner = Cloner(args.models, args.threads, device=args.device)
        checker = Checker(args.checker, args.threads) if args.checker else None
    except Exception as e:
        send(event="error", fatal=True, message=f"{type(e).__name__}: {e}")
        return 1
    send(event="ready", device=cloner.device, listens=checker is not None)

    # A player waits for an answer, so listening does not queue behind the making of lines.
    work, to_hear = queue.Queue(), queue.Queue()

    def read():
        try:
            for line in source:
                line = line.strip().lstrip("\ufeff")
                if line:
                    try:
                        msg = json.loads(line)
                        (to_hear if msg["op"] == "listen" else work).put(msg)
                    except (ValueError, KeyError, TypeError) as e:
                        send(event="error", message=f"{type(e).__name__}: {e}")
        except OSError:  # the game is gone
            pass
        work.put({"op": "quit"})

    def listen():
        while True:
            msg = to_hear.get()
            heard = dict(lang=None)
            try:
                if checker:
                    heard = checker.listen(pcm_to_float(msg["pcm"]), msg["langs"], msg.get("expected"))
            except Exception as e:
                heard = dict(lang=msg["langs"][0], sure=0, text="", clear=False, laugh=False)
                print(f"listening failed: {e}", file=sys.stderr)
            send(event="heard", player=msg.get("player"), id=msg.get("id"), **heard)

    for job in (read, listen):
        threading.Thread(target=job, daemon=True).start()

    made, rest = 0, 0.0
    while True:
        msg = work.get()
        try:
            op, player = msg["op"], msg.get("player")
            if op == "quit":
                break
            if op == "voice":
                wav = pcm_to_float(msg["pcm"])
                cloner.add_voice(player, wav)
                lang, sure = checker.hear(wav, msg["langs"])[:2] if checker and msg.get("langs") else (None, 0)
                send(event="voice", player=player, lang=lang, sure=sure)
            elif op == "forget":
                cloner.voices.pop(player, None)
            elif op == "say":
                if player not in cloner.voices:
                    raise ValueError("no voice for this player")
                time.sleep(rest)
                cloner.look_for_gpu()
                t = time.perf_counter()
                made += 1
                wav, score, tries = make_line(cloner, checker, player, msg["text"], msg.get("lang", "tr"))
                send(event="audio", player=player, id=msg["id"], pcm=float_to_pcm(wav),
                     seconds=round(len(wav) / SR, 2), took=round(time.perf_counter() - t, 2), score=score, tries=tries, device=cloner.device)
                rest = min(15.0, args.rest * (time.perf_counter() - t)) if made > 30 else 0.0
        except Exception as e:
            send(event="error", player=msg.get("player"), id=msg.get("id"),
                 message=f"{type(e).__name__}: {e}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
