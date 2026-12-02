"""Führt Python-Code der KI aus (Bauplan Module N2).

Liest eine JSON-Zeile von stdin: {"code": "...", "folder": "C:\\...\\data\\code\\12"}
Schreibt am Ende genau eine JSON-Zeile nach stdout:
{"ok": true, "stdout": "...", "error": "", "images": ["...png"], "seconds": 0.4}

Schutz (weich, gegen Versehen, keine Sicherheitsgrenze): kein Netz, keine anderen Programme starten.
Die harte Grenze (Zeitlimit, Prozess beenden) setzt KI-Nexus von aussen.
"""

import contextlib
import io
import json
import os
import sys
import time
import traceback

MAX_OUTPUT = 20_000


def _blocked(*_args, **_kwargs):
    raise PermissionError("In KI-Nexus gesperrt: kein Netz und keine anderen Programme aus dem Code.")


def _install_guards():
    import socket
    import ssl  # noqa: F401 - vorher laden: ssl baut beim Import auf socket.socket auf
    import subprocess

    # Den Verbindungsaufbau sperren (die Klasse selbst muss bleiben, sonst bricht z.B. ssl).
    socket.socket.connect = _blocked  # type: ignore[method-assign]
    socket.socket.connect_ex = _blocked  # type: ignore[method-assign]
    socket.socket.sendto = _blocked  # type: ignore[method-assign]
    socket.create_connection = _blocked  # type: ignore[assignment]
    socket.getaddrinfo = _blocked  # type: ignore[assignment]
    subprocess.Popen = _blocked  # type: ignore[assignment]
    subprocess.run = _blocked  # type: ignore[assignment]
    subprocess.call = _blocked  # type: ignore[assignment]
    subprocess.check_output = _blocked  # type: ignore[assignment]
    for name in ("system", "startfile", "popen", "execv", "execve", "spawnv", "spawnve"):
        if hasattr(os, name):
            setattr(os, name, _blocked)


def _cut(text: str) -> str:
    return text if len(text) <= MAX_OUTPUT else text[:MAX_OUTPUT] + f"\n… (gekürzt, {len(text)} Zeichen)"


def main() -> None:
    request = json.loads(sys.stdin.readline())
    folder = request["folder"]
    os.makedirs(folder, exist_ok=True)
    os.chdir(folder)

    # Grosse Bibliotheken vor den Sperren laden (sie brauchen beim Import teils ctypes und Ähnliches).
    import matplotlib

    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    import numpy  # noqa: F401
    import pandas  # noqa: F401

    _install_guards()

    before = set(os.listdir(folder))
    output = io.StringIO()
    error = ""
    start = time.time()
    with contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
        try:
            exec(compile(request["code"], "<ki-code>", "exec"), {"__name__": "__main__"})
        except BaseException:  # noqa: BLE001 - auch SystemExit soll als Fehler zurückkommen
            # Den Teil aus diesem Runner weglassen (Zeile "File ...runner.py" und die Codezeile darunter).
            kept, skip = [], False
            for line in traceback.format_exc().splitlines():
                if "runner.py" in line:
                    skip = True
                    continue
                if skip and line.startswith("    "):
                    skip = False
                    continue
                skip = False
                kept.append(line)
            error = "\n".join(kept)

    images = []
    for number in plt.get_fignums():
        path = os.path.join(folder, f"diagramm-{int(time.time() * 1000)}-{number}.png")
        plt.figure(number).savefig(path, dpi=120, bbox_inches="tight")
        images.append(path)
    plt.close("all")

    created = sorted(set(os.listdir(folder)) - before)
    images += [os.path.join(folder, f) for f in created if f.lower().endswith((".png", ".jpg", ".jpeg")) and os.path.join(folder, f) not in images]
    files = [os.path.join(folder, f) for f in created if not f.lower().endswith((".png", ".jpg", ".jpeg"))]

    result = {
        "ok": error == "",
        "stdout": _cut(output.getvalue()),
        # Bei Fehlern zählt das Ende (die eigentliche Meldung), darum vorne kürzen.
        "error": error if len(error) <= 4000 else "… (gekürzt)" + chr(10) + error[-4000:],
        "images": images,
        "files": files,
        "seconds": round(time.time() - start, 2),
    }
    sys.__stdout__.write(json.dumps(result, ensure_ascii=False) + "\n")
    sys.__stdout__.flush()


if __name__ == "__main__":
    main()
