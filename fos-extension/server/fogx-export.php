<?php
// fogx-export: the files of a backup, read by FogBackup for "Copy to drive…"
// (copy to a USB SSD or another disk of the PC, restored later without a
// server by FogBackup Rescue). Installed by install.sh as
// /var/www/html/fogx-export/index.php, served over HTTPS by FOG's Apache.
//
//   GET /fogx-export/                           {"service": "fogx-export", "version": 1}, no key
//   GET /fogx-export/?image=<id>                list of the files (name, size)
//   GET /fogx-export/?image=<id>&file=<name>    one file; "Range: bytes=N-" to resume
//
// Access: the PC's FOG access key (Authorization: Bearer fog_…), checked by
// FOG's own API (reading the image record): whoever can read the record can
// already restore this backup on any PC. Only the files of this image's
// folder are served, read only.
//
// Storage: always /run/fogx/export, mounted read only on first read (systemd
// automount, run-fogx-export.automount) and unmounted after 2 minutes without
// use: the NFS share of FOG's storage, or the images folder bind-mounted on a
// local storage. Nothing is written to disk; Apache logs one line per file.
//
// Sending: by Apache itself (X-Sendfile) when mod_xsendfile and
// fogx-export.conf are in place, otherwise by this page, chunk by chunk.

declare(strict_types=1);

const EXPORT_VERSION = 1;
const EXPORT_ROOT = '/run/fogx/export';
const CHUNK = 1048576;

function reply_json(int $code, array $body): never
{
    http_response_code($code);
    header('Content-Type: application/json');
    header('Cache-Control: no-store');
    echo json_encode($body), "\n";
    exit;
}

function fail(int $code, string $message): never
{
    reply_json($code, ['error' => $message]);
}

// Image record read through FOG's API with the caller's key: refused by the
// API (key missing, refused, no right) = refused here, same code
function image_record(int $id, string $auth): array
{
    $ch = curl_init('https://127.0.0.1/fog/image/' . $id);
    curl_setopt_array($ch, [
        CURLOPT_RETURNTRANSFER => true,
        CURLOPT_HTTPHEADER => ['Authorization: ' . $auth, 'Accept: application/json'],
        // loopback to this server's own Apache: its certificate carries its
        // LAN address, not 127.0.0.1
        CURLOPT_SSL_VERIFYPEER => false,
        CURLOPT_SSL_VERIFYHOST => 0,
        CURLOPT_TIMEOUT => 20,
    ]);
    $body = curl_exec($ch);
    $code = (int)curl_getinfo($ch, CURLINFO_RESPONSE_CODE);
    curl_close($ch);
    if ($body === false || $code === 0) {
        fail(502, 'the FOG API of this server did not answer');
    }
    if ($code !== 200) {
        fail($code === 404 ? 404 : ($code === 403 ? 403 : 401),
            $code === 404 ? 'no such backup on this server' : 'the access key was refused by FOG');
    }
    $img = json_decode($body, true);
    if (!is_array($img) || !isset($img['path'])) {
        fail(502, 'unexpected answer from the FOG API');
    }
    return $img;
}

// Folder of the image on the storage: a single name, without "/" or ".."
function image_dir(array $img): string
{
    $path = (string)$img['path'];
    if (!preg_match('/^[A-Za-z0-9_][A-Za-z0-9._-]*$/', $path)) {
        fail(500, 'unexpected image folder name: ' . $path);
    }
    $dir = EXPORT_ROOT . '/' . $path;
    // first access: the automount mounts the share (a few seconds at most)
    if (!is_dir($dir)) {
        fail(404, is_dir(EXPORT_ROOT . '/.') && @scandir(EXPORT_ROOT) !== false
            ? 'the files of this backup are not on the storage of this server (' . $path . ')'
            : 'the storage of this server cannot be read (' . EXPORT_ROOT . ')');
    }
    return $dir;
}

