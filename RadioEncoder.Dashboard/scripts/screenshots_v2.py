"""
Captures du dashboard .NET (encodeur v2), appelées par screenshots.py.

Le vrai service tourne avec un son de synthèse (FFmpeg lavfi), un faux
serveur Icecast et un faux AzuraCast locaux : rien n'est lu sur la machine ni envoyé sur le réseau.
"""

import http.server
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
_DEMO_PIN = "482915"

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


SILENCE = _source("0", "0")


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


class _FakeAzuraCast(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        if "schedule" in self.path:
            body = [{"name": "Matinale", "start_timestamp": int(time.time()) + 3600}]
        else:
            body = {"listeners": {"total": 12}}

        data = json.dumps(body).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *args):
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
def _process(dll, env, log=subprocess.DEVNULL):
    process = subprocess.Popen(
        ["dotnet", str(dll)],
        cwd=dll.parent,
        env=env,
        stdout=log,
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


def _setup_code(log):
    """Code du premier lancement, écrit dans les logs du dashboard."""

    deadline = time.monotonic() + 10

    while time.monotonic() < deadline:
        if match := re.search(r"code d'installation (\d{6})", log.read_text()):
            return match[1]

        time.sleep(0.1)

    raise RuntimeError("Code d'installation absent des logs")


def _type_pin(page, title, pin):
    page.locator("#keypad-title").filter(has_text=re.compile(f"^{title}$")).wait_for()

    for digit in pin:
        page.click(f'#keypad-keys [data-key="{digit}"]')


def _choose_pin(page, pin):
    _type_pin(page, "NOUVEAU CODE", pin)
    _type_pin(page, "CONFIRMER LE CODE", pin)
    page.locator("#keypad-modal").wait_for(state="hidden")


def _create_accounts(page, code):
    """Premier administrateur, puis deux comptes de démonstration."""

    page.click("#session-button")
    page.fill("#setup-name", "Camille")
    page.click('#setup-form [type="submit"]')
    _type_pin(page, "CODE D'INSTALLATION", code)
    _choose_pin(page, _DEMO_PIN)

    page.click('[data-page="accounts-page"]')

    for name, role in (("Studio", "operator"), ("Invité", "viewer")):
        page.fill("#account-name", name)
        page.select_option("#account-role", role)
        page.click('#account-form [type="submit"]')
        _choose_pin(page, _DEMO_PIN)
        page.locator(".account-row", has_text=name).wait_for()


def capture(browser, viewport, home, take):
    """take(page, nom, full_page) enregistre une capture."""

    dlls = _build()

    password = home / "icecast-password"
    password.write_text("demo\n")

    token = home / "webhook-token"
    token.write_text(_WEBHOOK_TOKEN + "\n")

    backup = home / "secours.wav"
    subprocess.run(
        ["ffmpeg", "-v", "error", "-f", "lavfi", "-i", "sine=440:duration=5", "-y", str(backup)],
        check=True,
    )

    with (
        _Server(("127.0.0.1", 0), _FakeIcecast) as icecast,
        _Server(("127.0.0.1", 0), _FakeAzuraCast) as azuracast,
    ):
        threading.Thread(target=icecast.serve_forever, daemon=True).start()
        threading.Thread(target=azuracast.serve_forever, daemon=True).start()

        base = {
            **os.environ,
            "HOME": str(home),
            "XDG_RUNTIME_DIR": str(home.parent / "run"),
            "DOTNET_CLI_HOME": str(home),
        }

        service_env = {
            **base,
            "BackupFile__Path": str(backup),
            "Capture__InputFormat": "lavfi",
            "LegalRecording__Enabled": "true",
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
            "AzuraCast__Url": f"http://127.0.0.1:{azuracast.server_address[1]}",
            "AzuraCast__Station": "ma_station",
        }

        web_log = home / "web.log"

        with web_log.open("w") as log, _process(dlls["Web"], web_env, log):
            _wait_for(WEB_URL, lambda _: True)

            page = browser.new_page(viewport=viewport)

            with _process(dlls["Service"], {**service_env, "Capture__Source": NORMAL}):
                _wait_for(f"{WEB_URL}/api/status", lambda body: '"state":"live"' in body)

                _announce_titles()

                page.goto(WEB_URL)
                _create_accounts(page, _setup_code(web_log))
                take(page, "v2-comptes", True)

                # Verrouiller, puis se tromper de code avant le bon
                page.click("#session-button")
                page.locator("#session-button.locked").wait_for()
                page.locator("#stream-toggle:disabled").wait_for()
                page.click("#session-button")
                page.click(".user-button >> text=Camille")
                _type_pin(page, "CAMILLE", "000000")
                page.locator("#keypad-error").filter(has_text="Code incorrect").wait_for()
                _type_pin(page, "CAMILLE", _DEMO_PIN[:3])
                take(page, "v2-code", False)
                page.keyboard.type(_DEMO_PIN[3:])
                page.locator("#session-button:not(.locked)").wait_for()

                page.once("dialog", lambda dialog: dialog.accept())
                page.click("#processing-toggle:not([disabled])")
                page.locator("#processing-status").filter(has_text=re.compile("^ACTIF$")).wait_for()
                # Le LUFS court terme demande 3 s de son.
                # (wait_for_function est refusé par la CSP de la page.)
                page.locator("#lufs-short-term").filter(has_text=re.compile(r"\d")).wait_for()
                page.locator("#azuracast-listeners").filter(has_text="12").wait_for()
                page.locator("#backup-status").filter(has_text=re.compile("^PRÊT")).wait_for()
                page.locator("#legal-status").filter(has_text=re.compile("^EN COURS")).wait_for()
                take(page, "v2-dashboard", True)

                tv = browser.new_page(viewport={"width": 1920, "height": 1080})
                tv.goto(f"{WEB_URL}/tv")
                tv.locator("#title").filter(has_text=" - ").wait_for()
                tv.locator("#lufs-short-term").filter(has_text=re.compile(r"\d")).wait_for()
                take(tv, "v2-tv", False)
                tv.close()

                page.click('[data-page="settings-page"]')
                page.locator("#auto-broadcast:enabled").check()
                page.locator("#auto-record:enabled").check()
                take(page, "v2-automatisation", True)
                page.locator("#auto-record:enabled").uncheck()
                page.locator("#auto-broadcast:enabled").uncheck()

                page.click('[data-page="journal-page"]')
                page.locator("#journal-list tr", has_text="Automatisation").first.wait_for()
                take(page, "v2-journal", True)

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

            with _process(dlls["Service"], {**service_env, "Capture__Source": SILENCE}):
                _wait_for(f"{WEB_URL}/api/audio", lambda body: '"backup_active":true' in body)

                page.goto(WEB_URL)
                page.locator("#backup-status").filter(has_text=re.compile("^À L'ANTENNE$")).wait_for()
                take(page, "v2-secours", True)

            # PC de secours : le principal était en direct, puis ne répond plus.
            state = home / ".local/share/radio-encoder"
            state.mkdir(parents=True, exist_ok=True)
            (state / "standby.armed").touch()
            standby_env = {
                **service_env,
                "Capture__Source": NORMAL,
                "Standby__DelaySeconds": "5",
                "Standby__PrimaryUrl": "http://127.0.0.1:9",
                "Stream__AutoStart": "false",
            }

            with _process(dlls["Service"], standby_env):
                _wait_for(f"{WEB_URL}/api/audio", lambda body: '"standby_active":true' in body)

                page.goto(WEB_URL)
                page.locator("#standby-status").filter(has_text=re.compile("^INJOIGNABLE")).wait_for()
                page.locator("#on-air.online").wait_for()
                take(page, "v2-pc-secours", True)

        azuracast.shutdown()
        icecast.shutdown()
