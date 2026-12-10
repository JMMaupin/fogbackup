#!/bin/bash
# publish-vm.sh — builds FogBackup.exe and uploads it to the FOG server, which
# serves it on the local network:
#   http(s)://<FOG_SERVER_IP>/fogbackup/FogBackup.exe
#   http(s)://<FOG_SERVER_IP>/fogbackup/version.json  (version, hash, size, date)
#   http(s)://<FOG_SERVER_IP>/fogbackup/Get-FogBackup.bat  (puts it on the Desktop)
# Run from Git Bash on the development PC, after the commit:
#   fogbackup/tools/publish-vm.sh                       site.conf at the repository root
#   fogbackup/tools/publish-vm.sh site-travel.conf      another FOG server: one
#                                                       site*.conf per server
# The installation's values come from that file (copy of site.conf.example):
# FOG_SERVER_IP, FOG_SERVER_NAME, FOG_SSH, FOG_SSH_KEY, FOG_SSH_HOSTKEY_ALIAS,
# FOG_ROOT_CA. Publish the same version on every server.
# Nothing secret in the exe (the FOG access key is stored separately, on each PC).
set -euo pipefail

APP_ROOT="$(cd "$(dirname "$0")/.." && pwd)"     # fogbackup/
REPO_ROOT="$(cd "$APP_ROOT/.." && pwd)"          # root of the fogx repository
SITE_CONF="${1:-$REPO_ROOT/site.conf}"

die() { echo "publish-vm.sh: $*" >&2; exit 1; }

[[ -f $SITE_CONF ]] || die "$SITE_CONF not found: copy site.conf.example to site.conf at the repository root and fill it in"
# shellcheck source=/dev/null
. "$SITE_CONF"

