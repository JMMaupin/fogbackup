#!/bin/bash
# fogx-fingerprint — shows the SHA-256 fingerprint of this FOG server's root
# certificate authority, the one FogBackup downloads with "Get from server".
# Compare it with the fingerprint FogBackup shows before trusting the server.
# Needs no root rights: the authority is a public file served by FOG.
set -euo pipefail

for f in /var/www/fog/management/other/ca.cert.der /var/www/html/fog/management/other/ca.cert.der; do
    if [ -r "$f" ]; then
        openssl x509 -inform der -in "$f" -noout -subject -fingerprint -sha256 \
            | sed -e 's/^subject=/Authority: /' -e 's/^sha256 Fingerprint=/SHA-256:   /' -e 's/^SHA256 Fingerprint=/SHA-256:   /'
        exit 0
    fi
done
echo "FOG root authority not found (ca.cert.der under /var/www): is FOG installed?" >&2
exit 1
