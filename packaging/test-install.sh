#!/bin/sh
# Installe le paquet, lance l'assistant puis le désinstalle.
# À exécuter en root dans un conteneur Debian 13 jetable : packaging/test-install.sh <paquet.deb>
set -eu

export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get install -y -qq "$(realpath "$1")" > /dev/null

test -f /usr/lib/systemd/user/radio-encoder.service
test -x /var/lib/dpkg/info/radio-encoder.prerm

# L'assistant refuse root : il tourne sous « nobody », avec un dossier personnel jetable.
home="$(mktemp -d)"
chown nobody "$home"
printf '%s\n' n "Radio CI" "" source_ci radio.example.org "" "" /live "" "" "" secret n n n o n \
    | setpriv --reuid=nobody --regid=nogroup --clear-groups env HOME="$home" radio-encoder-setup > /dev/null
grep -q '^Stream__Host="radio.example.org"$' "$home/.config/radio-encoder/encoder.env"

apt-get remove -y -qq radio-encoder > /dev/null
test ! -e /usr/bin/radio-encoder-setup
echo "Installation, assistant et désinstallation : OK"
