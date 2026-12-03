"""Protokoll (Bauplan N4): macht aus einer Aufnahme Wörter mit Zeit und, falls eingerichtet, Sprecher-Abschnitte.

Aufruf durch KI-Nexus: eine JSON-Zeile auf stdin, z.B.
  {"audio": "...", "whisper": "models/voice/whisper-large-v3-turbo", "language": "de", "speakers": -1,
   "segmentation": "models/voice/sprecher/segmentation.onnx", "embedding": "models/voice/sprecher/embedding.onnx"}
Antwort auf stdout, eine JSON-Zeile pro Meldung:
  {"type": "progress", "stage": "transkript" | "sprecher", "percent": 42}
  {"type": "result", "duration": 123.4, "words": [[start, end, "Wort"], ...], "turns": [[start, end, 0], ...], "note": "..."}
  {"type": "error", "message": "..."}
Das Zusammenführen von Wörtern und Sprechern macht die App (KiNexus.Core.Protocols.ProtocolTranscript).
"""
from __future__ import annotations

import json
import os
import sys
import traceback

SAMPLE_RATE = 16000


def send(kind: str, **values) -> None:
    print(json.dumps({"type": kind, **values}, ensure_ascii=False), flush=True)


def decode(path: str):
    """Liest wav, mp3, m4a, mp4 … mit PyAV als 16 kHz mono float32.
    Eigene Version, weil decode_audio von faster-whisper mit neuem PyAV nicht mehr läuft (metadata_errors)."""
    import av
    import numpy as np
    chunks = []
    with av.open(path, mode="r") as container:
        resampler = av.AudioResampler(format="s16", layout="mono", rate=SAMPLE_RATE)
        for frame in container.decode(audio=0):
            chunks.extend(f.to_ndarray().reshape(-1) for f in resampler.resample(frame))
        chunks.extend(f.to_ndarray().reshape(-1) for f in resampler.resample(None))
    if not chunks:
        raise ValueError("In der Datei ist keine Tonspur.")
    return np.concatenate(chunks).astype(np.float32) / 32768


def load_whisper(path: str):
    from faster_whisper import WhisperModel
    import numpy as np
    try:
        model = WhisperModel(path, device="cuda", compute_type="int8_float16")
        # CUDA-Fehler (z.B. cublas fehlt) kommen erst beim Rechnen: einmal kurz aufwärmen.
        list(model.transcribe(np.zeros(SAMPLE_RATE, dtype=np.float32), language="de")[0])
        return model
    except Exception as error:  # noqa: BLE001  (keine Grafikkarte oder kein Platz: Prozessor)
        print(f"Grafikkarte geht nicht ({error}), nehme den Prozessor.", file=sys.stderr)
        return WhisperModel(path, device="cpu", compute_type="int8", cpu_threads=max(1, (os.cpu_count() or 4) - 1))


def transcribe(audio, request: dict) -> list:
    model = load_whisper(request["whisper"])
    duration = max(len(audio) / SAMPLE_RATE, 0.001)
    segments, _ = model.transcribe(audio, language=request.get("language") or None, beam_size=5, word_timestamps=True,
                                   vad_filter=True, condition_on_previous_text=False)
    words, last = [], -1
    for segment in segments:
        for word in segment.words or []:
            text = word.word.strip()
            if text:
                words.append([round(word.start, 2), round(word.end, 2), text])
        percent = int(min(99, segment.end / duration * 100))
        if percent != last:
            send("progress", stage="transkript", percent=percent)
            last = percent
    return words


def diarize(audio, request: dict) -> tuple[list, str | None]:
    segmentation, embedding = request.get("segmentation"), request.get("embedding")
    if not segmentation or not embedding or not os.path.exists(segmentation) or not os.path.exists(embedding):
        return [], "Sprecher nicht getrennt: Modelle fehlen (scripts\\setup-protokoll.ps1)."
    try:
        # Windows hat in System32 ein altes onnxruntime.dll (1.17). sherpa-onnx braucht das aus dem Paket onnxruntime:
        # zuerst mit vollem Pfad laden, dann nimmt sherpa dieses.
        import ctypes
        import onnxruntime
        capi = os.path.join(os.path.dirname(onnxruntime.__file__), "capi")
        os.add_dll_directory(capi)
        ctypes.WinDLL(os.path.join(capi, "onnxruntime.dll"))
        import sherpa_onnx
    except ImportError:
        return [], "Sprecher nicht getrennt: sherpa-onnx fehlt (scripts\\setup-protokoll.ps1)."

    speakers = int(request.get("speakers") or -1)
    config = sherpa_onnx.OfflineSpeakerDiarizationConfig(
        segmentation=sherpa_onnx.OfflineSpeakerSegmentationModelConfig(
            pyannote=sherpa_onnx.OfflineSpeakerSegmentationPyannoteModelConfig(model=segmentation)),
        embedding=sherpa_onnx.SpeakerEmbeddingExtractorConfig(model=embedding),
        clustering=sherpa_onnx.FastClusteringConfig(num_clusters=speakers if speakers > 0 else -1, threshold=0.5),
        min_duration_on=0.3,
        min_duration_off=0.5,
    )
    if not config.validate():
        return [], "Sprecher nicht getrennt: Die Modelle passen nicht."

    def progress(done: int, total: int) -> int:
        send("progress", stage="sprecher", percent=int(done * 100 / max(total, 1)))
        return 0

    result = sherpa_onnx.OfflineSpeakerDiarization(config).process(audio, callback=progress).sort_by_start_time()
    return [[round(r.start, 2), round(r.end, 2), int(r.speaker)] for r in result], None


def diarize_in_child(request: dict) -> tuple[list, str | None]:
    """Sprecher trennen in einem eigenen Prozess: sherpa-onnx bringt ein neueres onnxruntime mit als faster-whisper,
    beide im selben Prozess stürzen ab (Zugriffsverletzung)."""
    import subprocess
    segmentation, embedding = request.get("segmentation"), request.get("embedding")
    if not segmentation or not embedding or not os.path.exists(segmentation) or not os.path.exists(embedding):
        return [], "Sprecher nicht getrennt: Modelle fehlen (scripts\\setup-protokoll.ps1)."
    child = subprocess.Popen([sys.executable, "-X", "utf8", os.path.abspath(__file__), "--sprecher"], stdin=subprocess.PIPE,
                             stdout=subprocess.PIPE, stderr=sys.stderr, text=True, encoding="utf-8")
    child.stdin.write(json.dumps(request) + "\n")
    child.stdin.close()
    turns, note = [], "Sprecher nicht getrennt: Fehler beim Trennen (Details im Log)."
    for line in child.stdout:
        if not line.startswith("{"):
            continue
        message = json.loads(line)
        if message.get("type") == "turns":
            turns, note = message["turns"], message.get("note")
        else:
            print(line.strip(), flush=True)  # Fortschritt weitergeben
    child.wait()
    return turns, note


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    try:
        request = json.loads(sys.stdin.readline())
        audio = decode(request["audio"])
        if "--sprecher" in sys.argv:
            turns, note = diarize(audio, request)
            send("turns", turns=turns, note=note)
            return 0
        words = transcribe(audio, request)
        turns, note = diarize_in_child(request)
        send("result", duration=round(len(audio) / SAMPLE_RATE, 2), words=words, turns=turns, note=note)
        return 0
    except Exception as error:  # noqa: BLE001
        print(traceback.format_exc(), file=sys.stderr)
        send("error", message=str(error))
        return 1


if __name__ == "__main__":
    sys.exit(main())
