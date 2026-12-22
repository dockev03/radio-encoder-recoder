import pytest

import app as app_module
from services.branding import resolve_logo


@pytest.fixture
def client():
    app_module.app.config["TESTING"] = True

    return app_module.app.test_client()


def test_nom_de_la_station_affiche_et_echappe(client, monkeypatch):
    monkeypatch.setattr(app_module, "STATION_NAME", "Radio <Test>")

    page = client.get("/").get_data(as_text=True)

    assert "Radio &lt;Test&gt;" in page
    assert "Radio <Test>" not in page


def test_sans_logo(client, monkeypatch):
    monkeypatch.setattr(app_module, "STATION_LOGO", "")

    assert "/station/logo" not in client.get("/").get_data(as_text=True)
    assert client.get("/station/logo").status_code == 404


def test_logo_servi(client, monkeypatch, tmp_path):
    logo = tmp_path / "logo.svg"
    logo.write_text('<svg xmlns="http://www.w3.org/2000/svg"/>')
    monkeypatch.setattr(app_module, "STATION_LOGO", str(logo))

    assert "/station/logo" in client.get("/").get_data(as_text=True)

    with client.get("/station/logo") as response:
        assert response.status_code == 200
        assert response.mimetype == "image/svg+xml"
        assert "sandbox" in response.headers["Content-Security-Policy"]


@pytest.mark.parametrize("name", ["secret.txt", "absent.png"])
def test_logo_refuse(tmp_path, name):
    (tmp_path / "secret.txt").write_text("x")

    assert resolve_logo(str(tmp_path / name)) is None
