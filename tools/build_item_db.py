"""Builds items.json and key-items.json in src/Remnant2Overlay.SaveReader/Data from lib.remnant2.analyzer's db.json.

Usage: python tools/build_item_db.py path/to/lib.remnant2.analyzer/db.json
Source: https://github.com/AndrewSav/lib.remnant2.analyzer (MIT, see THIRD_PARTY_NOTICES.md)
"""
import json
import os
import re
import sys

TYPES = {"weapon", "armor", "ring", "amulet", "mutator", "mod", "relic", "trait", "engram", "fragment"}
FIELDS = ["Id", "Name", "Type", "Subtype", "World", "DropType", "DropReference", "Note",
          "Prerequisite", "Difficulty", "Hardcore", "Coop", "Material", "WeaponOrMod", "ProfileId"]

src = json.load(open(sys.argv[1], encoding="utf-8"))
items = [{k: x[k] for k in FIELDS if k in x}
         for x in src
         if x.get("Type") in TYPES and "ProfileId" in x and not x.get("Disabled")]

# Known requirements the database doesn't have.
EXTRA = {"MetaGem_Supercharger": {"Prerequisite": "Weapon_Dreamcatcher"}}
items = [{k: v for k, v in ((k, EXTRA.get(x["Id"], {}).get(k, x.get(k))) for k in FIELDS) if v is not None} for x in items]
items.sort(key=lambda x: (x["Type"], x["Id"]))


def write(name, data):
    out = os.path.join(os.path.dirname(__file__), "..", "src", "Remnant2Overlay.SaveReader", "Data", name)
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, indent=1, ensure_ascii=False)
        f.write("\n")
    print(f"Wrote {len(data)} items to {os.path.normpath(out)}")


write("items.json", items)

# What the items need that isn't an item of the list itself (quest items, materials, awards), what those need in turn,
# and the names of the events they come from.
KEY_FIELDS = ["Id", "Name", "Type", "World", "DropType", "DropReference", "EventLocation", "Prerequisite", "Material"]
by_id = {x["Id"]: x for x in src}
listed = {x["Id"] for x in items}
key_items = {}
todo = list(items)
while todo:
    x = todo.pop()
    refs = re.split(r"[,|]", ",".join([x.get("Prerequisite", ""), x.get("Material", ""), x.get("DropReference", "")]))
    for ref in (r.strip() for r in refs):
        if ref in by_id and ref not in listed and ref not in key_items:
            key_items[ref] = {k: by_id[ref][k] for k in KEY_FIELDS if k in by_id[ref]}
            todo.append(by_id[ref])
write("key-items.json", sorted(key_items.values(), key=lambda x: (x["Type"], x["Id"])))
