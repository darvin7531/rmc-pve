"""Static M0 profile check. Run with Python 3.11+ and PyYAML."""
from base64 import b64decode
from pathlib import Path
import tomllib
import yaml

root = Path(__file__).resolve().parents[1]
resources = root / 'Resources'
config = tomllib.loads((root / 'pve.toml').read_text())
game = config['game']
assert config['net']['max_connections'] == game['soft_max_players'] == 40
assert config['net']['bindto'] == '127.0.0.1' and not config['hub']['advertise']
assert game['lobbyenabled'] and not game['fallbackenabled'] and not game['map_rotation']
assert not any(config['vote'].values()) and not config['events']['enabled']
assert not any(config['shuttle'].values()) and not config['rmc']['planet_map_vote']
assert not config['rmc']['xeno_join_enabled'] and not config['rmc']['auto_balance']
protos = yaml.safe_load((resources / 'Prototypes/_RMCPvE/core.yml').read_text())
index = {(p['type'], p['id']): p for p in protos}
mode = index['gamePreset', game['defaultpreset']]
assert not mode['rules'] and not mode['showInVote']
assert mode['supportedMaps'] == game['map_pool']
assert index['gameMapPool', game['map_pool']]['maps'] == [game['map']]
hub = index['gameMap', game['map']]
world = (resources / hub['mapPath'].lstrip('/')).read_text()
assert '- proto: SpawnPointLatejoin\n' in world
assert hub['mapPath'] == '/Maps/_RMCPvE/waypoint.yml'
for service in ('Arms', 'Liaison', 'Dispatcher', 'Med', 'Food', 'Ops', 'BriefingTable', 'Locker', 'RangeTarget', 'Launch'):
    assert f'- proto: Pve{service}\n' in world, service
# Check fixtures on the actual Waypoint grid, including objects sharing a tile.
waypoint = yaml.load(world, Loader=yaml.BaseLoader)
uids = [e['uid'] for group in waypoint['entities'] for e in group['entities']]
assert len(set(uids)) == len(uids) == int(waypoint['meta']['entityCount'])
cells = {}
for group in waypoint['entities']:
    name = group['proto']
    if not name:
        continue
    if name == 'PveWaypointWideLight':
        name = 'PveWaypointWallLight'
    for entity in group['entities']:
        tr = next(c for c in entity['components'] if c['type'] == 'Transform')
        x, y = map(float, tr['pos'].split(','))
        assert tr['parent'] == '2' and x % 1 == y % 1 == 0.5, (name, tr)
        cell = cells.setdefault((int(x), int(y)), {})
        assert name not in cell, (name, tr)
        cell[name] = tr.get('rot', '0')
        if name in ('RMCBenchLeft', 'RMCBenchRight', 'RMCPlanter', 'RMCPlanterAlt',
                    'CMPottedPlant27', 'RMCWaterCooler') and 12 <= y < 16:
            assert y == 14.5, f"Waypoint: {name} at {tr['pos']} is off the seating row"

# The tube occupies the facing edge of its support, with the emitter in the next tile.
faces = {'0': (0, -1), '3.141592653589793 rad': (0, 1),
         '1.5707963267948966 rad': (1, 0), '-1.5707963267948966 rad': (-1, 0)}
