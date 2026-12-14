"""Rebuild from the WoWS client's res/texts folder and a saved copy of
https://vortex.worldofwarships.asia/api/encyclopedia/en/vehicles/
Usage: python build_ship_names.py PATH_TO_TEXTS vehicles.json
"""
import json
import struct
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent
LOCALES = dict(EN_US="en", ZH_TW="zh_tw", ZH_CN="zh_sg", JA_JP="ja", KO_KR="ko",
               RU_RU="ru", DE_DE="de", FR_FR="fr", PT_BR="pt_br", ES_ES="es")
# Expeditioner is absent from Vortex and has a unique ship type prefix.
EXCEPTIONS = {"3247355152": "IDS_PXSC999"}


def read_catalog(path):
    raw = path.read_bytes()
    magic, _, count, keys, values = struct.unpack_from("<5I", raw)
    if magic != 0x950412DE:
        raise ValueError(f"Unsupported gettext format in {path}")

    def field(table, i):
        length, offset = struct.unpack_from("<II", raw, table + 8 * i)
        return raw[offset:offset + length].decode("utf-8")

    return {field(keys, i): field(values, i) for i in range(count)}


def build(texts, vehicles):
    ships = json.loads((ROOT / "Json/ships.json").read_text("utf-8-sig"))["ships"]
    vortex = json.loads(vehicles.read_text("utf-8-sig"))["data"]
    codes, prefixes = {}, {}
    for ship_id, entry in vortex.items():
        code = "IDS_" + entry["name"].split("_")[0].upper()
        prefix = prefixes.setdefault(int(ship_id) & 0xfffff, code[:8])
        if code != f"{prefix}{4095 - (int(ship_id) >> 20):03d}":
            raise ValueError(f"Unexpected ship code {ship_id} {code}")
        codes[ship_id] = code

    target = ROOT / "ShipNames"
    target.mkdir(exist_ok=True)
    output = {}
    for lang, locale in LOCALES.items():
        catalog = read_catalog(texts / locale / "LC_MESSAGES/global.mo")
        rows = []
        for ship_id in sorted(ships):
            if ship_id not in codes:
                # Retired ships must match the archived English short name too.
                code = EXCEPTIONS.get(ship_id)
                if not code:
                    prefix = prefixes[int(ship_id) & 0xfffff]
                    code = f"{prefix}{4095 - (int(ship_id) >> 20):03d}"
                if locale != "en" or catalog[code].split() != ships[ship_id]["name_en-us"].split():
                    raise ValueError(f"Unverified archived ship {ship_id}")
                codes[ship_id] = code
            key = codes[ship_id]
            pair = [catalog[key + "_FULL"], catalog[key]]
            if any(not s.strip() or s.startswith("IDS_") or "\0" in s for s in pair):
                raise ValueError(f"Invalid name {ship_id} {locale}")
            if ship_id in vortex:
                translations = vortex[ship_id]["localization"]
                if pair != [translations[k][locale] for k in ("mark", "shortmark")]:
                    raise ValueError(f"Vortex mismatch {ship_id} {locale}")
            rows.append(f'  "{ship_id}": ' + json.dumps(pair, ensure_ascii=False))
        output[lang] = "{\n" + ",\n".join(rows) + "\n}\n"
    for lang, result in output.items():
        (target / f"{lang}.json").write_bytes(result.encode())
    print(f"{len(ships)} ships, {len(output)} locales, {len(ships.keys() & vortex.keys())} Vortex IDs")


if __name__ == "__main__":
    build(Path(sys.argv[1]), Path(sys.argv[2]))
