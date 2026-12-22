# Cadrage : encodeur radio v2

## Objectif

Remplacer EasyEffects, BUTT et le dashboard Python par une application unique, stable et rapide à installer.

## Choix validés

- Aucune station en dur : nom et logo paramétrés à l'installation (assistant de l'étape 13).
- C# / .NET 10, Linux (GNOME), PipeWire conservé, FFmpeg pour l'audio.
- Source : X32, sortie RCA vers l'entrée ligne d'une carte son USB.
- Diffusion en service isolé du dashboard, sans dépendance à la session GNOME.
- Traitement du son au choix : X32 ou application (preset fourni plus tard, non bloquant).
  Activé depuis le dashboard ; l'enregistrement garde le son brut ou celui de l'antenne, au choix, le LUFS mesure le son de l'antenne.
- Webhooks AntennaLive : diffusion automatique et enregistrement automatique,
  activables séparément, désactivés par défaut. Commandes manuelles toujours disponibles.
  L'enregistrement automatique aura son propre réglage : son brut ou son de l'antenne (étape 7).
- Dashboard visible sans compte, commandes verrouillées. Déverrouillage par nom et code à 6 chiffres, 15 min
  d'inactivité au plus. Rôles : lecture, opérateur, admin.
- Journal des événements local, 90 jours, réservé aux admins.
- Les titres restent envoyés à AzuraCast par AntennaLive, pas par l'encodeur.
- Déploiement par paquet `.deb`, aucune mise à jour pendant un direct.
- La version Python reste en service jusqu'à la recette finale.

## Périmètre

| ID | Fonction |
|---|---|
| S1 à S4 | Diffusion, traitement, enregistrement manuel, supervision (parité) |
| S5 à S7 | Webhooks AntennaLive, écran TV en lecture seule, installation |
| F1, F2 | Détection (blanc, saturation, canal perdu), alertes à distance |
| F3, F4 | Enregistrement légal continu avec purge, récupération après crash |
| F5, F6 | Retour antenne AzuraCast, journal des événements |
| F7, F8 | Comptes et rôles, point `/health` et voyant dans AntennaLive |
| F9, F10 | LUFS (EBU R128), liste horodatée des titres |
| F11, F12 | Auditeurs et compte à rebours, fichier de secours sur blanc |
| F13, F15 | Phase et mono, second encodeur de secours |

Hors périmètre : F14 (voyant ON AIR physique).

## Étapes

| N° | Contenu | Modèle |
|---|---|---|
| 0 | Essai sur la machine réelle : capture et diffusion sans session ouverte | Avancé |
| 1 | Squelette de la solution .NET, tests, CI | Éco |
| 2 | Service de diffusion, reconnexion (S1) | Avancé |
| 3 | Enregistrement et récupération après crash (S3, F4) | Avancé |
| 4 | Mesures audio, détections, LUFS, phase (S4, F1, F9, F13) | Avancé |
| 5 | Dashboard web à parité (S4), voyant SAT par canal et alertes audio (F1, F13) | Éco |
| 6 | Traitement du son (S2) | Avancé |
| 7 | Webhooks AntennaLive et liste des titres (S5, F10) | Avancé |
| 8 | Comptes, rôles et journal (F7, F6) | Avancé |
| 9 | Alertes, `/health`, retour antenne, auditeurs (F2, F8, F5, F11) | Éco |
| 10 | Écran TV (S6) | Éco |
| 11 | Enregistrement légal et purge (F3), 90 jours par défaut, à confirmer (Arcom) | Éco |
| 12 | Fichier de secours et second encodeur (F12, F15) | Avancé |
| 13 | Paquet `.deb` et assistant d'installation (S7) | Éco |
| 14 | Essai continu de plusieurs jours, bascule, BUTT gardé en secours | Avancé |

Le voyant dans AntennaLive (F8) fera l'objet d'une PR séparée dans son dépôt.
Une étape = une branche = une PR, avec tests.