emitters = []
assert any('PveWaypointWallLight' in cell for cell in cells.values())
for (x, y), cell in cells.items():
    assert 'PveDeckLight' not in cell, (x, y)
    if 'RMCPlanterAlt' in cell:
        assert (x + 1, y) not in cells, (x, y, 'wide planter overlaps its neighbor')
    if 'PveGarland' in cell:
        # The strand occupies the middle of the wall, clear of the north/south tube.
        assert len(cell.keys() - {'PveWaypointWallLight'}) == 2 and any(n.startswith('CMWall') for n in cell), (x, y, cell)
        assert faces[cell.get('PveWaypointWallLight', '0')][0] == 0, (x, y, cell)
    if 'PveTableTree' in cell:
        assert set(cell) == {'CMTableWooden', 'PveTableTree'}, (x, y, cell)
    if 'PveWinterTree' in cell:
        assert all((u, v) not in cells for u in range(x - 1, x + 2) for v in range(y, y + 3)
                   if (u, v) != (x, y)), (x, y, cell)
    if 'PveWaypointWallLight' in cell:
        assert len(cell.keys() - {'PveGarland'}) == 2 and any(n.startswith(('CMWall', 'CMAlamoWall')) for n in cell), (x, y, cell)
        dx, dy = faces[cell['PveWaypointWallLight']]
        front = x + dx, y + dy
        emitters.append((front, (x + dx * 0.56, y + dy * 0.56)))
        assert front not in cells, (x, y, front, cells.get(front))
    if 'RMCBannerCM' in cell:
        # The visible cloth spans its anchor and the tile to the west.
        assert all('CMWallMetalAlmayer' in cells.get((i, y), {}) for i in (x - 1, x)), (x, y)
    if 'RMCBenchLeft' in cell:
        assert 'RMCBenchRight' in cells.get((x + 1, y), {}), (x, y)
    if 'CMSeatPassenger' in cell or 'LandingZoneLightOne' in cell:
        name = 'CMSeatPassenger' if 'CMSeatPassenger' in cell else 'LandingZoneLightOne'
        assert faces[cell[name]] == ((1, 0) if x < 24 else (-1, 0)), (name, x, y)
    if any(n.startswith('RMCProp') and 'Computer' in n for n in cell):
        assert any(n.startswith('CMTable') for n in cell), (x, y, cell)
# Measure each room separately: a lamp across a wall cannot light its floor.
# In the west mess and main passage even the furthest tile is within seven metres.
for left, right, bottom, top in ((48, 56, 18, 30), (58, 68, 18, 30), (70, 78, 18, 30),
                                 (48, 78, 12, 16), (48, 61, 1, 10), (63, 78, 1, 10)):
    sources = [point for (u, v), point in emitters if left <= u <= right and bottom <= v <= top]
    for x in range(left, right + 1):
        for y in range(bottom, top + 1):
            assert any((x - u)**2 + (y - v)**2 <= 7**2 for u, v in sources), ('dark Waypoint tile', x, y)
# Colony props are streamed by position. Keep the entire footprint clear, not just the anchor.
colony = yaml.load((resources / 'Maps/_RMCPvE/lv624.yml').read_text(), Loader=yaml.BaseLoader)
ids = [e['uid'] for group in colony['entities'] for e in group['entities']]
assert len(set(ids)) == len(ids) == int(colony['meta']['entityCount'])
placements = {}
for group in colony['entities'][1:]:
    for entity in group['entities']:
        tr, = entity['components']
        x, y = map(float, tr['pos'].split(','))
        assert x % 1 == y % 1 == 0.5 and tr['parent'] == '1', tr
        placements.setdefault((int(x - 0.5), int(y - 0.5)), []).append(group['proto'])
# Each secure room has one shutter, a continuous hull and one card outside all five hulls.
rooms = {
    'Armory': ((-43, -52, -35, -48), (-40, -52), ('CMWeaponPistolM1984Empty', 'CMMagazinePistolM1984', 'RMCAttachmentS5MicroRedDotSight')),
    'Lab': ((27, 19, 32, 23), (28, 19), ('CMHealthAnalyzer', 'RMCDyloveneAutoInjector', 'RMCMaskRebreather')),
    'Vault': ((-39, -6, -34, -2), (-35, -6), ('RMCBriefcase', 'RMCPouchDocumentSmall', 'RMCSpaceCash100')),
    'Medical': ((-30, 14, -26, 19), (-28, 14), ('CMDefibrillator', 'CMTraumaKit10', 'CMBurnKit10')),
    'Quarters': ((5, -59, 11, -54), (7, -54), ('RMCWatchLiaison', 'RMCDrinkAlcoholWhiskey', 'RMCBinoculars')),
}
secure = set()
for room, ((left, bottom, right, top), door, contents) in rooms.items():
    inside = set()
    for x in range(left, right + 1):
        for y in range(bottom, top + 1):
            secure.add((x, y))
            cell = placements.get((x, y), [])
            if (x, y) == door:
                assert cell == [f'Pve{room}Door'], (room, cell)
            elif x in (left, right) or y in (bottom, top):
                assert 'CMWallReinforcedHeavy' in cell, (room, x, y, cell)
            else:
                inside.update(cell)
    assert set(contents) <= inside, (room, set(contents) - inside)
