# Archive d'export d'un montage pour Unity — `montage.ithaca-unity.zip`

Format version 1, 12/12/2026. L'archive est produite par le site, à partir de « Mes Montages ». L'importeur Unity la lit avec **ITHACA ▸ Importer un montage… ▸ Depuis une archive (.zip)…** (`MontageImporter.ImporterArchive`). Il obtient exactement la même scène qu'un import par lien de partage : mêmes fichiers locaux, même `partage.json` local, même construction.

## Contenu

```
montage.ithaca-unity.zip
├── montage.json          document du montage, tel qu'enregistré (montages/<id>.json : version, nom, inPt, outPt, cam,
│                         vue, pistes, segs, enchaines…)
├── partage.json          la réponse de admin-ajax.php?action=ithaca_app_partage&j=<jeton> pour ce montage, dont TOUS
│                         les liens sont remplacés par des chemins relatifs à la racine de l'archive (voir ci-dessous)
└── fichiers/             les fichiers référencés, chemin = chemin de l'objet dans le stockage, sans le seau
    ├── productions/<prod>/final/sequences/manifest.json
    ├── productions/<prod>/final/sequences/seq001.trgz …          (ou .ftgsz)
    ├── productions/<prod>/final/squelette/squelette.json         (si le rendu a un squelette 4D)
    ├── productions/<prod>/final/squelette/rig/seq001.rig.gz …    (si le rendu a le rig automatique)
    ├── productions/<prod>/final/son/ogg/<nom>.ogg                (copie Ogg, lue par Unity partout)
    ├── productions/<prod>/final/son/propre/<nom>.m4a             (facultatif : ignoré quand l'Ogg est là)
    ├── productions/<prod>/…/<scène>.ply|.spz|.ftgsz              (scènes 3DGS : clés de « scenes »)
    ├── productions/<prod>/suppressions.json                      (si le rendu a une liste de suppressions de gaussiennes)
    └── montages/imports/modeles_prets/<nom>.<n>.glb, montages/imports/sons/…, …
```

