"""Stimmen-Worker von KI-Nexus (Bauplan Musik und Stimmen, S-1): Chatterbox Multilingual v3.

Befehle kommen als JSON Lines auf stdin, Ereignisse gehen als JSON Lines auf stdout (gleiche Form wie python/voice/worker.py):
  configure  {modelDir, device}                       -> ready {sampleRate, device, loadMs}
  voice      {reference, language, exaggeration, cfg}  -> voice_changed {sampleRate, loadMs}
  speak      {id, text, sampleRate}                    -> audio {id, pcm} ... speak_done {id, cancelled}
  stop_speaking                                        -> (verwirft Ausstehendes)
  synthesize {id, text, out, reference, language, exaggeration, cfg} -> file_done {id, path, seconds}
  shutdown
reference = WAV-Datei der Stimme (Klon) oder leer für die eingebaute Stimme.
Alles, was Chatterbox erzeugt, trägt ein unhörbares Wasserzeichen (Perth von Resemble AI).
"""
import base64
import json
import os
import queue
import sys
import threading
import time
import traceback

import numpy as np

LOG = os.environ.get("KINEXUS_STIMMEN_LOG")


def log(message: str) -> None:
    if LOG:
        with open(LOG, "a", encoding="utf-8") as f:
            f.write(time.strftime("%H:%M:%S ") + message + "\n")


class Channel:
    def __init__(self) -> None:
        self._lock = threading.Lock()

    def send(self, kind: str, **fields) -> None:
        line = json.dumps({"type": kind, **fields}, ensure_ascii=False)
        with self._lock:
            sys.stdout.write(line + "\n")
            sys.stdout.flush()


def to_pcm(audio: np.ndarray, rate: int, target: int) -> bytes:
    """Float-Audio (-1..1) in 16-Bit-PCM, bei Bedarf auf die Rate des Lautsprechers umgerechnet."""
    if target and target != rate:
        import librosa
        audio = librosa.resample(audio, orig_sr=rate, target_sr=target)
    return (np.clip(audio, -1.0, 1.0) * 32767).astype(np.int16).tobytes()