// Plain files of the folder (no subfolder, no link), sorted
function list_files(string $dir): array
{
    $files = [];
    foreach (scandir($dir) ?: [] as $name) {
        $full = $dir . '/' . $name;
        if ($name[0] === '.' || !preg_match('/^[A-Za-z0-9._-]+$/', $name) || is_link($full) || !is_file($full)) {
            continue;
        }
        $files[] = ['name' => $name, 'bytes' => filesize($full)];
    }
    usort($files, fn($a, $b) => strcmp($a['name'], $b['name']));
    return $files;
}

function send_file(string $full, string $name): never
{
    $size = filesize($full);
    $start = 0;
    $range = $_SERVER['HTTP_RANGE'] ?? '';
    if ($range !== '') {
        if (!preg_match('/^bytes=(\d+)-$/', $range, $m) || (int)$m[1] > $size) {
            header('Content-Range: bytes */' . $size);
            fail(416, 'only "bytes=N-" ranges within the file are served');
        }
        $start = (int)$m[1];
    }
    while (ob_get_level() > 0) {
        ob_end_clean();
    }
    // mod_xsendfile present (fogx-export.conf): Apache reads and sends the
    // file, and handles the Range header itself (206 answer)
    if (($_SERVER['FOGX_XSENDFILE'] ?? $_SERVER['REDIRECT_FOGX_XSENDFILE'] ?? '') === '1') {
        header('Content-Type: application/octet-stream');
        header('Accept-Ranges: bytes');
        header('Cache-Control: no-store');
        header('X-Sendfile: ' . $full);
        exit;
    }
    $fh = fopen($full, 'rb');
    if ($fh === false || ($start > 0 && fseek($fh, $start) !== 0)) {
        fail(500, 'cannot read ' . $name . ' on the storage');
    }
    http_response_code($start > 0 ? 206 : 200);
    header('Content-Type: application/octet-stream');
    header('Content-Length: ' . ($size - $start));
    header('Accept-Ranges: bytes');
    header('Cache-Control: no-store');
    if ($start > 0) {
        header('Content-Range: bytes ' . $start . '-' . ($size - 1) . '/' . $size);
    }
    $left = $size - $start;
    while ($left > 0 && !connection_aborted()) {
        $chunk = fread($fh, min(CHUNK, $left));
        if ($chunk === false || $chunk === '') {
            break;   // file got shorter or storage lost: the PC sees an incomplete size
        }
        echo $chunk;
        flush();
        $left -= strlen($chunk);
    }
    fclose($fh);
    exit;
}

// ---------------------------------------------------------------- request

set_time_limit(0);
ini_set('zlib.output_compression', '0');

if (($_SERVER['HTTPS'] ?? '') !== 'on') {
    fail(403, 'HTTPS only');
}
if ($_SERVER['REQUEST_METHOD'] !== 'GET') {
    fail(405, 'GET only');
}
if (!isset($_GET['image'])) {
    reply_json(200, ['service' => 'fogx-export', 'version' => EXPORT_VERSION]);
}
if (!preg_match('/^[1-9][0-9]{0,8}$/', (string)$_GET['image'])) {
    fail(400, 'image must be the number of a FOG image');
}
$auth = $_SERVER['HTTP_AUTHORIZATION'] ?? '';
if (!preg_match('/^Bearer [A-Za-z0-9_.~+\/=-]{8,512}$/', $auth)) {
    fail(401, 'an access key is needed');
}
$img = image_record((int)$_GET['image'], $auth);
$dir = image_dir($img);
$files = list_files($dir);

if (!isset($_GET['file'])) {
    reply_json(200, [
        'image' => (int)$_GET['image'],
        'name' => (string)($img['name'] ?? ''),
        'path' => (string)$img['path'],
        'files' => $files,
    ]);
}
$want = (string)$_GET['file'];
foreach ($files as $f) {
    if ($f['name'] === $want) {
        send_file($dir . '/' . $want, $want);
    }
}
fail(404, 'no file ' . $want . ' in this backup');