- Encodage : JSON en UTF-8 sans BOM. Les chemins de l'archive utilisent `/`, sans `..` et sans chemin absolu.
- Compression : deflate ou stockage seul. Les `.trgz`, `.glb` et `.ogg` sont déjà compressés, le stockage seul suffit pour eux.
- Les noms de fichiers sont conservés (dernier segment du chemin de l'objet). L'importeur s'en sert pour nommer les poids du rig et les sons.

## `partage.json` : champs

Mêmes champs que la réponse du site (`genre: "montage"`, `titre`, `montage`, `maj`, `duree_s`, `rendus`, `imports`, `absents`, `version`), avec deux ajouts :

| champ | valeur |
|---|---|
| `format` | `"ithaca-unity-montage"` (obligatoire pour une archive) |
| `version_format` | `1` |

Remplacement des liens (chaque lien signé `https://donnees.ithaca.eu/<seau>/<chemin>?X-Amz-…` devient `fichiers/<chemin>`) :

| champ | exemple dans l'archive |
|---|---|
| `montage` | `"montage.json"` (à la racine, pas sous `fichiers/`) |
| `rendus.<prod>.manifeste` | `"fichiers/productions/<prod>/final/sequences/manifest.json"` |
| `rendus.<prod>.sequences.<fichier>` | `"fichiers/productions/<prod>/final/sequences/seq001.trgz"` |
| `rendus.<prod>.rig.<fichier>` | `"fichiers/productions/<prod>/final/squelette/rig/seq001.rig.gz"` |
| `rendus.<prod>.squelette` | `"fichiers/productions/<prod>/final/squelette/squelette.json"` |
| `rendus.<prod>.sons[i].ogg` / `.m4a` | `"fichiers/productions/<prod>/final/son/ogg/<nom>.ogg"` |
| `rendus.<prod>.scenes.<ply>` (rendu 3DGS) | `"fichiers/productions/<prod>/…/<scène>"` |
| `rendus.<prod>.suppressions` (liste de suppressions, rendus 4D et 3DGS) | `"fichiers/productions/<prod>/suppressions.json"` |
| `rendus.<prod>.cadrage`, `.colorimetrie`, `.k`, `.suppressions_version` | inchangés (valeurs, pas des liens) |
| `imports.<imp>.glb` (modèle) | `"fichiers/montages/imports/modeles_prets/<nom>.<n>.glb"` |
| `imports.<imp>.ogg` / `.m4a` (son) | `"fichiers/montages/imports/…/<nom>.ogg"` |
| `imports.<imp>.scene` (scène 3DGS importée) | `"fichiers/montages/imports/…/<scène>"` |

Aucun champ de `partage.json` ne doit plus commencer par `http://` ou `https://`. L'importeur copierait un tel lien restant comme les autres fichiers, mais une archive doit marcher hors ligne. Les clés (`<prod>`, `<fichier>`, `<imp>`) sont exactement celles de la réponse du site.

## Ce que fait l'importeur

1. Extrait l'archive dans `Temp/`. Vérifie la présence de `partage.json` et `montage.json`, puis la valeur de `format` et `version_format ≤ 1`.
2. Traite chaque chemin `fichiers/…` comme un lien du site : il le copie à la même place locale que pour un import par lien.
   - Rendus : `Assets/ITHACA/Montages/<nom>/rendus/<prod>/{manifest.json, squelette.json, suppressions.json, sequences/, scenes/, rig/, son/}`.
   - Liste de suppressions : recopiée à chaque import, même si le rendu n'a pas changé. Son texte est gardé dans le segment
     (`MontageSegment.suppressionsJson`), il est donc embarqué dans la scène. Il s'applique en édition, en Play et dans les
     constructions (Windows, et Android / Quest après la copie de `MontageCopie`).
   - Imports : `imports/<nom de l'import>.glb|.ogg`.
   - Le dossier `<nom>` est le titre, simplifié.
3. Écrit le `partage.json` local, importe les GLB et les sons dans Unity, puis construit la scène `<nom>.unity`.

## Liste de suppressions de gaussiennes

Le site enregistre une liste de suppressions non destructive, réglée par le propriétaire avec le « Sélecteur de gaussiennes » (Mes données ▸ Cadrer). Sa copie `productions/<prod>/suppressions.json` est un fichier de l'archive comme les autres : `{"v": 1, "sequences": {<nom du fichier de la séquence ou de la scène>: {"n", "octets", "empreinte", "nombre", "plages"}}}`. Le format est décrit dans `Runtime/Utils/GaussianRemovals.cs`.

Pour chaque fichier, le lecteur prend l'entrée de son nom. À défaut, il prend celle dont le nombre de gaussiennes, la taille et l'empreinte (FNV-1a des 64 premiers Kio) correspondent au fichier. Il retire alors les gaussiennes listées avant de préparer le modèle. Une entrée qui ne correspond plus au fichier est ignorée, par exemple quand le rendu a été refait. Sans champ `suppressions`, toutes les gaussiennes sont gardées, comme avant.

## Exemple minimal de `partage.json`

```json
{
  "format": "ithaca-unity-montage", "version_format": 1,
  "genre": "montage", "titre": "Cascade TSDF Fusion by Abdul Rehman", "montage": "montage.json",
  "rendus": { "Abdul03bis-275-261207-001438": {
      "k": "4d",
      "manifeste": "fichiers/productions/Abdul03bis-275-261207-001438/final/sequences/manifest.json",
      "sequences": { "seq001.trgz": "fichiers/productions/Abdul03bis-275-261207-001438/final/sequences/seq001.trgz" },
      "sons": [ { "ogg": "fichiers/productions/Abdul03bis-275-261207-001438/final/son/ogg/Abdul03bis.ogg" } ],
      "cadrage": { "position": [0, 0, 0], "rotation": [0, 0, 0], "echelle": 1 },
      "suppressions": "fichiers/productions/Abdul03bis-275-261207-001438/suppressions.json", "suppressions_version": "b9a87d2ca3fc",
      "squelette": "fichiers/productions/Abdul03bis-275-261207-001438/final/squelette/squelette.json",
      "rig": { "seq001.trgz": "fichiers/productions/Abdul03bis-275-261207-001438/final/squelette/rig/seq001.rig.gz" } } },
  "imports": { "montages/imports/modeles/11_headline_stats/11_headline_stats.glb": {
      "k": "mod", "glb": "fichiers/montages/imports/modeles_prets/11_headline_stats.1785132.glb" } }
}
```
