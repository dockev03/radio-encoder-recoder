import os

MODE = os.getenv("ENCODER_DASHBOARD_MODE", "DEV").upper()

IS_DEV = MODE == "DEV"
IS_PROD = MODE == "PROD"

HOST = os.getenv("ENCODER_DASHBOARD_HOST", "0.0.0.0")
PORT = int(os.getenv("ENCODER_DASHBOARD_PORT", "8080"))

# Le debugger Werkzeug permet d'exécuter du code Python à distance :
# il doit être demandé explicitement et n'est jamais actif en PROD.
DEBUG = IS_DEV and os.getenv("ENCODER_DASHBOARD_DEBUG", "0") == "1"

# Identité de la station, renseignée à l'installation
STATION_NAME = os.getenv("ENCODER_STATION_NAME", "").strip() or "Radio"
STATION_LOGO = os.getenv("ENCODER_STATION_LOGO", "").strip()

# État écrit par le script de watchdog audio, externe au dashboard
WATCHDOG_FILE = (
    os.getenv("ENCODER_WATCHDOG_FILE", "").strip()
    or "/tmp/audio-watchdog.json"
)
