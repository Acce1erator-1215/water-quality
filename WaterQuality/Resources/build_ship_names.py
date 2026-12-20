"""Rebuild from the WoWS client's res/texts folder and a saved copy of
https://vortex.worldofwarships.asia/api/encyclopedia/en/vehicles/
Usage: python build_ship_names.py PATH_TO_TEXTS vehicles.json
"""
import json
import os
import struct
import subprocess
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


def try_rust_build(texts, vehicles):
    executable = "water_build_tools.exe" if os.name == "nt" else "water_build_tools"
    tool = Path(os.environ.get("WATER_QUALITY_BUILD_TOOLS",
                              ROOT.parents[1] / "ReplayCore/target/release" / executable))
    if not tool.is_file():
        return None
    try:
        result = subprocess.run(
            [tool, "ship-names", texts, vehicles, ROOT / "Json/ships.json"],
            capture_output=True, check=True,
        )
        data = json.loads(result.stdout)
        if (isinstance(data, dict) and type(data.get("ships")) is int
                and type(data.get("vortex")) is int and isinstance(data.get("locales"), dict)
                and data["locales"].keys() == LOCALES.keys()
                and all(isinstance(output, str) for output in data["locales"].values())):
            return data["locales"], data["ships"], data["vortex"]
    except (OSError, subprocess.CalledProcessError, ValueError):
        pass
    return None


def write_result(output, ship_count, vortex_count):
    target = ROOT / "ShipNames"
    target.mkdir(exist_ok=True)
    for lang in LOCALES:
        (target / f"{lang}.json").write_bytes(output[lang].encode())
    print(f"{ship_count} ships, {len(output)} locales, {vortex_count} Vortex IDs")


def build(texts, vehicles):
    native = try_rust_build(texts, vehicles)
    if native is not None:
        write_result(*native)
        return
    ships = json.loads((ROOT / "Json/ships.json").read_text("utf-8-sig"))["ships"]
    vortex = json.loads(vehicles.read_text("utf-8-sig"))["data"]
    codes, prefixes = {}, {}
    for ship_id, entry in vortex.items():
        code = "IDS_" + entry["name"].split("_")[0].upper()
        prefix = prefixes.setdefault(int(ship_id) & 0xfffff, code[:8])
        if code != f"{prefix}{4095 - (int(ship_id) >> 20):03d}":
            raise ValueError(f"Unexpected ship code {ship_id} {code}")
        codes[ship_id] = code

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
    write_result(output, len(ships), len(ships.keys() & vortex.keys()))


if __name__ == "__main__":
    build(Path(sys.argv[1]), Path(sys.argv[2]))