# Count only bare tiles as walkable, so card access cannot depend on climbing furniture.
reachable = {(8, 3)}
pending = list(reachable)
while pending:
    x, y = pending.pop()
    for pos in ((x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)):
        if -64 < pos[0] < 111 and -64 < pos[1] < 31 and pos not in placements and pos not in reachable:
            reachable.add(pos)
            pending.append(pos)
for room, (_, (x, y), _) in rooms.items():
    card, = (pos for pos, items in placements.items() if f'Pve{room}Key' in items)
    assert card not in secure and 'CMTable' in placements[card], (room, card)
    side = 1 if room == 'Quarters' else -1
    assert (x, y + side) in reachable and (x, y - side) not in placements, room
    assert (card[0], card[1] + side) in reachable, (room, card)
# The three solar arrays must be clear of equipment and loose cargo.
arrays = {(x, y) for left, bottom in ((39, 23), (62, 21), (68, 21))
          for x in range(left, left + 3) for y in range(bottom, bottom + 5)}
assert arrays.isdisjoint(placements), arrays.intersection(placements)
for (x, y), names in placements.items():
    for name in names:
        if name.startswith('RMCContainer'):
            if name.endswith('Left'):
                assert name[:-4] + 'Middle' in placements.get((x + 1, y), []), (name, x, y)
                assert name[:-4] + 'Right' in placements.get((x + 2, y), []), (name, x, y)
            width, height = 1, 2
        elif name.startswith(('RMCMachinePropBig', 'RMCPropBodybagPile')):
            width, height = 2, 2
        elif name == 'RMCDrill':
            width, height = 1, 3
        elif name == 'RMCBarrelPileYard':
            width, height = 3, 3
        elif name.startswith(('RMCPropVehicleLoaderTruck', 'RMCPropVehicleAmbulance')):
            width, height = 4, 2
        elif name.startswith('RMCPropVehicleMonoSupron'):
            width, height = 2, 2
        else:
            continue
        for u in range(x, x + width):
            for v in range(y, y + height):
                assert (u, v) not in arrays, (name, x, y, u, v)
                assert (u, v) == (x, y) or (u, v) not in placements, (name, x, y, u, v)
quests = yaml.safe_load((resources / 'Prototypes/_RMCPvE/quests.yml').read_text())
operations = {q['id']: q for q in quests if q['type'] == 'pveQuest' and q.get('scenario', 'Colony') == 'Colony'}
expected = {'lv624', 'hive', 'sweep', 'tags', 'recorder', 'power', 'relay', 'flora', 'tissue', 'hunt', 'armor', 'broadcast', 'supply'}
assert expected <= operations.keys(), expected - operations.keys()
for contract in operations.values():
    assert len(contract['bonuses']) == 2 and contract['category'] and contract['risk'], contract['id']
    assert set(contract['objectives']).isdisjoint(contract['bonuses']), contract['id']
    assert all(value > 0 for value in contract['bonuses'].values()), contract['id']