class Engine:
    """Chatterbox in einem eigenen Thread: Sätze nacheinander, Abbrechen über eine Generationsnummer."""

    def __init__(self, channel: Channel) -> None:
        self._channel = channel
        self._work: queue.Queue = queue.Queue()
        self._generation = 0
        self.model = None
        self.device = "cpu"
        self.voice = {"reference": None, "language": "de", "exaggeration": 0.5, "cfg": 0.5}
        self._prepared = None  # (reference, exaggeration) der vorbereiteten Stimme
        threading.Thread(target=self._run, name="engine", daemon=True).start()

    @property
    def sample_rate(self) -> int:
        return self.model.sr if self.model else 24000

    def configure(self, message: dict) -> None:
        import torch
        from chatterbox.mtl_tts import ChatterboxMultilingualTTS
        started = time.perf_counter()
        wanted = message.get("device", "cuda")
        self.device = "cuda" if wanted != "cpu" and torch.cuda.is_available() else "cpu"
        self.model = ChatterboxMultilingualTTS.from_local(message["modelDir"], self.device, t3_model="v3")
        self._prepared = None
        self._channel.send("ready", sampleRate=self.sample_rate, device=self.device, loadMs=int((time.perf_counter() - started) * 1000))

    def set_voice(self, message: dict) -> None:
        started = time.perf_counter()
        self.voice = {
            "reference": message.get("reference") or None,
            "language": message.get("language") or "de",
            "exaggeration": float(message.get("exaggeration", 0.5)),
            "cfg": float(message.get("cfg", 0.5)),
        }
        self._prepare(self.voice)
        self._channel.send("voice_changed", sampleRate=self.sample_rate, loadMs=int((time.perf_counter() - started) * 1000))

    def _prepare(self, voice: dict) -> None:
        """Die Stimme (Klon) nur einmal einlesen, nicht bei jedem Satz."""
        key = (voice["reference"], voice["exaggeration"])
        if self._prepared == key:
            return
        if voice["reference"]:
            self.model.prepare_conditionals(voice["reference"], exaggeration=voice["exaggeration"])
        else:
            # Eingebaute Stimme: conds.pt neu laden (prepare_conditionals hat sie sonst überschrieben).
            from chatterbox.mtl_tts import Conditionals
            from pathlib import Path
            builtin = Path(self._model_dir) / "conds.pt" if hasattr(self, "_model_dir") else None
            if builtin and builtin.exists():
                self.model.conds = Conditionals.load(builtin).to(self.device)
        self._prepared = key

    def _generate(self, text: str, voice: dict) -> np.ndarray:
        self._prepare(voice)
        wav = self.model.generate(text, language_id=voice["language"], exaggeration=voice["exaggeration"], cfg_weight=voice["cfg"])
        return wav.squeeze(0).cpu().numpy()

    def speak(self, speech_id: int, text: str, target_rate: int) -> None:
        self._work.put(("speak", self._generation, speech_id, text, target_rate, dict(self.voice)))

    def synthesize(self, message: dict) -> None:
        voice = {
            "reference": message.get("reference") or None,
            "language": message.get("language") or "de",
            "exaggeration": float(message.get("exaggeration", 0.5)),
            "cfg": float(message.get("cfg", 0.5)),
        }
        self._work.put(("file", self._generation, int(message.get("id", 0)), message.get("text", ""), message["out"], voice))

    def stop(self) -> None:
        self._generation += 1
        while True:
            try:
                self._work.get_nowait()
            except queue.Empty:
                break

    def _run(self) -> None:
        while True:
            item = self._work.get()
            kind, generation, item_id = item[0], item[1], item[2]
            if kind == "speak" and generation != self._generation:
                continue
            try:
                if kind == "speak":
                    _, _, _, text, target, voice = item
                    audio = self._generate(text, voice)
                    cancelled = generation != self._generation
                    if not cancelled:
                        self._channel.send("audio", id=item_id, pcm=base64.b64encode(to_pcm(audio, self.sample_rate, target)).decode("ascii"))
                    self._channel.send("speak_done", id=item_id, cancelled=cancelled)
                else:
                    import soundfile as sf
                    _, _, _, text, out, voice = item
                    parts = [self._generate(sentence, voice) for sentence in split_text(text)]
                    pause = np.zeros(int(self.sample_rate * 0.25), dtype=np.float32)
                    audio = np.concatenate([np.concatenate([p, pause]) for p in parts]) if parts else np.zeros(1, dtype=np.float32)
                    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
                    sf.write(out, audio, self.sample_rate)
                    self._channel.send("file_done", id=item_id, path=out, seconds=round(len(audio) / self.sample_rate, 2))
            except Exception as error:  # noqa: BLE001
                log(traceback.format_exc())
                self._channel.send("error", message=f"Stimme: {error}", fatal=False)
                if kind == "speak":
                    self._channel.send("speak_done", id=item_id, cancelled=True)
                else:
                    self._channel.send("file_done", id=item_id, path="", seconds=0)


def split_text(text: str, limit: int = 280) -> list[str]:
    """Lange Texte in Sätze teilen (Chatterbox wird bei sehr langen Stücken ungenau)."""
    import re
    sentences = [s.strip() for s in re.split(r"(?<=[.!?…])\s+|\n+", text) if s.strip()]
    chunks, current = [], ""
    for sentence in sentences:
        if current and len(current) + len(sentence) + 1 > limit:
            chunks.append(current)
            current = sentence
        else:
            current = f"{current} {sentence}".strip()
    if current:
        chunks.append(current)
    return chunks


def main() -> None:
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stdin.reconfigure(encoding="utf-8")
    channel = Channel()
    engine = Engine(channel)
    channel.send("hello", pid=os.getpid())
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            message = json.loads(line)
            kind = message.get("type")
            if kind == "configure":
                engine._model_dir = message["modelDir"]
                engine.configure(message)
            elif kind == "voice":
                engine.set_voice(message)
            elif kind == "speak":
                engine.speak(int(message.get("id", 0)), message.get("text", ""), int(message.get("sampleRate", 0)))
            elif kind == "stop_speaking":
                engine.stop()
            elif kind == "synthesize":
                engine.synthesize(message)
            elif kind == "shutdown":
                break
        except Exception as error:  # noqa: BLE001
            log(traceback.format_exc())
            channel.send("error", message=str(error), fatal=kind == "configure" if "kind" in locals() else False)
    channel.send("stopped")


if __name__ == "__main__":
    main()
