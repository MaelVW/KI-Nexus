"""M-0 (Bauplan Musik und Stimmen): ACE-Step 1.5 Turbo über ComfyUI, ein Lied mit deutschem Gesang und ein Instrumental.

Aufruf (aus dem Projektordner):
  engines\\comfyui\\.venv\\Scripts\\python.exe python\\video\\m0_musik_test.py <ausgabeordner>
Startet ComfyUI auf Port 8197 (eigene Pfade-Datei), schickt die Workflow-Vorlage der App und misst Zeit und VRAM.
"""
import json
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PORT = 8197
TEMPLATE = ROOT / "src" / "KiNexus.Engines" / "Video" / "Workflows" / "ace-step15-musik.json"

SONGS = [
    {
        "name": "lied_de",
        "tags": "german pop, female vocals, acoustic guitar, piano, warm, uplifting",
        "lyrics": "[verse]\nDer Morgen kommt ganz leise,\ndas Licht fällt durch das Fenster,\nich mach mich auf die Reise\n\n"
                  "[chorus]\nHeute ist ein guter Tag,\nweil ich dich bei mir hab,\nheute ist ein guter Tag",
        "seconds": 45, "bpm": 110, "key": "G major", "language": "de",
    },
    {
        "name": "instrumental",
        "tags": "lofi hip hop, mellow piano, soft drums, vinyl crackle, relaxed",
        "lyrics": "[Instrumental]",
        "seconds": 30, "bpm": 85, "key": "A minor", "language": "en",
    },
]


def call(path: str, body: dict | None = None) -> dict:
    data = json.dumps(body).encode() if body is not None else None
    request = urllib.request.Request(f"http://127.0.0.1:{PORT}{path}", data=data, headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(request, timeout=30) as response:
        return json.loads(response.read() or b"{}")


def main() -> None:
    out = Path(sys.argv[1]).resolve()
    out.mkdir(parents=True, exist_ok=True)
    music = ROOT / "models" / "music"
    paths = out / "paths.yaml"
    paths.write_text(f'kinexus_musik:\n  base_path: "{music.as_posix()}"\n  diffusion_models: diffusion_models\n  text_encoders: text_encoders\n  vae: vae\n',
                     encoding="utf-8")
    comfy = ROOT / "engines" / "comfyui"
    log = open(out / "comfyui.log", "w", encoding="utf-8")
    process = subprocess.Popen([sys.executable, "-s", str(comfy / "main.py"), "--listen", "127.0.0.1", "--port", str(PORT), "--disable-auto-launch",
                                "--offline", "--extra-model-paths-config", str(paths), "--output-directory", str(out), "--cache-none",
                                "--temp-directory", str(out / "temp"), "--user-directory", str(out / "user")],
                               cwd=comfy, stdout=log, stderr=subprocess.STDOUT)
    try:
        for _ in range(120):
            try:
                call("/system_stats")
                break
            except OSError:
                time.sleep(1)
        results = []
        for song in SONGS:
            workflow = json.loads(TEMPLATE.read_text(encoding="utf-8"))
            prompt = workflow["4"]["inputs"]
            prompt.update(tags=song["tags"], lyrics=song["lyrics"], duration=float(song["seconds"]), bpm=song["bpm"], keyscale=song["key"],
                          language=song["language"], seed=1234)
            workflow["6"]["inputs"]["seconds"] = float(song["seconds"])
            workflow["8"]["inputs"]["seed"] = 1234
            workflow["10"]["inputs"]["filename_prefix"] = f"m0/{song['name']}"
            started = time.perf_counter()
            prompt_id = call("/prompt", {"prompt": workflow})["prompt_id"]
            while True:
                history = call(f"/history/{prompt_id}")
                if prompt_id in history:
                    entry = history[prompt_id]
                    break
                time.sleep(2)
            took = time.perf_counter() - started
            status = entry.get("status", {})
            files = [f["filename"] for o in entry.get("outputs", {}).values() for v in o.values() if isinstance(v, list) for f in v if isinstance(f, dict) and "filename" in f]
            results.append({"song": song["name"], "seconds": song["seconds"], "tookS": round(took, 1), "status": status.get("status_str"), "files": files,
                            "messages": [m[0] for m in status.get("messages", [])]})
        stats = call("/system_stats")
        print(json.dumps({"results": results, "devices": stats.get("devices")}, ensure_ascii=False, indent=1))
    finally:
        process.terminate()
        process.wait(timeout=20)
        log.close()


if __name__ == "__main__":
    main()
