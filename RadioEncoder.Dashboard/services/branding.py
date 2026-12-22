from pathlib import Path

LOGO_EXTENSIONS = (".png", ".jpg", ".jpeg", ".webp", ".svg")


def resolve_logo(path):
    """Chemin du logo s'il est exploitable, sinon None."""

    if not path:
        return None

    logo = Path(path).expanduser()

    if logo.suffix.lower() not in LOGO_EXTENSIONS or not logo.is_file():
        return None

    return logo.resolve()
