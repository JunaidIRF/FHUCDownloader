r"""update.py <FHUCDownloader.exe of a Debug build>: the update check and the update, with made-up releases on a server of this PC. Nothing of the player's own is touched (FHUC_DEV_DATA), nothing
leaves the PC. Checks what the app says and what is in the game folder afterwards."""
import functools, hashlib, http.server, json, os, shutil, subprocess, sys, tempfile, threading, zipfile
exe = os.path.abspath(sys.argv[1]); T = tempfile.mkdtemp(prefix='fhuc_update_'); web, game, data, app = (os.path.join(T, n) for n in ('web', 'game', 'data', 'app'))
fails = []
def ck(ok, what): print('PASS' if ok else 'FAIL', what); ok or fails.append(what)
def put(root, name, text):
    p = os.path.join(root, name); os.makedirs(os.path.dirname(p), exist_ok=True); open(p, 'w', encoding='utf-8', newline='').write(text)
def get(name):
    try: return open(os.path.join(game, name), encoding='utf-8').read()
    except FileNotFoundError: return None
class Quiet(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *a): pass
os.makedirs(web); srv = http.server.ThreadingHTTPServer(('127.0.0.1', 0), functools.partial(Quiet, directory=web)); threading.Thread(target=srv.serve_forever, daemon=True).start()
base = 'http://127.0.0.1:%d/' % srv.server_address[1]
def release(tag, files, host=base):
    assets = []
    for name, content in files.items():
        with zipfile.ZipFile(os.path.join(web, name), 'w', zipfile.ZIP_DEFLATED) as z: [z.write(c[1], n) if isinstance(c, tuple) else z.writestr(n, c) for n, c in content.items()]
        b = open(os.path.join(web, name), 'rb').read(); assets.append({'name': name, 'size': len(b), 'digest': 'sha256:' + hashlib.sha256(b).hexdigest(), 'browser_download_url': host + name})
    json.dump({'tag_name': tag, 'html_url': 'https://github.com/', 'body': '**New**\r\n- [one](https://x.y) `thing`\r\n\r\n---\r\n1. Download it', 'assets': assets}, open(os.path.join(web, 'latest'), 'w'))
def run(what, *more, feed=base + 'latest'):
    subprocess.run([os.path.join(app, 'FHUCDownloader.exe'), what, game, *more], env={**os.environ, 'FHUC_DEV_FEED': feed, 'FHUC_DEV_DATA': data}, timeout=120); return get('_test_update.txt') or ''
try:
    shutil.copytree(os.path.dirname(exe), app)
    for n, t in (('version.dll', 'old'), ('FHUnchained/launch_offline.bat', 'old'), ('FHUnchained/offline.ini', 'name=Me'), ('FHUnchained/movesets/mine.txt', 'mine'), ('FHUnchained/save/gear.ini', 'gear'), ('FHUnchained/mods/own.dll', 'own')): put(game, n, t)
    mod = {'version.dll': 'new', 'FHUnchained/version.txt': '9.0.0\r\n', 'FHUnchained/launch_offline.bat': 'new', 'FHUnchained/offline.ini': 'name=Gamer', 'FHUnchained/mods/survival.dll': 'new'}
    release('v9.0.0', {'FHUnchained_update.zip': mod, 'FHUCDownloader_app_small.zip': {'FHUCDownloader.exe': 'the new exe'}, 'FHUCDownloader_app_standalone.zip': {'FHUCDownloader.exe': 'the new exe'}})
    o = run('--test-update'); print(o)
    ck('latest: 9.0.0 install True' in o and 'notes [New / - one thing]' in o, 'the release is read'); ck('Unchained 0.0.1, counts 0.0.1' in o, 'an install without version.txt is 0.0.1')
    ck('damaged: refused' in o, 'a damaged download is refused'); ck('installed: Unchained 9.0.0' in o and get('version.dll') == 'new' and get('FHUnchained/mods/survival.dll') == 'new', 'the files are in')
    ck(get('FHUnchained/offline.ini') == 'name=Me' and get('FHUnchained/movesets/mine.txt') == 'mine' and get('FHUnchained/save/gear.ini') == 'gear' and get('FHUnchained/mods/own.dll') == 'own', "the player's own things stay")
    ck('old package: Unchained 9.0.0' in o, 'an older full package gets the kept update on top')
    o = run('--test-update', 'app'); ck('app replaced, old one kept until the next start: True' in o and open(os.path.join(app, 'FHUCDownloader.exe'), 'rb').read() == b'the new exe', "the app's own exe is replaced")
    shutil.rmtree(app); shutil.copytree(os.path.dirname(exe), app)
    release('v9.0.1', {'FHUnchained_update.zip': {**mod, '../out.txt': 'x'}}); o = run('--test-update'); ck('FAILED' in o and 'Unsafe path' in o and not os.path.exists(os.path.join(T, 'out.txt')), 'a path out of the game folder is refused')
    release('v9.0.1', {'FHUnchained_update.zip': mod}, 'http://example.invalid/'); o = run('--test-update'); ck('install False' in o, "files from another address don't count")
    o = run('--test-update', feed='http://127.0.0.1:9/none'); ck(o.startswith('latest:  install'), 'no answer: nothing happens')
finally: srv.shutdown(); shutil.rmtree(T, ignore_errors=True)
print('RESULT:', fails or 'ALL PASS'); sys.exit(bool(fails))
