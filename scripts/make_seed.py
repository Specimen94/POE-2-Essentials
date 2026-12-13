#!/usr/bin/env python3
"""Generates data/mods.json from RePoE (MIT, github.com/repoe-fork/poe2). Mirrors Services/RePoEImporter.cs."""
import json, re, sys
src = sys.argv[1]; version = sys.argv[2]; out = sys.argv[3]
base_src = src.replace("mods.json", "base_items.json")
PIPED = re.compile(r'\[[^\]|]*\|([^\]]*)\]'); PLAIN = re.compile(r'\[([^\]]*)\]')
RANGE = re.compile(r'\(-?[\d.]+-{1,2}-?[\d.]+\)')
def clean(s): return RANGE.sub('#', PLAIN.sub(r'\1', PIPED.sub(r'\1', s))).strip()
def cat(v, tags):
    if v['domain']=='area' and any(t.startswith('map_key') for t in tags): return 'Waystone'
    if v['domain']=='tablet': return 'Tablet'
    if v['domain']=='sanctum_relic': return 'Relic'
mods = json.load(open(src)); cats = {'Waystone':{}, 'Tablet':{}, 'Relic':{}}
for mid, v in mods.items():
    if v['generation_type'] not in ('prefix','suffix') or not v.get('text'): continue
    tags = {w['tag'] for w in v.get('spawn_weights',[]) if w['weight']>0}
    c = cat(v, tags)
    if not c: continue
    lines = [clean(l) for l in v['text'].split('\n') if l.strip()]
    if not lines: continue
    key = lines[0]
    e = cats[c].setdefault(key, {'id': re.sub(r'\d+$','', mid), 'text': lines[0], 'extra': [], 'kind': v['generation_type'], 'min': None, 'max': None})
    for l in lines[1:]:
        if l not in e['extra']: e['extra'].append(l)
    if v.get('stats') and '#' in lines[0]:
        s = v['stats'][0]; lo, hi = int(s['min']//1), int(s['max']//1)
        e['min'] = lo if e['min'] is None else min(e['min'], lo)
        e['max'] = hi if e['max'] is None else max(e['max'], hi)
# ---- Items (per item class) and Vendor -------------------------------------------------------------
EQUIP = ['Body Armour','Helmet','Gloves','Boots','CrestShield','TowerShield','Targe','Buckler','Focus','Ring','Amulet','Belt','Quiver',
         'One Hand Sword','Two Hand Sword','One Hand Axe','Two Hand Axe','One Hand Mace','Two Hand Mace','Spear','Dagger','Claw',
         'Warstaff','Flail','Wand','Staff','Sceptre','Bow','Crossbow','Talisman']
VENDOR = re.compile(r'resistance|movement speed|maximum life|maximum mana|strength|dexterity|intelligence|all attributes|spirit|'
                    r'level of|rarity of items|attack speed|cast speed|damage', re.I)
bases_json = json.load(open(base_src)); by_class = {c: [] for c in EQUIP}; base_names = {c: [] for c in EQUIP}
for v in bases_json.values():
    if v['item_class'] in by_class and v['release_state'] == 'released' and v['domain'] == 'item':
        by_class[v['item_class']].append(set(v.get('tags', []))); base_names[v['item_class']].append(v['name'])
def weight(v, tagset):
    for w in v['spawn_weights']:
        if w['tag'] == 'default' or w['tag'] in tagset: return w['weight']
    return 0
item_mods = [(k, v) for k, v in mods.items() if v['domain'] == 'item' and v['generation_type'] in ('prefix', 'suffix')
             and v.get('text') and not v.get('is_essence_only')]
def merge(store, mid, v):
    lines = [clean(l) for l in v['text'].split('\n') if l.strip()]
    if not lines: return
    key = lines[0]
    e = store.setdefault(key, {'id': re.sub(r'\d+$', '', mid), 'text': lines[0], 'extra': [], 'kind': v['generation_type'], 'min': None, 'max': None})
    for l in lines[1:]:
        if l not in e['extra']: e['extra'].append(l)
    if v.get('stats') and '#' in lines[0]:
        st = v['stats'][0]; lo, hi = int(st['min']//1), int(st['max']//1)
        e['min'] = lo if e['min'] is None else min(e['min'], lo); e['max'] = hi if e['max'] is None else max(e['max'], hi)
vendor = {}
for c in EQUIP:
    store = {}
    for mid, v in item_mods:
        if any(weight(v, t) > 0 for t in by_class[c]):
            merge(store, mid, v)
            if VENDOR.search(' '.join(clean(l) for l in v['text'].split('\n'))): merge(vendor, mid, v)   # test the cleaned text: raw text has markup such as [Attack|Attack] Speed
    entries = list(store.values())
    for n in sorted(set(base_names[c])): entries.append({'id': 'base:' + n, 'text': n, 'extra': [], 'kind': 'base', 'min': None, 'max': None})
    cats['Item:' + c] = {str(i): e for i, e in enumerate(entries)}
cats['Vendor'] = vendor
cats['TabletType'] = {}
for mid, v in mods.items():
    if v['domain'] == 'tablet' and re.fullmatch(r'TowerAdd.*ToMapsImplicit', mid) and v.get('text'):
        merge(cats['TabletType'], mid, v)
all_bases = sorted({n for c in EQUIP for n in base_names[c]})
db = {'source': 'RePoE (MIT) https://github.com/repoe-fork/poe2; game text (c) Grinding Gear Games', 'version': version, 'generator': 3,
      'bases': all_bases, 'categories': {k: list(d.values()) for k, d in cats.items()}}
json.dump(db, open(out,'w'), indent=1, ensure_ascii=False)
print({k: len(v) for k, v in db['categories'].items()}, len(all_bases))
