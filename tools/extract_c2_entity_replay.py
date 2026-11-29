"""Export the three evidenced entity observations from hash-verified C1/C2 archives."""
import argparse
import hashlib
import json
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('scene_root', type=Path)
    parser.add_argument('replay', type=Path)
    args = parser.parse_args()
    manifest_path = Path(__file__).resolve().parents[1] / 'docs/migration/scene-assets.json'
    manifest = json.loads(manifest_path.read_text(encoding='utf-8-sig'))
    hashes = {entry['path']: entry['sha256'] for entry in manifest}

    def load(relative):
        data = (args.scene_root / relative).read_bytes()
        if hashlib.sha256(data).hexdigest() != hashes[relative]:
            raise ValueError(f'Archive hash mismatch for {relative}')
        return json.loads(data.decode('utf-8-sig'))

    def chunks(records, address_field, object_address, fields):
        result = []
        for offset, size in fields:
            address = object_address + offset
            for record in records:
                raw = bytes.fromhex(record['hex'])
                start = address - record[address_field]
                if 0 <= start and start + size <= len(raw):
                    result.append(f'{offset} {raw[start:start + size].hex()}')
                    break
            else:
                raise ValueError(f'Missing archived field {offset:#x}')
        return result

    lines = []

    def append(rva, xy, raw_blocks):
        lines.append(f'{rva} {xy[0]} {xy[1]} {len(raw_blocks)}')
        lines.extend(raw_blocks)

    c1 = load('snapshots/C1_qw0037_registry.json')
    npc = c1['result']['objs'][2]
    base = c1['anchor']['module_base']
    fields = [(0x2284, 9), (0x23ec, 8)]
    append(int(npc['vptr'], 16) - base, npc['raw_signed_pair'],
           chunks(c1['live_reads'], 'a', int(npc['address'], 16), fields))

    c2a = load('snapshots/C2A_baseline_20261115163457960.json')
    rabbit = c2a['passes'][0][1]
    fields = [(0x2284, 7), (0x23ec, 8)]
    append(rabbit['vt'] - base, (rabbit['x'], rabbit['y']),
           chunks(c2a['log'], 'a', rabbit['ptr'], fields))

    diff = load('ground_items/ground_item_pickup_diff.json')
    summary = diff['on_ground']
    ground = load(f"ground_items/{summary['source']}")
    item = next(obj for obj in summary['objects'] if obj.get('catalog_key') == 4101)
    fields = [(0x2284, 5), (0x22a4, 4), (0x23ec, 8), (0x24dc, 4)]
    append(item['vtable'] - ground['base'], item['xy'],
           chunks(ground['reads'], 'address', item['address'], fields))
    args.replay.write_text('\n'.join(lines) + '\n', encoding='ascii')


if __name__ == '__main__':
    main()
