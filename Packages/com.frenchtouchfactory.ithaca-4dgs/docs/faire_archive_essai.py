# Fabrique une archive montage.ithaca-unity.zip (format 1) à partir d'un import déjà téléchargé :
#   faire_archive.py <réponse du site (liens signés)> <dossier du montage importé> <archive.zip>
import json, sys, os, zipfile, urllib.parse
orig = json.load(open(sys.argv[1], encoding='utf-8'))
dossier = sys.argv[2]
local = json.load(open(os.path.join(dossier, 'partage.json'), encoding='utf-8'))
projet = os.path.abspath(os.path.join(dossier, '..', '..', '..', '..'))
fichiers = {}
def chemin_archive(url):
    p = urllib.parse.urlparse(url).path.lstrip('/')
    return 'fichiers/' + p.split('/', 1)[1]          # sans le seau
def marche(o, l):
    if isinstance(o, dict):
        r = {}
        for k, v in o.items():
            if isinstance(v, str) and v.startswith('http'):
                if not isinstance(l, dict) or k not in l: continue      # m4a non téléchargé : absent
                if k == 'montage': r[k] = 'montage.json'; continue
                a = chemin_archive(v); fichiers[a] = os.path.join(projet, l[k]); r[k] = a
            else: r[k] = marche(v, l.get(k) if isinstance(l, dict) else None)
        return r
    if isinstance(o, list):
        return [marche(v, l[i] if isinstance(l, list) and i < len(l) else None) for i, v in enumerate(o)]
    return o
arch = marche(orig, local)
arch = {'format': 'ithaca-unity-montage', 'version_format': 1, **arch}
with zipfile.ZipFile(sys.argv[3], 'w', zipfile.ZIP_STORED) as z:
    z.writestr('partage.json', json.dumps(arch, ensure_ascii=False, indent=1))
    z.write(os.path.join(dossier, 'montage.json'), 'montage.json')
    for a, f in sorted(fichiers.items()): z.write(f, a)
print(len(fichiers), 'fichiers', os.path.getsize(sys.argv[3]) // 1000000, 'Mo')
assert 'http' not in json.dumps(arch)
