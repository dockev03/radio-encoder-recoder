# Installer l'encodeur v2 (paquet `.deb`)

Pour le PC principal comme pour le PC de secours. La version Python reste en service jusqu'à la recette finale
([guide actuel](installation-pc-encodeur.md)) ; la v2 utilise le port `8081`, l'ancienne le `8080`.

## 1. Préparer la machine

- **Debian 13 (Trixie) en x86_64.** Matériel, réseau, heure et mise en veille : sections
  [2](installation-pc-encodeur.md#2-matériel), [4](installation-pc-encodeur.md#4-réseau-et-heure) et
  [9](installation-pc-encodeur.md#9-énergie-et-démarrage-automatique) du guide actuel.
- **Un utilisateur dédié**, non root, ci-après `<encodeur>`.
- Sans session ouverte, il doit appartenir au groupe `audio` et avoir le `linger` :
  ```bash
  sudo usermod -aG audio <encodeur>
  sudo loginctl enable-linger <encodeur>
  sudo reboot
  ```

## 2. Installer le paquet

Télécharger `radio-encoder_<version>_amd64.deb` et `SHA256SUMS` depuis les
[releases GitHub](https://github.com/dockev03/radio-encoder-recoder/releases), puis :

```bash
sha256sum -c SHA256SUMS
sudo apt install ./radio-encoder_<version>_amd64.deb
```

## 3. Configurer

Se connecter avec `<encodeur>` (console ou SSH, pas `su`), puis, **sans `sudo`** :

```bash
radio-encoder-setup
```

L'assistant demande d'abord si le PC est **principal** ou **secours**, puis :

| Commun aux deux | Principal | Secours |
|---|---|---|
| Nom et logo, source audio, serveur de diffusion | Diffusion au lancement, enregistrement légal | Adresse du dashboard principal, délai de bascule |

Les **options avancées** couvrent AzuraCast, les alertes, le retour antenne et, sur le principal, les webhooks
AntennaLive. Le mot de passe de diffusion est saisi masqué.

Il écrit dans `~/.config/radio-encoder/` (lisible par `<encodeur>` seul) :

| Fichier | Contenu |
|---|---|
| `encoder.env` | Réglages, au format [des variables d'environnement](../README.md#encodeur-v2-net-10-en-cours) |
| `stream.pass`, `webhook.token`, `alertes.url` | Secrets |

**Relancer l'assistant** propose les valeurs actuelles ; les lignes ajoutées à la main dans `encoder.env`
(`Processing__Filters`…) sont conservées. Redémarrer les services pour appliquer un changement.

**PC de secours :** utiliser les mêmes serveur, port, montage, identifiant, mot de passe, codec et débit que le
principal. L'assistant désactive sur ce PC la diffusion au lancement, l'enregistrement légal et les webhooks.
Voir [PC de secours](../README.md#pc-de-secours).

## 4. Pare-feu et premier compte

```bash
sudo ufw allow from <sous-réseau de la régie> to any port 8081 proto tcp
sudo ufw allow from <IP du poste AntennaLive> to any port 8082 proto tcp   # webhooks seulement
journalctl --user -u radio-encoder-web | grep -i code                      # code d'installation
```

## 5. Vérifier

Après un redémarrage, sans ouvrir de session graphique :

- [ ] `systemctl --user status radio-encoder radio-encoder-web` : les deux sont actifs ;
- [ ] `http://<ip>:8081` affiche le niveau du son de la table ;
- [ ] un enregistrement de test se relit ;
- [ ] la diffusion démarre et AzuraCast la reçoit (hors antenne) ;
- [ ] sur le secours : « SECOURS PRÊT » pendant un direct du principal.

## Mettre à jour

**Jamais pendant un direct.** Le paquet refuse la mise à jour et la désinstallation si la diffusion est demandée,
si un enregistrement est en cours ou si le service tourne sans répondre.

```bash
sudo apt install ./radio-encoder_<version>_amd64.deb
# puis, avec <encodeur> : les services ne redémarrent pas tout seuls
systemctl --user daemon-reload
systemctl --user restart radio-encoder radio-encoder-web
```

Faire le redémarrage **tout de suite** : d'ici là, l'ancienne version tourne avec les fichiers de la nouvelle.
La configuration est conservée, y compris après `apt remove`.

## Construire le paquet soi-même

Avec le SDK .NET 10 : `packaging/build-deb.sh 2.0.0` (résultat dans `dist/`).
