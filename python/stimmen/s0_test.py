"""S-0 (Bauplan Musik und Stimmen): Chatterbox Multilingual v3 auf Deutsch, mit Standardstimme und geklonter Stimme.

Aufruf (in python/stimmen):  .venv\\Scripts\\python.exe s0_test.py <modellordner> <ausgabeordner> [referenz.wav]
Misst Ladezeit, Rechenzeit pro Satz (RTF = Rechenzeit / Audiolänge) und den höchsten VRAM-Verbrauch.
"""
import json
import sys
import time
from pathlib import Path

import soundfile as sf
import torch
from huggingface_hub import snapshot_download

FILES = ["ve.pt", "t3_mtl23ls_v3.safetensors", "s3gen.pt", "grapheme_mtl_merged_expanded_v1.json", "conds.pt", "Cangjie5_TC.json"]
SENTENCES = [
    "Grüezi! Ich bin die Stimme von KI-Nexus und spreche jetzt Deutsch.",
    "Heute ist ein schöner Tag, um etwas Neues auszuprobieren. Wie klinge ich für dich?",
]


def main() -> None:
    model_dir, out_dir = Path(sys.argv[1]), Path(sys.argv[2])
    reference = sys.argv[3] if len(sys.argv) > 3 else None
    out_dir.mkdir(parents=True, exist_ok=True)
    started = time.perf_counter()
    snapshot_download("ResembleAI/chatterbox", local_dir=model_dir, allow_patterns=FILES)
    download_s = time.perf_counter() - started

    from chatterbox.mtl_tts import ChatterboxMultilingualTTS
    device = "cuda" if torch.cuda.is_available() else "cpu"
    torch.cuda.reset_peak_memory_stats() if device == "cuda" else None
    started = time.perf_counter()
    model = ChatterboxMultilingualTTS.from_local(model_dir, device, t3_model="v3")
    load_s = time.perf_counter() - started

    results = []
    for voice, prompt in [("standard", None), ("klon", reference)]:
        if voice == "klon" and not prompt:
            continue
        for i, text in enumerate(SENTENCES):
            started = time.perf_counter()
            wav = model.generate(text, language_id="de", audio_prompt_path=prompt)
            took = time.perf_counter() - started
            audio = wav.squeeze(0).cpu().numpy()
            seconds = len(audio) / model.sr
            path = out_dir / f"{voice}_{i + 1}.wav"
            sf.write(path, audio, model.sr)
            results.append({"voice": voice, "file": str(path), "audioS": round(seconds, 2), "tookS": round(took, 2), "rtf": round(took / seconds, 2)})

    print(json.dumps({
        "device": device,
        "gpu": torch.cuda.get_device_name(0) if device == "cuda" else None,
        "torch": torch.__version__,
        "sampleRate": model.sr,
        "downloadS": round(download_s, 1),
        "loadS": round(load_s, 1),
        "peakVramGb": round(torch.cuda.max_memory_allocated() / 1e9, 2) if device == "cuda" else None,
        "results": results,
    }, ensure_ascii=False, indent=1))


if __name__ == "__main__":
    main()
