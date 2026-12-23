# radio-encoder-recoder

[![CI](https://github.com/dockev03/radio-encoder-recoder/actions/workflows/ci.yml/badge.svg)](https://github.com/dockev03/radio-encoder-recoder/actions/workflows/ci.yml)

Tableau de bord web pour l'encodeur live d'une station de radio. Le nom et le logo se paramètrent à l'installation.

Il tourne sur le PC encodeur (Linux) et s'utilise depuis n'importe quel navigateur du réseau de la régie pour :

- **monitorer le son entrant** : VU-mètre gauche/droite et forme d'onde, en temps réel ;
- **surveiller la diffusion** : état de BUTT, du flux vers AzuraCast et du titre en cours ;
- **enregistrer manuellement** l'antenne, à la manière d'Audacity : démarrage, pause, reprise, arrêt, en WAV, FLAC ou MP3 ;
- **suivre la machine** : CPU, RAM, température, réseau, watchdog audio.

---

## Aperçu

> Captures générées en mode DEV (données simulées) avec `scripts/screenshots.py`.

### Dashboard

![Dashboard : VU-mètre, état du direct, diffusion et titre en cours](docs/screenshots/dashboard.png)

### Enregistrement

![Page d'enregistrement : forme d'onde, commandes et choix du fichier](docs/screenshots/enregistrement.png)

### Explorateur de dossiers

![Explorateur de dossiers côté serveur](docs/screenshots/explorateur.png)

---

## Sommaire

- [Aperçu](#aperçu)
- [Architecture](#architecture)
- [Prérequis](#prérequis)
- [Installation](#installation)
- [Lancement](#lancement)
- [Configuration](#configuration)
- [API](#api)
- [Sécurité](#sécurité)
- [Développement](#développement)
- [Contribution](#contribution)

---

## Architecture

```
Table de mixage
      │
      ▼
Aureon 5.1 MkII (USB)
      │
      ▼
PipeWire ──► EasyEffects ──► easyeffects_source
                                   │
             ┌─────────────────────┼─────────────────────┐
             ▼                     ▼                     ▼
           BUTT             pw-cat (VU-mètre)      FFmpeg (enregistrement)
             │                     │                     │
             ▼                     └──────────┬──────────┘
        AzuraCast                             ▼
                                   Dashboard Flask (:8080)
                                              │
                                              ▼
                                  Navigateurs de la régie
```

| Élément | Rôle |
|---|---|
| `app.py` | Application Flask : page du dashboard et API JSON |
| `config.py` | Lecture de la configuration (variables d'environnement) |
| `services/audio.py` | Présence de l'Aureon (`lsusb`), d'EasyEffects (`pgrep`), niveaux audio |
| `services/audio_meter.py` | Capture `pw-cat` en tâche de fond : niveaux dB et forme d'onde |
| `services/recording.py` | Moteur d'enregistrement FFmpeg (segments + assemblage final) |
| `services/stream.py` | État de BUTT et du flux AzuraCast |
| `services/system.py` | CPU, RAM, température, uptime, réseau (`psutil`) |
| `services/watchdog.py` | Lecture de l'état du watchdog audio (`/tmp/audio-watchdog.json`) |
| `services/filesystem.py` | Explorateur de dossiers côté serveur, limité aux racines autorisées |
| `templates/`, `static/` | Interface web (HTML, CSS, JavaScript sans framework) |

### Enregistrement

- **Source** : `easyeffects_source`, 48 kHz, stéréo.
- **Pause / reprise** : chaque reprise ouvre un nouveau segment WAV dans un dossier temporaire caché (`.encoder-recording-*`), créé dans le dossier de destination. À l'arrêt, les segments sont assemblés puis encodés dans le format choisi, sans bloquer le reste du dashboard.
- **Coupure de source** : si `easyeffects_source` disparaît (redémarrage d'EasyEffects…), l'enregistrement continue : la capture est relancée chaque seconde jusqu'au retour de la source. L'état affiche « SOURCE PERDUE » et le compteur « Coupures source » s'incrémente.
- **Formats** :

| Format | Encodage |
|---|---|
| `wav` | PCM 16 bits (résolution native de la capture `pulse` de FFmpeg) |
| `flac` | FLAC, compression 5 |
| `mp3` | LAME 320 kb/s |

Au-delà de 4 Go (environ 6 h en WAV), le fichier passe automatiquement au format RF64.

- **Dossier par défaut** : `~/recordings/manual`.
- **Nom par défaut** : `enregistrement_JJMMAAAA-HHMMSS`.
- **Fichier déjà existant** : au choix, erreur, copie numérotée ou écrasement.

---

## Prérequis

### Machine encodeur (mode PROD)

> 📘 Procédure complète de préparation du poste : [docs/installation-pc-encodeur.md](docs/installation-pc-encodeur.md).

- Linux avec **PipeWire** (`pw-cat`, `pactl` via `pipewire-pulse`)
- **EasyEffects**, exposant la source `easyeffects_source`
- **FFmpeg** avec l'entrée `pulse` et l'encodeur `libmp3lame`
- **BUTT**, pour la diffusion vers AzuraCast
- `usbutils` (`lsusb`) et `procps` (`pgrep`)
- Carte son **TerraTec Aureon 5.1 MkII** (USB `0ccd:0028`)
- **Python 3.13**

Exemple sous Debian / Ubuntu :

```bash
sudo apt install python3 python3-venv ffmpeg pipewire-pulse easyeffects usbutils procps
```

### Poste de développement (mode DEV)

Seul **Python 3.13** est nécessaire. En mode DEV, l'audio (niveaux et forme d'onde), le flux et le titre en cours sont simulés.

---

## Installation

```bash
git clone https://github.com/dockev03/radio-encoder-recoder.git
cd radio-encoder-recoder/RadioEncoder.Dashboard

python3 -m venv .venv
source .venv/bin/activate          # Windows : .venv\Scripts\activate

pip install -r requirements.txt
```

---

## Lancement

### Développement

```bash
python app.py
```

Le dashboard est alors disponible sur <http://localhost:8080>.

Pour activer le debugger Flask et le rechargement automatique :

```bash
ENCODER_DASHBOARD_DEBUG=1 python app.py
# Windows (PowerShell) : $env:ENCODER_DASHBOARD_DEBUG = "1"; python app.py
```

> Avec le debugger actif, l'application n'écoute **que sur `127.0.0.1`**, quelle que soit la valeur de `ENCODER_DASHBOARD_HOST`.

### Production (encodeur)

```bash
ENCODER_DASHBOARD_MODE=PROD python app.py
```

Le dashboard est accessible depuis la régie sur `http://<ip-encodeur>:8080`.

Exemple de service **systemd utilisateur**, à placer dans `~/.config/systemd/user/encoder-dashboard.service`. Il doit tourner dans la session de l'utilisateur pour accéder à PipeWire.

```ini
[Unit]
Description=Dashboard encodeur radio
After=pipewire.service

[Service]
WorkingDirectory=%h/radio-encoder-recoder/RadioEncoder.Dashboard
Environment=ENCODER_DASHBOARD_MODE=PROD
Environment="ENCODER_STATION_NAME=Ma Radio"
Environment=ENCODER_STATION_LOGO=%h/station/logo.png
ExecStart=%h/radio-encoder-recoder/RadioEncoder.Dashboard/.venv/bin/python app.py
Restart=on-failure

[Install]
WantedBy=default.target
```

```bash
systemctl --user daemon-reload
systemctl --user enable --now encoder-dashboard

# Démarrage au boot, sans ouverture de session :
sudo loginctl enable-linger $USER
```

---

## Configuration

Toute la configuration passe par des variables d'environnement.

| Variable | Défaut | Description |
|---|---|---|
| `ENCODER_DASHBOARD_MODE` | `DEV` | `DEV` (données simulées) ou `PROD` (matériel réel) |
| `ENCODER_DASHBOARD_HOST` | `0.0.0.0` | Adresse d'écoute |
| `ENCODER_DASHBOARD_PORT` | `8080` | Port d'écoute |
| `ENCODER_DASHBOARD_DEBUG` | `0` | `1` active le debugger Flask (DEV uniquement, écoute forcée sur `127.0.0.1`) |
| `ENCODER_DASHBOARD_ALLOWED_ROOTS` | `~:/media:/mnt` | Dossiers autorisés pour l'explorateur et les enregistrements, séparés par `:` |
| `ENCODER_STATION_NAME` | `Radio` | Nom de la station affiché dans le dashboard |
| `ENCODER_STATION_LOGO` | (aucun) | Chemin du logo : PNG, JPEG, WebP ou SVG |
| `ENCODER_WATCHDOG_FILE` | `/tmp/audio-watchdog.json` | Fichier d'état écrit par le watchdog audio |

---

## API

Toutes les réponses sont en JSON. Les requêtes `POST` doivent être envoyées avec `Content-Type: application/json`, sinon elles sont refusées (`415`).

| Méthode | Route | Description |
|---|---|---|
| `GET` | `/` | Page du dashboard |
| `GET` | `/api/status` | État global : audio, réseau, flux, système, watchdog, enregistrement, titre en cours |
| `GET` | `/api/audio` | Niveaux gauche/droite (dB) et présence du signal |
| `GET` | `/api/audio/waveform` | Points de la forme d'onde |
| `GET` | `/api/recording/status` | État de l'enregistrement |
| `POST` | `/api/recording/start` | Démarre un enregistrement |
| `POST` | `/api/recording/pause` | Met en pause |
| `POST` | `/api/recording/resume` | Reprend |
| `POST` | `/api/recording/stop` | Arrête et finalise le fichier |
| `GET` | `/api/filesystem/directories?path=…` | Liste les sous-dossiers |
| `POST` | `/api/filesystem/directories` | Crée un dossier (`parent`, `name`) |

Exemple de démarrage d'enregistrement :

```bash
curl -X POST http://localhost:8080/api/recording/start \
  -H "Content-Type: application/json" \
  -d '{"directory": "~/recordings/manual", "filename": "emission", "format": "flac", "collision": "copy"}'
```

| Champ | Valeurs | Défaut |
|---|---|---|
| `directory` | Dossier sous une racine autorisée | `~/recordings/manual` |
| `filename` | Nom sans chemin, l'extension est ajoutée automatiquement | horodaté |
| `format` | `wav`, `flac`, `mp3` | `wav` |
| `collision` | `error`, `copy`, `overwrite` | `error` |

| Code | Signification |
|---|---|
| `400` | Format, mode de collision ou nom de dossier invalide |
| `403` | Dossier hors des racines autorisées, ou accès refusé |
| `409` | Fichier ou dossier existant, enregistrement déjà en cours, ou aucun enregistrement |
| `415` | Requête `POST` sans JSON |

---

## Sécurité

Le dashboard est conçu pour un **réseau local de confiance** et n'a pas d'authentification.

- **Debugger Flask** : désactivé par défaut, jamais actif en PROD. Quand il est activé, l'écoute est forcée sur `127.0.0.1`.
- **CSRF** : les `POST` doivent être envoyés en JSON. Une page tierce ouverte dans le navigateur d'un poste de la régie ne peut donc pas piloter l'enregistrement.
- **Système de fichiers** : navigation, création de dossiers et enregistrements sont limités à `ENCODER_DASHBOARD_ALLOWED_ROOTS`. Les dossiers cachés et les liens symboliques sortants sont refusés.
- **CI** : chaque PR passe par un scan [Trivy](https://trivy.dev/) (vulnérabilités, secrets, mauvaise configuration).

Recommandations côté machine :

- Ouvrir le port `8080` **uniquement au sous-réseau de la régie**, par exemple :
  ```bash
  sudo ufw allow from 192.168.1.0/24 to any port 8080 proto tcp
  ```
- Ne jamais exposer le dashboard sur Internet sans ajouter une authentification, par exemple derrière un reverse proxy ou un VPN.

---

## Développement

```bash
cd RadioEncoder.Dashboard
pip install -r requirements-dev.txt

ruff check .        # lint
pytest              # tests
```

### Captures d'écran

Les captures du README sont générées automatiquement, en mode DEV et avec un dossier personnel fictif :

```bash
playwright install chromium         # une seule fois
python scripts/screenshots.py       # écrit docs/screenshots/*.png
```

Les captures `v2-*` (dashboard .NET, son de synthèse) demandent aussi le SDK .NET 10 et FFmpeg ; sans eux, elles sont ignorées.

Le script fonctionne sous Linux, macOS et Windows.

Toute PR qui ajoute ou modifie une fonctionnalité ou l'interface doit régénérer ces captures et mettre à jour le README.

La CI GitHub Actions (`.github/workflows/ci.yml`) s'exécute sur chaque PR et chaque push sur `main` :

| Job | Contenu |
|---|---|
| `lint-test` | `ruff check` + `pytest` (Python 3.13, mode DEV) |
| `trivy` | Scan du dépôt, échec sur vulnérabilité HIGH/CRITICAL corrigeable |
| `screenshots` | Sur chaque PR : génère les captures et les joint au run (artefact `captures-pr-N`) |
| `dotnet-test` | Build et tests de l'encodeur v2 (.NET 10) |

### Encodeur v2 (.NET 10, en cours)

**Installation sur le PC encodeur :** paquet `.deb` pour Debian 13 et assistant `radio-encoder-setup`
(PC principal ou de secours) : [guide d'installation v2](docs/installation-v2.md).

Voir [`docs/cadrage.md`](docs/cadrage.md). La version Python reste en service jusqu'à la recette finale.

    cd RadioEncoder
    dotnet test

#### Dashboard

    cd RadioEncoder
    dotnet run --project src/RadioEncoder.Service   # capture, diffusion, enregistrement
    dotnet run --project src/RadioEncoder.Web       # dashboard : http://<encodeur>:8081

Les deux programmes sont séparés : arrêter ou planter le dashboard ne coupe pas la diffusion. Ils communiquent par un
socket Unix local, et doivent tourner avec le même utilisateur (ou le même groupe et le même réglage de socket).
Le port 8081 laisse le 8080 à la version Python, qui reste en service.

![Dashboard v2](docs/screenshots/v2-dashboard.png)

Les vu-mètres montrent le son d'entrée. En dessous : LUFS de l'antenne momentané, court terme et intégré, corrélation gauche/droite et indication mono.
Un bandeau signale le blanc, un canal perdu et l'opposition de phase ; un voyant **SAT** par canal signale la saturation.

![Alertes audio](docs/screenshots/v2-alertes.png)

![Automatisation](docs/screenshots/v2-automatisation.png)

**Écran TV :** `http://<encodeur>:8081/tv` affiche en plein écran, sans compte et sans commande : l'état à l'antenne,
l'enregistrement, les vu-mètres, les alertes, le titre en cours et la prochaine émission. Prévu pour un écran 16:9
avec un navigateur récent (`F11` pour le plein écran).

![Écran TV](docs/screenshots/v2-tv.png)

| Enregistrement | Choix du dossier |
|---|---|
| ![Enregistrement v2](docs/screenshots/v2-enregistrement.png) | ![Explorateur v2](docs/screenshots/v2-explorateur.png) |

| Clé | Programme | Défaut | Rôle |
|---|---|---|---|
| `Station:Name`, `Station:Logo` | Web | `Radio`, *(vide)* | Nom et logo affichés (PNG, JPEG, WebP, SVG) |
| `Urls` | Web | `http://0.0.0.0:8081` | Adresse d'écoute |
| `Dashboard:DataDirectory` | Web | *(vide)* | Dossier des comptes ; vide = `~/.local/share/radio-encoder-web` |
| `Dashboard:Socket` | Web | *(vide)* | Socket du service ; vide = même défaut que le service |
| `Api:Socket` | Service | *(vide)* | Vide = `$XDG_RUNTIME_DIR/radio-encoder/api.sock` |
| `Api:AllowedRoots` | Service | dossier personnel, `/media`, `/mnt` | Dossiers où parcourir, créer et enregistrer |

En variables d'environnement, `:` s'écrit `__` (`Station__Name`, `Api__AllowedRoots__0`).

#### État de santé

`GET http://<encodeur>:8081/health`, sans compte : `ok` ou `degraded` (diffusion demandée mais pas en direct, blanc,
canal perdu) en HTTP 200 ; `down` (service ou capture arrêtés, aucun son reçu) en HTTP 503. Le champ `requested` indique
si la diffusion est demandée ; `null` si le service est arrêté.

#### Auditeurs et prochaine émission

Le dashboard lit l'API publique d'AzuraCast (sans clé) et affiche les auditeurs connectés et le temps avant le prochain
créneau du planning, playlists planifiées comprises.

| Clé (web) | Exemple | Rôle |
|---|---|---|
| `AzuraCast:Url` | `https://radio.example.org` | Adresse d'AzuraCast ; vide = carte masquée |
| `AzuraCast:Station` | `ma_station` | Nom court ou numéro de la station |

#### Comptes et rôles

Le dashboard est visible par tous sur le réseau ; les commandes sont verrouillées. **Déverrouiller** demande de choisir
son nom, puis de saisir son code à 6 chiffres, à l'écran ou au clavier.

| Clavier | Comptes |
|---|---|
| ![Clavier numérique](docs/screenshots/v2-code.png) | ![Comptes](docs/screenshots/v2-comptes.png) |

| Rôle | Droits |
|---|---|
| Lecture | Consultation (comme sans compte, pour l'instant) |
| Opérateur | Diffusion, enregistrement, traitement du son |
| Admin | Tout, dont l'automatisation, les comptes et le journal |

**Premier lancement :** cliquer sur **Déverrouiller** et saisir le code d'installation écrit dans les logs de
`RadioEncoder.Web`. Il change à chaque lancement et ne sert plus dès que le premier administrateur existe.

- **Verrouillage :** par le bouton, après 15 min sans clic ni touche, ou au redémarrage du dashboard.
- **Erreurs :** 5 codes faux bloquent le compte 30 s, puis deux fois plus à chaque erreur, jusqu'à 15 min. Les sessions
  ouvertes continuent, et un admin débloque le compte en changeant son code.
- **Stockage :** `accounts.json` (droits `600`), dans `Dashboard:DataDirectory`. Seule une empreinte des codes y figure,
  mais un code à 6 chiffres se retrouve vite à partir d'elle : ne pas diffuser ce fichier.
- **Code du seul admin oublié :** arrêter le dashboard, supprimer `accounts.json`, relancer. Tous les comptes sont à recréer.

Le dashboard reste réservé au **réseau local de la régie** : en HTTP, les codes circulent en clair. Limiter le port `8081`
au sous-réseau, sans l'exposer sur Internet.

#### Journal des événements

Visible par les admins : comptes et codes refusés, commandes et leur auteur, coupures de diffusion, alertes audio.

![Journal des événements](docs/screenshots/v2-journal.png)

| Clé (service) | Défaut | Rôle |
|---|---|---|
| `Journal:Directory` | *(vide)* | Vide = `journal`, dans le dossier de suivi des enregistrements |
| `Journal:RetentionDays` | `90` | Nombre de jours conservés, un fichier `.jsonl` par jour |

Le service tient le journal, même si le dashboard est arrêté. À l'inverse, si le service est arrêté, les événements des
comptes ne sont que dans les logs du dashboard.

#### Enregistrement légal

Le service peut enregistrer en continu le son de l'antenne de l'encodeur, un fichier MP3 par heure
(`legal_2026-12-22_14-00-00.mp3`), puis supprimer les fichiers échus. Désactivé par défaut.

| Clé (service) | Défaut | Rôle |
|---|---|---|
| `LegalRecording:Enabled` | `false` | Activer l'enregistrement légal |
| `LegalRecording:Directory` | `~/recordings/legal` | Dossier des fichiers (chemin absolu) |
| `LegalRecording:RetentionDays` | `90` | Durée de conservation, de 1 à 3650 jours |
| `LegalRecording:BitrateKbps` | `128` | Débit MP3, de 32 à 320 |

- **Durée de conservation :** à vérifier dans la convention Arcom de la station.
- **Place disque :** environ 1,4 Go par jour à 128 kb/s, soit 125 Go pour 90 jours.
- **Contenu :** seulement le son qui passe par l'encodeur. Ce qu'AzuraCast diffuse de lui-même hors direct n'y est pas.
- **Purge :** au démarrage et à chaque changement d'heure, sur les seuls fichiers `legal_*.mp3`. Elle se fie à l'horloge
  de la machine : la garder synchronisée (NTP). Rien n'est purgé si la fonction est désactivée.
- **Panne** (disque plein, dossier absent) : nouvel essai automatique, journal, dashboard et alerte à distance.
  La diffusion continue, et aucun fichier n'est supprimé avant son échéance.

#### Fichier de secours

Pendant la diffusion, si l'entrée reste muette, un fichier audio local (MP3, WAV, FLAC…) part à l'antenne en boucle,
depuis son début. Il s'arrête dès que le son revient. Désactivé par défaut.

| Clé (service) | Défaut | Rôle |
|---|---|---|
| `BackupFile:Path` | *(vide)* | Chemin absolu du fichier ; vide = désactivé |
| `BackupFile:SilenceSeconds` | `5` | Durée de blanc avant de le lancer, de 1 à 3600 s |

![Fichier de secours à l'antenne](docs/screenshots/v2-secours.png)

- **Seuil :** `Meter:SilenceDb` (-50 dBFS), sur les deux canaux. Un souffle ou un ronflement plus fort empêche le
  départ du fichier ; un simple claquement l'arrête, et il faut alors une nouvelle durée de blanc complète.
- **Son :** le fichier ne passe pas par le traitement du son. Le préparer au niveau de l'antenne.
- **Enregistrements :** il figure dans l'enregistrement « Antenne », le légal et le LUFS, pas dans le « Brut ».
- **Carte son perdue :** le fichier n'est pas lancé, la diffusion se déconnecte après 10 s.
- **Contrôle :** le fichier est essayé au lancement et à chaque modification. S'il est inutilisable, le son d'entrée
  reste à l'antenne ; dashboard, journal et alerte à distance le signalent.

#### PC de secours

Un second PC, avec le même logiciel et sa propre carte son reliée au X32, surveille le `/health` du PC principal. Si la
diffusion du principal est demandée mais coupée, ou s'il ne répond plus, le second prend l'antenne au bout de 15 s.
**Tout se règle sur le PC de secours** ; le principal doit seulement être à jour.

| Clé (service du PC de secours) | Défaut | Rôle |
|---|---|---|
| `Standby:PrimaryUrl` | *(vide)* | Dashboard du principal, par exemple `http://192.168.1.10:8081` ; vide = désactivé |
| `Standby:DelaySeconds` | `15` | Durée de panne avant de prendre l'antenne, de 5 à 3600 s |

Sur le PC de secours, renseigner aussi `Capture:Source` et les mêmes réglages `Stream` (serveur, point de montage, codec,
débit), sans `Stream:AutoStart` ni diffusion automatique par webhook. Il doit pouvoir joindre le port `8081` du principal.

![PC de secours à l'antenne](docs/screenshots/v2-pc-secours.png)

**Rendre l'antenne au principal :** vérifier qu'il est réparé et que sa diffusion est demandée, puis cliquer sur
**Arrêter la diffusion** sur le dashboard du PC de secours. Le principal se reconnecte en 30 s au plus ; AzuraCast diffuse
sa programmation entre-temps. Le secours reste suspendu jusqu'à ce que le principal soit de nouveau en direct.

| Situation | Réaction |
|---|---|
| Diffusion arrêtée volontairement sur le principal | Le secours ne prend pas l'antenne |
| Principal revenu alors que le secours est en direct | Le secours garde l'antenne |
| Principal revenu avant que le secours soit en direct | Le secours abandonne après la même durée |
| Dashboard du principal arrêté, ou réseau coupé entre les deux PC | Le secours essaie, mais le serveur refuse une 2ᵉ source sur un point de montage occupé |
| Blanc sur le principal | Pas de prise d'antenne : c'est le rôle du fichier de secours |
| Fin d'émission pendant que le secours est à l'antenne | L'arrêter à la main : il ne suit ni le principal ni AntennaLive |
| Coupure de courant générale | Le secours se souvient que la diffusion était demandée |

Le principal ne surveille pas le secours : vérifier de temps en temps que celui-ci affiche « SECOURS PRÊT » pendant un direct.

#### Diffusion

Le service capture le son, l'encode avec FFmpeg et l'envoie à Icecast ou AzuraCast. Il se reconnecte sans limite.
Réglages dans `appsettings.json`, ou en variables d'environnement (`Stream__Host`, `Capture__Source`…) :

| Clé | Défaut | Rôle |
|---|---|---|
| `Capture:Source` | *(vide)* | Source audio (`pactl list short sources`) ; vide = capture désactivée |
| `Capture:InputFormat` | `pulse` | Format d'entrée FFmpeg (`pulse`, `alsa`…) |
| `Capture:FfmpegPath` | `ffmpeg` | Chemin de FFmpeg |
| `Stream:AutoStart` | `false` | Diffuser dès le lancement du service |
| `Stream:Host`, `Stream:Port` | *(vide)*, `8005` | Serveur de diffusion |
| `Stream:Tls` | `false` | Connexion chiffrée ; sans elle, le mot de passe circule en clair sur le réseau |
| `Stream:Mount` | `/` | Point de montage |
| `Stream:Username` | `source` | Identifiant |
| `Stream:PasswordFile` | *(vide)* | Fichier contenant le mot de passe (`chmod 600`), relu à chaque connexion |
| `Stream:StationName` | `Radio` | Nom annoncé au serveur |
| `Stream:Codec` | `Mp3` | `Mp3`, `Aac` ou `Opus` |
| `Stream:BitrateKbps` | `192` | Débit, de 32 à 320 |

| Panne | Réaction |
|---|---|
| Coupure réseau | Nouvel essai après 1, 2, 5, 10, puis toutes les 30 s |
| Serveur figé | Connexion coupée après 10 s d'envoi bloqué, soit environ 20 s avec les tampons réseau |
| Identifiants refusés (401) | Un essai par minute |
| Point de montage occupé ou accès refusé (403) | Un essai toutes les 10 s ; Liquidsoap (AzuraCast) peut fermer la connexion sans code 403, ce cas suit alors les délais d'une coupure |
| Plus de son en entrée | Capture relancée ; après 10 s sans son, déconnexion jusqu'à son retour |

La diffusion reprend toujours en direct, sans rejouer le son de la coupure.

Elle se démarre et s'arrête aussi depuis le dashboard. Le dernier choix est conservé après un redémarrage du service ;
avec `Stream:AutoStart=true`, la diffusion reprend à chaque lancement, même après un arrêt manuel.

#### Webhooks AntennaLive

AntennaLive peut démarrer la diffusion et l'enregistrement à la prise d'antenne, les arrêter au rendu, et envoyer la
liste des titres. Le service écoute alors sur un port dédié, **fermé par défaut** :

| Clé | Défaut | Rôle |
|---|---|---|
| `Webhook:Url` | *(vide)* | Adresse d'écoute, par exemple `http://0.0.0.0:8082` ; vide = aucun port ouvert |
| `Webhook:TokenFile` | *(vide)* | Fichier contenant le jeton (16 caractères au moins), relu à chaque appel |

Créer le jeton et ouvrir le port au seul poste d'antenne :

```bash
(umask 077 && openssl rand -hex 32 > ~/.config/radio-encoder-webhook.token)
sudo ufw allow from <IP du poste AntennaLive> to any port 8082 proto tcp
```

Dans AntennaLive (réglage des webhooks), créer deux règles identiques, l'une pour l'événement « direct » (`live.changed`),
l'autre pour le « titre » (`track.started`) :

| Champ | Valeur |
|---|---|
| Méthode | `POST` |
| Adresse | `http://<encodeur>:8082/api/webhooks/antennalive` |
| En-tête | `Authorization` : `Bearer <jeton>` |
| Corps | `{"event":"{{event}}","title":"{{title}}","artist":"{{artist}}","live":"{{live}}","time":"{{time}}"}` |

Le jeton circule **en clair** sur le réseau (HTTP) : réserver ce port au réseau de la régie.

Les automatismes se cochent dans l'onglet **Paramètres**, tous désactivés par défaut :

- **Diffusion automatique** à la prise d'antenne ;
- **Enregistrement automatique** du direct, en WAV dans le dossier par défaut (`direct_JJMMAAAA-HHMMSS.wav`) ;
- **Son** de cet enregistrement : brut ou antenne.

| Situation | Réaction |
|---|---|
| Rendu d'antenne | Seul ce que le webhook a démarré est arrêté ; une diffusion ou un enregistrement manuel continue |
| Diffusion ou enregistrement déjà en cours à la prise d'antenne | Conservé tel quel, et non arrêté au rendu |
| Automatisme décoché pendant le direct | Ce qui tourne continue jusqu'au rendu d'antenne |
| Source absente, ou enregistrement précédent en cours de finalisation | Nouvel essai toutes les 2 s tant que le direct dure |
| Webhook perdu (AntennaLive ne réessaie pas) | Démarrer ou arrêter à la main depuis le dashboard |
| Événement du direct plus ancien que le précédent (moins d'une minute) | Ignoré |

**Titres :** le dashboard affiche les 20 derniers. Pendant un enregistrement (manuel ou automatique), ils sont aussi
écrits dans un fichier `.csv` de même nom (position, heure, artiste, titre). AntennaLive n'envoie que les titres joués
par le **conducteur** : ceux lancés à la main sur les lecteurs A/B n'apparaissent pas.

#### Traitement du son

Le son de l'antenne peut passer par une chaîne de filtres FFmpeg (compresseur, limiteur…), activée ou coupée par un
bouton du dashboard. Le choix est conservé après un redémarrage. **Aucun preset n'est fourni** : tant que
`Processing:Filters` est vide, le bouton reste grisé et le son part tel quel.

| Clé | Défaut | Rôle |
|---|---|---|
| `Processing:Filters` | *(vide)* | Chaîne de [filtres audio FFmpeg](https://ffmpeg.org/ffmpeg-filters.html#Audio-Filters) (option `-af`) |

Exemple neutre (coupe-bas, compresseur, limiteur à -1 dBFS), à régler à l'oreille avant tout direct :

    highpass=f=80,acompressor=threshold=-20dB:ratio=3:attack=20:release=250:makeup=4dB,alimiter=limit=-1dB:level=0:latency=1

| Son | Utilisé pour |
|---|---|
| Entrée (brut) | Enregistrement « Brut », vu-mètres, forme d'onde, saturation, blanc, canal perdu, phase |
| Antenne (traité, ou brut sans traitement) | Diffusion, enregistrement « Antenne », LUFS |

| Situation | Réaction |
|---|---|
| Activation | Le son brut reste à l'antenne jusqu'au premier son traité |
| Filtre invalide, FFmpeg arrêté | Son brut à l'antenne ; nouvel essai après 5 s, 30 s, 2 min, puis toutes les 5 min |
| Traitement figé | Environ 2 s de silence, puis son brut à l'antenne et mêmes nouveaux essais |

Chaque bascule s'entend : le niveau change, et un court instant de son est répété ou sauté (environ 40 ms avec
l'exemple, plus avec des filtres à longue anticipation comme `loudnorm`).

#### Enregistrement

Le son enregistré se choisit avant de démarrer, et ne change plus jusqu'à l'arrêt :

- **Brut** (par défaut) : le son d'entrée, sans traitement ;
- **Antenne (avec traitement)** : le son envoyé à l'antenne. Si le traitement est désactivé ou en panne, c'est le son
  brut qui est enregistré ; un traitement figé laisse un manque d'environ 2 s, compté comme coupure.

Pendant l'enregistrement, le son est écrit en PCM brut (environ 690 Mo/h) dans un dossier caché `.encoder-recording-*`,
à côté du fichier final. L'encodage en WAV, FLAC ou MP3 a lieu à l'arrêt : prévoir aussi la place du fichier final.
Les commandes (démarrer, pause, reprendre, arrêter) se font depuis le dashboard.

| Clé | Défaut | Rôle |
|---|---|---|
| `Recording:Directory` | `~/recordings/manual` | Dossier par défaut (chemin absolu) |
| `Recording:StateDirectory` | `~/.local/share/radio-encoder` | Suivi des enregistrements non terminés |
| `Recording:ResumeMinutes` | `10` | Interruption maximale pour reprendre dans le même fichier |

| Panne | Réaction |
|---|---|
| Crash ou redémarrage, moins de 10 min | Reprise dans le même fichier ; un enregistrement en pause reste en pause |
| Crash ou redémarrage, au-delà | Fichier finalisé avec le son sauvé |
| Coupure de courant | Même reprise ; perte d'environ 1 s de son |
| Source perdue | L'enregistrement continue à son retour, sans silence ajouté ; la coupure est comptée |
| Disque plein ou encodage impossible | Son conservé ; nouvel essai à la demande ou au prochain lancement |
| Disque externe absent au lancement | Son conservé ; nouvel essai au prochain lancement |

#### Mesures et alertes

Le service mesure en continu le son capturé (niveaux crête, forme d'onde, corrélation gauche/droite, indicateur mono)
et le LUFS (EBU R128) du son envoyé à l'antenne : momentané, court terme et intégré. Le LUFS intégré repart de zéro au démarrage de la diffusion,
pas lors d'une reconnexion. Une panne des mesures n'arrête ni la diffusion ni l'enregistrement.

Les alertes sont écrites dans le journal, au début et à la fin, et affichées sur le dashboard, sans aucun son.

| Alerte | Condition par défaut | Réglages |
|---|---|---|
| Blanc | Deux canaux sous -50 dBFS pendant 10 s | `Meter:SilenceDb`, `Meter:SilenceSeconds` |
| Canal perdu | Un canal sous -50 dBFS, l'autre 20 dB au-dessus, pendant 10 s (hors pauses du son) | `Meter:ChannelGapDb`, `Meter:ChannelLostSeconds` |
| Saturation, par canal | 3 échantillons consécutifs à -0,1 dBFS ou plus ; maintenue 5 s | `Meter:ClippingDb`, `Meter:ClippingHoldSeconds` |
| Opposition de phase | Corrélation sous -0,5 pendant 5 s | `Meter:PhaseCorrelation`, `Meter:PhaseSeconds` |

Un réglage hors limites empêche le démarrage du service, avec un message explicite.

#### Alertes à distance

Le service envoie le début et la fin de ces alertes à un webhook (Slack, Mattermost, Discord, n8n…) : blanc, canal
perdu, diffusion coupée, retour antenne muet ou injoignable, fichier de secours à l'antenne ou inutilisable, PC de secours à l'antenne. Mettre l'adresse dans un fichier, car elle vaut mot de
passe :

```bash
(umask 077 && nano ~/.config/radio-encoder-alertes.url)
```

| Clé (service) | Défaut | Rôle |
|---|---|---|
| `Alerts:WebhookUrlFile` | *(vide)* | Fichier contenant l'adresse, relu à chaque envoi ; vide = aucune alerte |
| `Alerts:StreamDelaySeconds` | `30` | Durée sans direct avant de signaler la diffusion coupée |
| `Alerts:ReturnUrl` | *(vide)* | Flux public à écouter pendant le direct, par exemple `https://radio.example.org/listen/ma_station/radio.mp3` ; vide = pas d'écoute |
| `Alerts:ReturnDelaySeconds` | `30` | Durée muette ou injoignable avant de signaler le retour antenne |

L'écoute télécharge le flux pendant tout le direct (environ 86 Mo/h à 192 kbit/s). Si AzuraCast bascule sur une
playlist de secours, le flux n'est pas muet : ce cas n'est pas détecté.

Corps envoyé en JSON : `text`, `content`, `station`, `alert`, `active`, `time`. Trois essais, puis abandon (voir les
logs). Teams Workflows attend un autre format : passer par un relais.

---

## Contribution

Les règles complètes sont dans [`AGENTS.md`](AGENTS.md) et [`docs/ai/proposition.md`](docs/ai/proposition.md). En résumé :

- **Pas de commit direct** sur `main`, `master` ou `staging`.
- **Une branche par évolution** : `feature/etape-N-sujet`, `feature/sujet`, `fix/sujet` ou `docs/sujet`.
- **Commits** au format [Conventional Commits](https://www.conventionalcommits.org/fr/), par exemple `feat(player): …`.
- **CI au vert** avant fusion, et toute nouvelle logique arrive avec ses tests.
- **README et captures d'écran à jour** dès qu'une fonctionnalité ou l'interface change.
- **Aucun secret** dans le dépôt : variables d'environnement ou GitHub Actions Secrets.
- **Fusion des PR** par le mainteneur uniquement.
