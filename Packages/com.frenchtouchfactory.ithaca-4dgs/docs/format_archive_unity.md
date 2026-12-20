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

## Ciels (segments « ciel »)

Depuis le 20/12/2026, `montage.json` peut contenir des segments de ciel procédural (onglet « Ciel » de Mes Montages, `orchestrateur/site/montages/ciel.js`). Ce sont des segments de la timeline comme les autres : aucun fichier en plus dans l'archive, rien de changé dans `partage.json`.

```json
{ "id": "…", "k": "ciel", "g": "couchant", "nom": "Couchant", "a": 4, "b": 10, "p": "<piste>",
  "lum": 1, "rot": 0, "nuages": 0.3, "vitN": 1, "brume": 0.35, "etoiles": 0, "teinte": "#ffffff", "eclaire": true,
  "effets": [ { "type": "fondu", "sens": "entree", "d": 1 } ] }
```

| champ | sens | absent |
|---|---|---|
| `g` | genre : `bleu`, `nuageux`, `couvert`, `orage`, `brume`, `zenith`, `aube`, `couchant`, `etoiles`, `lune`, `voielactee`, `aurore` | `bleu` (genre inconnu aussi) |
| `lum` | luminosité du ciel et de ses lumières (1 = neutre) | 1 (0 aussi) |
| `rot` | rotation du ciel, degrés (astre, étoiles, nuages) | 0 |
| `nuages` | couverture nuageuse 0–1 | 0 |
| `vitN` | vitesse des nuages (1 = celle du site) | 1 |
| `brume` | brume d'horizon 0–1 | 0 |
| `etoiles` | étoiles 0–1 | 0 |
| `teinte` | `#rrggbb` multiplié au ciel et à ses lumières (blanc = neutre) | blanc |
| `eclaire` | le ciel éclaire la scène : ambiante ciel → sol + soleil ou lune | `true` |
| `astreI` | multiplie l'intensité du soleil ou de la lune | 1 |
| `ambI` | multiplie l'intensité de l'ambiante du ciel | 1 |
| `douceur` | douceur des ombres de l'astre, 0–1 | automatique : 0,2 + 0,6 × nuages (aussi `null`) |
| `ombres` | l'astre projette des ombres | automatique : nuages < 0,85 (aussi `null`) |
| `hauteur` | hauteur de l'astre, degrés : direction de la lumière (rx = −hauteur) ET astre dessiné | celle du genre (aussi `null`) |
| `effets` | seuls les fondus (`fondu`, entrée / sortie) s'appliquent au ciel ; les fondus enchaînés (`enchaines`) aussi | — |

Les couleurs et les astres de chaque genre sont la table `CIELS` de `ciel.js`, recopiée à l'identique dans `Runtime/Montage/MontageCiel.cs` (`CielsMontage`).

L'importeur crée :
- un objet « Ciel · <nom> » par segment (`MontageSegment`, genre `Ciel`, réglages ci-dessus) ; si le genre a un astre (soleil ou lune), une `Light` directionnelle sur cet objet ;
- un composant `MontageCiel` sur la racine du montage, le matériau `Assets/ITHACA/Montages/<nom>/Ciel.mat` (shader `ITHACA/Ciel Montage`) en `RenderSettings.skybox`, la caméra en fond « Skybox ».

À la lecture (édition, Play, constructions), comme `cielA` / `lumieresA` du site :
- ciels présents à `t` : segments visibles (étendue des fondus enchaînés comprise), triés par début. Les deux plus récents sont dessinés dans la même passe. Le plus récent apparaît pendant le chevauchement (`(t − a₂) / (min(b₁, b₂) − a₂)`). Les fondus mélangent le ciel au fond (couleur de fond de la caméra) ;
- lumières : seul le ciel le plus récent éclaire, s'il a `eclaire`. Son ambiante ciel → sol (intensité × (1 + 0,25 × nuages)) s'ajoute aux segments « ambiante ». Son astre est une directionnelle : rx = −hauteur, ry = direction + `rot`, même convention que les lumières « soleil ». Intensité astre × `lum` × fondu × (1 − 0,75 × nuages) × `astreI`, ambiante × `ambI`. Sans réglage : ombres si nuages < 0,85, douceur 0,2 + 0,6 × nuages, hauteur du genre. Dans Unity, la douceur règle le filtrage des ombres reçues par les gaussiennes ; les maillages URP gardent les ombres douces de l'asset URP (pas de douceur par lumière dans URP). Les gaussiennes « éclairées » la reçoivent comme les autres lumières (`Gaussian4DUnityLights`).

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
