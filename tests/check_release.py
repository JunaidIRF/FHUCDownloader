r"""check_release.py <tag> <folder with the release's files>: do the files of a release belong together?

  FHUCDownloader_standalone.zip, FHUCDownloader_small.zip    the full packages: exe, FHUnchained_Steam70737.7z with its .sha256, LICENSE
  FHUnchained_update.zip                                     only Unchained's own files, for the app's update
  FHUCDownloader_app_standalone.zip, _app_small.zip          only the exe, for the app's update
Everybody has to have the same version.dll to play together, so the files in the update have to be the very same as in the full package. Needs 7-Zip for that comparison."""
import hashlib, os, re, shutil, subprocess, sys, tempfile, zipfile
tag, D = sys.argv[1], sys.argv[2]; V = tag.lstrip('v'); bad = []
def ck(ok, what): print('PASS' if ok else 'FAIL', what, flush=True); ok or bad.append(what); return ok
def sha(f):
    h = hashlib.sha256()
    while b := f.read(1 << 20): h.update(b)
    return h.hexdigest()
def exe_version(b):
    """ProductVersion of the app in the exe's version resource (UTF-16). The standalone exe has .NET's own ones too, so it is looked for behind the app's name."""
    i = b.find('For Honor: Unchained Downloader'.encode('utf-16le')); m = re.search('ProductVersion'.encode('utf-16le') + rb'\0\0(?:\0\0)*((?:[0-9.]\0)+)', b[i:i + 2000]) if i >= 0 else None
    return m[1].decode('utf-16le') if m else '?'
FULL, PKG = ('FHUCDownloader_standalone.zip', 'FHUCDownloader_small.zip'), 'FHUnchained_Steam70737.7z'
APP = ('FHUCDownloader_app_standalone.zip', 'FHUCDownloader_app_small.zip'); UP = 'FHUnchained_update.zip'
have = set(os.listdir(D)); ck(have == {*FULL, *APP, UP}, 'the five files, nothing else: %s' % sorted(have ^ {*FULL, *APP, UP}))
ck(re.fullmatch(r'v\d+\.\d+\.\d+', tag), 'the tag is a version: %s' % tag)
Z = {n: zipfile.ZipFile(os.path.join(D, n)) for n in have}
u = Z[UP]; names = [i.filename for i in u.infolist() if not i.is_dir()]
ck(u.read('FHUnchained/version.txt').decode().strip() == V, 'the update is version ' + V)
ck(all(re.match(r'(version\.dll|upc_r2_loader64\.dll|FHUnchained/[\w .()/-]+)$', n) and '..' not in n for n in names), 'the update has only paths of Unchained')
own = [n for n in names if re.search(r'(?i)offline\.ini|uplay|/saves?/|/logs/|gear|/profiles/|/history/|\.forge$|\.log$|\.bak|bazaar_cache|/analysis/', n)]
ck(not own, 'no settings, saves, logs or game data in the update: %s' % own); ck('version.dll' in names and 'FHUnchained/OfflineTool.exe' in names, 'version.dll and OfflineTool are in it')
for full, app in zip(FULL, APP):
    f, a = Z[full], Z[app]
    ck(sorted(f.namelist()) == sorted(['FHUCDownloader.exe', PKG, PKG + '.sha256', 'LICENSE']), full + ': the same four files as always'); ck('FHUCDownloader.exe' in a.namelist() and len(a.namelist()) <= 2, app + ': the exe')
    e = a.read('FHUCDownloader.exe'); ck(hashlib.sha256(e).hexdigest() == sha(f.open('FHUCDownloader.exe')), app + ': the same exe as in the full package')
    ck(exe_version(e).startswith(V), '%s: the exe is version %s (%s)' % (app, V, exe_version(e))); ck(f.read(PKG + '.sha256').decode().split()[0] == sha(f.open(PKG)), full + ': the package fits its checksum')
ck(len({Z[n].read(PKG + '.sha256') for n in FULL}) == 1, 'both full packages have the same patch')
z7 = shutil.which('7z') or shutil.which('7zz') or (r'C:\Program Files\7-Zip\7z.exe' if os.path.exists(r'C:\Program Files\7-Zip\7z.exe') else None)
if ck(z7, '7-Zip is here'):
    t = tempfile.mkdtemp(prefix='fhu_rel_')
    try:
        Z[FULL[0]].extract(PKG, t); lst = os.path.join(t, 'list.txt'); open(lst, 'w', encoding='utf-8').write('\n'.join(n.replace('/', os.sep) for n in names))
        subprocess.run([z7, 'x', '-y', '-bso0', '-bsp0', '-scsUTF-8', '-o' + os.path.join(t, 'x'), os.path.join(t, PKG), '@' + lst], check=True); diff = []
        for n in names:
            p = os.path.join(t, 'x', *n.split('/'))
            if not os.path.exists(p) or sha(open(p, 'rb')) != sha(u.open(n)): diff.append(n)
        ck(not diff, 'the update has the very same files as the full package: %s' % diff[:8])
    finally: shutil.rmtree(t, ignore_errors=True)
print('RESULT:', bad or 'ALL PASS'); sys.exit(bool(bad))