[[ -n ${FOG_SERVER_IP:-} ]] || die "FOG_SERVER_IP is empty in $SITE_CONF"
[[ -n ${FOG_SSH:-} ]] || die "FOG_SSH is empty in $SITE_CONF"
[[ -n ${FOG_SSH_KEY:-} ]] || die "FOG_SSH_KEY is empty in $SITE_CONF"
# The address goes into URLs and into Get-FogBackup.bat (sed): an address or a
# host name only
[[ $FOG_SERVER_IP =~ ^[A-Za-z0-9.-]+$ ]] || die "FOG_SERVER_IP is not a valid address: $FOG_SERVER_IP"
# Server name announced in version.json ("server"): FogBackup adds the server
# it was downloaded from under this name (0.8.3)
FOG_SERVER_NAME="${FOG_SERVER_NAME:-}"
# (it is written into version.json as is: a quote or a backslash would break
# the JSON, hence the updates of every PC)
[[ $FOG_SERVER_NAME == *[\'\"\\]* ]] && die "FOG_SERVER_NAME must not contain quotes or backslashes"

# "~/..." written in quotes in site.conf is not expanded by the shell
key="${FOG_SSH_KEY/#\~/$HOME}"
[[ -f $key ]] || die "SSH key not found: $key (FOG_SSH_KEY)"

SSH=(ssh -o BatchMode=yes -o IdentitiesOnly=yes)
# Optional: name under which the server's host key is stored in known_hosts
if [[ -n ${FOG_SSH_HOSTKEY_ALIAS:-} ]]; then
    SSH+=(-o "HostKeyAlias=$FOG_SSH_HOSTKEY_ALIAS")
fi
SSH+=(-i "$key" "$FOG_SSH")

# Windows path for dotnet (a Windows program): Git Bash does not reliably
# convert a path given inside a -p:Name=value argument
winpath() {
    if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else printf '%s\n' "$1"; fi
}

# FOG's root certificate authority, embedded in the exe so that it trusts this
# server only: relative to the repository root, or absolute. Empty: no
# embedded authority, FogBackup asks for it in Settings.
ca_prop=()
if [[ -n ${FOG_ROOT_CA:-} ]]; then
    abs_re='^(/|[A-Za-z]:[/\\])'
    if [[ $FOG_ROOT_CA =~ $abs_re ]]; then
        ca="$FOG_ROOT_CA"
    else
        ca="$REPO_ROOT/$FOG_ROOT_CA"
    fi
    [[ -f $ca ]] || die "FOG_ROOT_CA not found: $ca (download it from https://$FOG_SERVER_IP/fog/management/other/ca.cert.der)"
    ca_prop=("-p:FogRootCa=$(winpath "$ca")")
else
    echo "warning: FOG_ROOT_CA is empty: no embedded root authority, it will have to be chosen in FogBackup's Settings on each PC" >&2
fi

PROJECT="$APP_ROOT/src/FogBackup.csproj"
# Build in a separate folder: publish/FogBackup.exe is often open (FogBackup
# launched from that folder), and Windows locks a running exe. publish/ is
# only updated at the end, if it is free.
STAGE="$APP_ROOT/build/publish-stage"
EXE="$STAGE/FogBackup.exe"

version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$PROJECT")
echo "publishing FogBackup $version (server https://$FOG_SERVER_IP/fog)"
rm -rf "$STAGE"
# Paths already converted by winpath: no conversion by Git Bash on top
MSYS_NO_PATHCONV=1 dotnet publish "$(winpath "$PROJECT")" -c Release -o "$(winpath "$STAGE")" \
    "-p:FogServer=https://$FOG_SERVER_IP/fog" ${ca_prop[@]+"${ca_prop[@]}"} | tail -1

sha=$(sha256sum "$EXE" | cut -d' ' -f1)
size=$(stat -c %s "$EXE")
when=$(date +%Y-%m-%dT%H:%M:%S)
# Commit of the repository; outside a git repository (plain copy of the
# sources): "unknown", the publication goes on
if commit=$(git -C "$REPO_ROOT" rev-parse --short HEAD 2>/dev/null); then
    if [[ -n $(git -C "$REPO_ROOT" status --porcelain -- fogbackup/src 2>/dev/null) ]]; then
        commit="$commit+modified"
    fi
else
    commit="unknown"
fi

echo "uploading to the FOG server ($size bytes, SHA-256 $sha)"
# Temporary file then rename: a download in progress never sees a
# half-written exe
"${SSH[@]}" 'sudo install -d -m 755 /var/www/html/fogbackup && sudo tee /var/www/html/fogbackup/.FogBackup.exe.new >/dev/null' <"$EXE"
"${SSH[@]}" "set -e
cd /var/www/html/fogbackup
got=\$(sudo sha256sum .FogBackup.exe.new | cut -d' ' -f1)
[ \"\$got\" = '$sha' ] || { echo 'different hash on the FOG server, nothing replaced' >&2; sudo rm -f .FogBackup.exe.new; exit 1; }
sudo chmod 644 .FogBackup.exe.new
sudo mv .FogBackup.exe.new FogBackup.exe
printf '{\"version\": \"%s\", \"sha256\": \"%s\", \"bytes\": %s, \"published\": \"%s\", \"commit\": \"%s\", \"server\": \"%s\"}\n' '$version' '$sha' '$size' '$when' '$commit' '$FOG_SERVER_NAME' | sudo tee version.json >/dev/null
sudo chmod 644 version.json
cat version.json"
# Get-FogBackup.bat: downloads the exe to the Desktop (browsers block .exe
# files). The repository's copy holds the @FOG_SERVER_IP@ marker, replaced here
# by the server's address. -b: keeps the CRLF line ends (Git Bash's sed drops
# them otherwise, and cmd can no longer read the file).
BAT="$APP_ROOT/tools/Get-FogBackup.bat"
grep -q '@FOG_SERVER_IP@' "$BAT" || die "marker @FOG_SERVER_IP@ missing from $BAT"
sed -b "s/@FOG_SERVER_IP@/$FOG_SERVER_IP/g" "$BAT" |
    "${SSH[@]}" 'sudo tee /var/www/html/fogbackup/Get-FogBackup.bat >/dev/null && sudo chmod 644 /var/www/html/fogbackup/Get-FogBackup.bat'
echo "online: http://$FOG_SERVER_IP/fogbackup/FogBackup.exe and Get-FogBackup.bat"
mkdir -p "$APP_ROOT/publish"
if cp "$EXE" "$APP_ROOT/publish/FogBackup.exe" 2>/dev/null; then
    echo "local copy: fogbackup/publish/FogBackup.exe"
else
    echo "fogbackup/publish/FogBackup.exe is open (FogBackup launched from that folder): no local copy made, the up-to-date exe is on the FOG server"
fi