# The legacy orders are stored by ID, including jobs in progress on older accounts.
prototypes = resources / 'Prototypes/_RMCPvE'
story = {p['id']: p for p in yaml.safe_load((prototypes / 'jobs.yml').read_text()) if p['type'] == 'pveJob'}
assert {'tape', 'chip', 'sample', 'ledger', 'relay', 'filter', 'valve', 'cell'} <= story.keys()
loot = {p['id'] for p in yaml.safe_load((prototypes / 'salvage.yml').read_text()) if p['type'] == 'pveSalvage'}
for key, job in story.items():
    assert job['item'] in loot and job['reward'] > 0, key
    assert 'operation' not in job or job['operation'] in operations, key
station = hub['stations']['Waypoint']
assert 'type: BecomesStation\n      id: Waypoint' in world and '- proto: CMSpawnPointRifleman\n' in world
assert 'BaseStationJobsSpawning' in index['entity', station['stationProto']]['parent']
jobs = next(x for x in station['components'] if x['type'] == 'StationJobs')
assert jobs['availableJobs'] == {'CMRifleman': [-1, -1]}
# The late-join menu only lists jobs from CM departments.
roles = resources / 'Prototypes/_RMC14/Roles'
squad, = yaml.safe_load((roles / 'Jobs/Departments/marine_department.yml').read_text())
parents = {p['id']: p for p in yaml.safe_load((roles / 'cm_jobs_base.yml').read_text())}
assert parents[squad['parent']]['isCM'] and jobs['availableJobs'].keys() <= set(squad['roles'])
ftl = (resources / 'Locale/en-US/_RMCPvE/core.ftl').read_text()
ids = [line.split(' = ', 1)[0] for path in (resources / 'Locale/en-US/_RMCPvE').rglob('*.ftl')
       for line in path.read_text().splitlines() if line and line[0].isalpha() and ' = ' in line]
assert len(ids) == len(set(ids))
# A translated shop card is separate from the equipment seen in a hand or locker.
stock = {key.removeprefix('pve-stock-') for key in ids if key.startswith('pve-stock-')}
assert stock and all('ent-' + item in ids for item in stock), sorted(item for item in stock if 'ent-' + item not in ids)
print(f'PvE localization: {len(stock)} shop entries with physical item names')
assert all(mode[key] + ' = ' in ftl for key in ('name', 'description'))
assert 'rmc-pve-hub-personal-gear = ' in ftl
assert all(f'cmd-pveraid-{key} = ' in ftl for key in ('desc', 'help', 'failed', 'invited', 'roster', 'board', 'flight'))
assert all(f'cmd-pvestash-{key} = ' in ftl for key in ('desc', 'help', 'failed', 'stored', 'empty', 'taken'))
raid = yaml.load((resources / 'Maps/_RMCPvE/raid.yml').read_text(), Loader=yaml.BaseLoader)
assert raid['maps'] == raid['grids'] == ['1'] and raid['meta']['entityCount'] == '2'
_, loot = raid['entities']
assert loot['proto'] == 'CMGauze10'
medical = resources / 'Prototypes/_RMC14/Entities/Objects/Medical/healing.yml'
gauze, = (p for p in yaml.load(medical.read_text(), Loader=yaml.BaseLoader)
          if p['type'] == 'entity' and p['id'] == loot['proto'])
assert any(c['type'] == 'Stack' and c['count'] == '10' for c in gauze['components'])
item, = loot['entities']
position = next(c for c in item['components'] if c['type'] == 'Transform')
assert position['parent'] == '1' and position['pos'] == '9.5,8.5'
components = {c['type']: c for c in raid['entities'][0]['entities'][0]['components']}
assert 'BecomesStation' not in components and components['MapAtmosphere']['space'].lower() == 'false'
chunk = components['MapGrid']['chunks']['0,0']
assert chunk['version'] == '7' and raid['tilemap']['2'] == 'CMFloorPlating'
assert b64decode(chunk['tiles'], validate=True) == bytes([2, 0, 0, 0, 0, 0, 0]) * 256
print('PvE profile, hub spawn, locale and standalone raid grid: OK')
