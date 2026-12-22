"""
Captures du dashboard .NET (encodeur v2), appelées par screenshots.py.

Le vrai service tourne avec un son de synthèse (FFmpeg lavfi) et un faux
serveur Icecast local : rien n'est lu sur la machine ni envoyé sur le réseau.
"""

import json
import os
import re
import shutil
import socketserver
import subprocess
import tempfile
import threading
import time
import urllib.request
from contextlib import contextmanager
from pathlib import Path

SOLUTION_DIRECTORY = Path(__file__).resolve().parent.parent.parent / "RadioEncoder"

WEB_URL = "http://127.0.0.1:8781"
WEBHOOK_URL = "http://127.0.0.1:8782"
_WEBHOOK_TOKEN = "jeton-de-demonstration"

_TITLES = [("Les Fréquences", "Matin clair"), ("Studio B", "Retour d'antenne")]


def _announce_titles():
    """Simule les webhooks d'AntennaLive."""

    for artist, title in _TITLES:
        request = urllib.request.Request(
            f"{WEBHOOK_URL}/api/webhooks/antennalive",
            data=json.dumps(
                {"event": "track.started", "artist": artist, "title": title}
            ).encode(),
            headers={
                "Authorization": f"Bearer {_WEBHOOK_TOKEN}",
                "Content-Type": "application/json",
            },
        )

        with urllib.request.urlopen(request, timeout=5):
            pass


def _source(left, right):
    return f"aevalsrc=exprs='{left}|{right}':s=48000,arealtime"


_WAVE = "sin(2*PI*440*t)*(0.55+0.4*sin(2*PI*0.7*t))"

NORMAL = _source(f"0.35*{_WAVE}", f"0.3*{_WAVE}")

# Gauche écrêté et droite en opposition de phase
ALERTS = _source(f"1.6*{_WAVE}", f"-0.4*{_WAVE}")


# Preset de démonstration, identique à l'exemple du README
FILTERS = (
    "highpass=f=80,"
    "acompressor=threshold=-20dB:ratio=3:attack=20:release=250:makeup=4dB,"
    "alimiter=limit=-1dB:level=0:latency=1"
)


class _FakeIcecast(socketserver.BaseRequestHandler):
    def handle(self):
        request = b""
        while b"\r\n\r\n" not in request:
            data = self.request.recv(4096)
            if not data:
                return
            request += data

        self.request.sendall(b"HTTP/1.1 200 OK\r\n\r\n")

        while self.request.recv(65536):
            pass


class _Server(socketserver.ThreadingTCPServer):
    daemon_threads = True


def available():
    return all(shutil.which(tool) for tool in ("dotnet", "ffmpeg"))


def _wait_for(url, ready, timeout=30):
    deadline = time.monotonic() + timeout

    while time.monotonic() < deadline:
        try:
            with urllib.request.urlopen(url, timeout=2) as response:
                if ready(response.read().decode()):
                    return
        except OSError:
            pass

        time.sleep(0.2)

    raise RuntimeError(f"Pas de réponse attendue de {url}")


@contextmanager
def _process(dll, env):
    process = subprocess.Popen(
        ["dotnet", str(dll)],
        cwd=dll.parent,
        env=env,
        stdout=subprocess.DEVNULL,
    )

    try:
        yield process
    finally:
        process.terminate()
        process.wait(timeout=30)


def _build():
    output = {}

    for project in ("Service", "Web"):
        name = f"RadioEncoder.{project}"
        directory = Path(tempfile.gettempdir()) / "encoder-screenshots" / name

        subprocess.run(
            [
                "dotnet", "build",
                str(SOLUTION_DIRECTORY / "src" / name),
                "-c", "Release", "-o", str(directory), "--nologo", "-v", "quiet",
            ],
            check=True,
        )

        output[project] = directory / f"{name}.dll"

    return output


def capture(browser, viewport, home, take):
    """take(page, nom, full_page) enregistre une capture."""

    dlls = _build()

    password = home / "icecast-password"
    password.write_text("demo\n")

    token = home / "webhook-token"
    token.write_text(_WEBHOOK_TOKEN + "\n")

    with _Server(("127.0.0.1", 0), _FakeIcecast) as icecast:
        threading.Thread(target=icecast.serve_forever, daemon=True).start()

        base = {
            **os.environ,
            "HOME": str(home),
            "XDG_RUNTIME_DIR": str(home.parent / "run"),
            "DOTNET_CLI_HOME": str(home),
        }

        service_env = {
            **base,
            "Capture__InputFormat": "lavfi",
            "Processing__Filters": FILTERS,
            "Stream__AutoStart": "true",
            "Stream__Host": "127.0.0.1",
            "Stream__Port": str(icecast.server_address[1]),
            "Stream__Mount": "/direct",
            "Stream__PasswordFile": str(password),
            "Webhook__Url": WEBHOOK_URL,
            "Webhook__TokenFile": str(token),
        }

        web_env = {
            **base,
            "ASPNETCORE_URLS": WEB_URL,
            "Station__Name": "Radio Démo",
        }

        with _process(dlls["Web"], web_env):
            _wait_for(WEB_URL, lambda _: True)

            page = browser.new_page(viewport=viewport)

            with _process(dlls["Service"], {**service_env, "Capture__Source": NORMAL}):
                _wait_for(f"{WEB_URL}/api/status", lambda body: '"state":"live"' in body)

                _announce_titles()

                page.goto(WEB_URL)
                page.once("dialog", lambda dialog: dialog.accept())
                page.click("#processing-toggle:not([disabled])")
                page.locator("#processing-status").filter(has_text=re.compile("^ACTIF$")).wait_for()
                # Le LUFS court terme demande 3 s de son.
                # (wait_for_function est refusé par la CSP de la page.)
                page.locator("#lufs-short-term").filter(has_text=re.compile(r"\d")).wait_for()
                take(page, "v2-dashboard", True)

                page.click('[data-page="settings-page"]')
                page.locator("#auto-broadcast:enabled").check()
                page.locator("#auto-record:enabled").check()
                take(page, "v2-automatisation", True)
                page.locator("#auto-record:enabled").uncheck()
                page.locator("#auto-broadcast:enabled").uncheck()

                page.click('[data-page="recording-page"]')
                take(page, "v2-enregistrement", True)

                page.click("#recording-directory-browse")
                page.wait_for_selector("#directory-picker-modal:not([hidden])")
                page.click("#directory-picker-shortcuts >> text=Dossier personnel")
                take(page, "v2-explorateur", False)

            with _process(dlls["Service"], {**service_env, "Capture__Source": ALERTS}):
                _wait_for(f"{WEB_URL}/api/audio", lambda body: '"phase_inverted":true' in body)

                page.goto(WEB_URL)
                page.wait_for_selector("#audio-alerts:not([hidden])")
                take(page, "v2-alertes", True)

        icecast.shutdown()
