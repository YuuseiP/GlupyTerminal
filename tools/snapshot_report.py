"""校验完整账号快照，输出 Excel 可直接打开的中文 CSV。仅使用 Python 标准库。"""

import argparse
import csv
import json
import math
import tempfile
from pathlib import Path


STATS = {'CST_HEALTH': '生命', 'CST_PHYSICALDAMAGE': '攻击', 'CST_MAGICDAMAGE': '魔法力',
         'CST_PHYSICALDEFENSE': '防御%', 'CST_MAGICDEFENSE': '魔法抵抗%',
         'CST_CRITICALCHANCE': '暴击率%', 'CST_CRITICALDAMAGERATE': '暴击伤害%',
         'CST_ELEMENT_DAMAGE': '属性伤害%', 'CST_ELEMENT_RESISTANCE': '属性抵抗%'}
OPTIONS = {'AttackValue': '攻击', 'AttackPercent': '攻击', 'MagicValue': '魔法力', 'MagicPercent': '魔法力',
           'HealthValue': '生命', 'HealthPercent': '生命', 'DefencePercent': '防御',
           'MagicResistancePercent': '魔法抵抗', 'CriticalChancePercent': '暴击率', 'CriticalDamagePercent': '暴击伤害',
           'WaterDamage': '水属性伤害', 'FireDamage': '火属性伤害', 'WindDamage': '风属性伤害',
           'LightDamage': '光属性伤害', 'DarkDamage': '暗属性伤害'}
BOUND_NODE = 'CpntConnectionPotentialStat'
PUBLIC_NODE = 'CpntPublicPotentialStat'
LEGACY_NOTE = '旧版采集，白值与面板口径待核对'


def require(condition, message):
    if not condition:
        raise ValueError(message)


def number(value):
    return type(value) in (float, int) and math.isfinite(value)


def records(snapshot, key, count_key):
    rows = snapshot[key]
    require(len(rows) == snapshot[count_key], f'{key} 数量不符')
    seen = set()
    for row in rows:
        key_id = row['instance']
        require(key_id.isdecimal() and int(key_id) > 0 and key_id not in seen, f'{key} 实例主键异常：{key_id}')
        require(row['name'].strip() and row['Id'] > 0, f'{key} 缺少名称或模板 ID：{key_id}')
        seen.add(key_id)
    return rows


def write_csv(path, header, rows):
    tmp = path.with_suffix('.tmp')
    with tmp.open('w', encoding='utf-8-sig', newline='') as stream:
        writer = csv.writer(stream)
        writer.writerow(header)
        writer.writerows(rows)
    tmp.replace(path)


def delta_text(delta):
    changed = [f"{STATS[key]} {delta[key]:+g}" for key in STATS if delta.get(key, 0)]
    return '；'.join(changed) or '无属性变化'


def check_panel(panel, description, *, delta=False):
    require(isinstance(panel, dict) and set(panel) == set(STATS) and all(map(number, panel.values()))
            and (delta or panel['CST_HEALTH'] > 0), f'{description}的九项属性无效')


def same_panel(left, right):
    return all(math.isclose(left[key], right[key], rel_tol=0, abs_tol=1e-7) for key in STATS)


def node_effect(node):
    definition = node['definition']

    def field(name):
        return definition.get(name, definition.get(name[0].lower() + name[1:], 0))

    effects = []
    if node['stat'] != 'NoneStat' and field('StatValue'):
        raw_value = field('StatValue')
        shown_value = raw_value * 100 if node['percent'] else raw_value
        effects.append(f"{OPTIONS.get(node['stat'], node['stat'])} {shown_value:g}{'%' if node['percent'] else ''}")
    if field('SpDecreaseValue'):
        effects.append(f"SP消耗 -{field('SpDecreaseValue'):g}")
    if field('CooldownDecreaseValue'):
        effects.append(f"冷却 -{field('CooldownDecreaseValue'):g}")
    for name, label in [('AttackRange', '范围配置'), ('AttackRangeCount', '范围格数变化'),
                        ('AddBuffId', '新增效果ID'), ('AddBuffOrder', '新增效果顺序'),
                        ('AddBuffTextOrder', '新增效果文案顺序'), ('ConditionGrade', '所需强化等级'),
                        ('ConditionNodeId', '前置节点ID')]:
        if field(name):
            effects.append(f'{label} {field(name)}')
    for prefix, label in [('AddBuffModifyBuff', '新增效果参数'), ('ModifyBuff', '修改效果参数'),
                          ('ConditionAddBuffModifyBuff', '条件新增效果参数')]:
        values = [(suffix, field(prefix + suffix)) for suffix in ('Order', 'Value', 'Turn', 'MagicValue')]
        if any(value for _, value in values):
            effects.append(label + ' ' + ' / '.join(f'{suffix}={value}' for suffix, value in values if value))
    return '；'.join(effects) or node['type']


def publish_latest(path, snapshot):
    stamp_path = path.parent / 'latest-stamp.js'
    name = json.dumps(path.name)
    stamp = f'globalThis.BD2ReceiveStamp?.({name});\n'
    if stamp_path.exists():
        old_stamp = stamp_path.read_text(encoding='utf-8').strip()
        if old_stamp.startswith('globalThis.BD2ReceiveStamp?.(') and old_stamp > stamp.strip():
            return
    data = json.dumps(snapshot, ensure_ascii=True, separators=(',', ':')).replace('<', r'\u003c')
    for target, text in [('latest-snapshot.js', f'globalThis.BD2ReceiveSnapshot?.({data},{name});\n'),
                         ('latest-stamp.js', stamp)]:
        output = path.parent / target
        with tempfile.NamedTemporaryFile(mode='w', encoding='utf-8', dir=path.parent, delete=False) as staged:
            staged.write(text)
        staging = Path(staged.name)
        try:
            staging.replace(output)
        finally:
            staging.unlink(missing_ok=True)


def report(path, *, check_only=False, publish=False):
    snapshot = json.loads(path.read_text(encoding='utf-8-sig'))
    schema = snapshot.get('schema')
    require(schema in (2, 3) and snapshot['mode'] == 'empty-equipment-list', '不是已校验版本的裸装快照')
    chars = records(snapshot, 'characters', 'characterCount')
    gear = records(snapshot, 'gear', 'gearCount')
    costumes = records(snapshot, 'costumes', 'costumeCount') if schema == 3 else []
    owners = {row['instance']: row['name'] for row in chars}
    generator = snapshot.get('generator')
    legacy = schema == 3 and generator is None
    require(schema != 3 or legacy or generator in ('1.2.0', '1.3.0', '1.3.1', '1.3.2', '1.3.3', '1.3.4', '1.3.5'), f'不支持的采集器版本：{generator}')
    baseline_note = LEGACY_NOTE if legacy else f'{generator} 面板口径'
    resource_rows = []
    if generator in ('1.3.0', '1.3.1', '1.3.2', '1.3.3', '1.3.4', '1.3.5'):
        resources = snapshot['resources']
        require(resources['stackCount'] == len(resources['stacks']), '背包堆叠数量不符')
        require('金币' in resources['balances'] and '希望粉末' in resources['balances'], '货币字段缺失')
        for name, count in resources['balances'].items():
            require(type(count) is int and count >= 0, f'货币数量无效：{name}')
            resource_rows.append(['货币', '', '', name, count, ''])
        for stack in resources['stacks']:
            require(type(stack['Count']) is int and stack['Count'] >= 0, f'道具数量无效：{stack["Id"]}')
            resource_rows.append(['背包', stack['Type'], stack['Id'], stack['name'], stack['Count'], stack['instance']])
    outfit_names = {row['Id']: row['name'] for row in costumes}
    require(len(outfit_names) == len(costumes), '服装模板 ID 重复')
    outfits_by_char = {}
    for outfit in costumes:
        outfits_by_char.setdefault(outfit['UseUniqueCharId'], {})[outfit['Id']] = outfit
        node_ids = {node['Id'] for node in outfit['nodes']}
        require(len(node_ids) == len(outfit['nodes']) and all(node_id > 0 for node_id in node_ids),
                f'服装节点 ID 无效：{outfit["name"]}')
        for field, flag in [('unlockedIds', 'unlocked'), ('disabledIds', 'disabled')]:
            require(set(outfit[field]) == {node['Id'] for node in outfit['nodes'] if node[flag]}
                    and len(outfit[field]) == len(set(outfit[field])), f'潜能状态不一致：{outfit["name"]} / {field}')
        require(set(outfit['disabledIds']) <= set(outfit['unlockedIds']), f'封锁节点未点亮：{outfit["name"]}')
    char_rows, current_rows, gear_rows, node_rows, bind_rows = [], [], [], [], []
    marginal_by_char = {}
    for char in chars:
        stats = char['stats']
        description = f'{char["name"]}（{char["instance"]}）'
        check_panel(stats, description + '的白值')
        category = '支援' if char['IsSupporter'] else '临时' if char['Temporary'] else '常规' if char['Normal'] else '其他'
        char_rows.append([char['instance'], char['name'], char['Id'], category, char['Level'], *(stats[key] for key in STATS)])
        if schema == 3 and char['Normal'] and not char['IsSupporter']:
            binding = char['binding']
            own_outfits = outfits_by_char.get(char['UniqueCharId'], {})
            scenarios = {row['target']: row for row in char['scenarios']}
            require(binding == 0 or binding in own_outfits, f'绑定服装归属无效：{description} / {binding}')
            require(set(scenarios) == {0, *own_outfits} and len(scenarios) == len(char['scenarios']),
                    f'换绑场景缺失、重复或归属无效：{description}')
            current = char.get('currentStats', scenarios[binding]['stats'] if legacy else None)
            check_panel(current, description + '的当前绑定面板（currentStats）')
            if not legacy:
                check_panel(char.get('liveNakedStats'), description + '的客户端裸装面板')
                check_panel(char.get('liveEquippedStats'), description + '的客户端穿戴面板')
                require(same_panel(current, char['liveNakedStats']), f'当前绑定模拟与客户端裸装面板不一致：{description}')
            current_rows.append([char['instance'], char['name'], binding, outfit_names.get(binding, '未绑定'),
                                 baseline_note, '待核对' if legacy else delta_text({key: current[key] - stats[key] for key in STATS}),
                                 *(current[key] for key in STATS)])
            for scenario in char['scenarios']:
                scenario_label = f'{description} / {scenario["target"]}'
                check_panel(scenario['stats'], scenario_label + '的换绑面板')
                check_panel(scenario['delta'], scenario_label + '的换绑差值', delta=True)
                require(same_panel(scenario['delta'], {key: scenario['stats'][key] - current[key] for key in STATS}),
                        f'换绑差值不一致：{scenario_label}')
                bind_rows.append([char['instance'], char['name'], binding, outfit_names.get(binding, '未绑定'),
                                  scenario['target'], outfit_names.get(scenario['target'], '未绑定'), baseline_note, delta_text(scenario['delta']),
                                  *(scenario['stats'][key] for key in STATS)])
            require(same_panel(scenarios[binding]['stats'], current), f'当前绑定场景与当前面板不一致：{description}')
            expected = {(outfit['Id'], node['Id']): outfit['Id'] if node['type'] == BOUND_NODE else binding
                        for outfit in own_outfits.values() for node in outfit['nodes']
                        if node['type'] in (BOUND_NODE, PUBLIC_NODE)}
            marginal = {(row['costume'], row['node']): row for row in char['marginal']}
            require(set(marginal) == set(expected) and len(marginal) == len(char['marginal']),
                    f'属性潜能模拟缺失、重复或归属无效：{description}')
            for node_key, row in marginal.items():
                require(row['target'] == expected[node_key], f'潜能模拟的绑定目标无效：{description} / {node_key}')
                check_panel(row['delta'], f'{description} / {node_key} 的潜能差值', delta=True)
            marginal_by_char.setdefault(char['UniqueCharId'], []).append((char, marginal))
    for outfit in costumes:
        for char, marginal in marginal_by_char.get(outfit['UseUniqueCharId'], [(None, {})]):
            for node in outfit['nodes']:
                simulation = marginal.get((outfit['Id'], node['Id']))
                node_rows.append([char['instance'] if char else '', char['name'] if char else '',
                                  outfit['Id'], outfit['name'], node['Id'], node['type'],
                                  '是' if node['unlocked'] else '否', '是' if node['disabled'] else '否',
                                  node_effect(node), baseline_note, simulation['target'] if simulation else '',
                                  delta_text(simulation['delta']) if simulation else '不适用'])
    for item in gear:
        owner = item['owner']
        require(owner == '0' or owner in owners, f'装备穿戴者未收录：{owner}')
        parts = []
        for slots in [item['main'], item['sub'], [item['exclusive']]]:
            text = []
            for option in slots:
                if option is None:
                    text.append('—')
                    continue
                require(option['Id'] > 0 and option['GroupId'] > 0 and number(option['value']) and number(option['baseValue']),
                        f"装备词条无效：{item['instance']}")
                text.append(f"{OPTIONS.get(option['stat'], option['stat'])} {option['value']:g}{'%' if option['percent'] else ''}")
            parts.append('；'.join(text))
        gear_rows.append([item['instance'], item['name'], item['Id'], item['Level'], item['Grade'], item['SlotType'],
                          '/'.join(map(str, item['rank'])), owner, owners.get(owner, '未穿戴'), *parts])
    if legacy:
        print(LEGACY_NOTE + '。旧文件的当前绑定面板取自对应场景。')
    if publish and not legacy and generator in ('1.2.0', '1.3.0', '1.3.1', '1.3.2', '1.3.3', '1.3.4', '1.3.5'):
        publish_latest(path, snapshot)
    if check_only:
        print(f'校验通过：{len(chars)} 个角色实例，{len(costumes)} 套服装，{len(gear)} 件装备，'
              f'{len(node_rows)} 条潜能节点记录，{len(bind_rows)} 条换绑场景')
        return
    directory = path.with_suffix('')
    directory.mkdir(exist_ok=True)
    white_header = ['实例ID', '角色', '模板ID', '类别', '等级', *STATS.values()]
    if legacy:
        white_header.append('面板口径')
        for row in char_rows:
            row.append(LEGACY_NOTE)
    write_csv(directory / '角色白值.csv', white_header, char_rows)
    if schema == 3:
        write_csv(directory / '当前绑定面板.csv', ['角色实例ID', '角色', '当前绑定服装ID', '当前绑定服装', '面板口径', '相对白值变化',
                                            *(f'当前面板·{label}' for label in STATS.values())], current_rows)
    write_csv(directory / '装备数值.csv', ['实例ID', '装备', '模板ID', '强化', '品质代码', '部位代码', '精炼档位',
                                    '穿戴角色实例ID', '穿戴角色', '主词条', '副词条', '专属词条'], gear_rows)
    if schema == 3:
        write_csv(directory / '潜能节点.csv', ['角色实例ID', '角色', '服装ID', '服装', '节点ID', '节点类型', '已点亮', '已封锁',
                                         '节点原始效果', '面板口径', '模拟绑定服装ID', '点亮后属性变化'], node_rows)
        write_csv(directory / '换绑对比.csv', ['角色实例ID', '角色', '当前绑定服装ID', '当前绑定服装', '目标服装ID', '目标服装',
                                        '面板口径', '相对当前变化', *(f'换绑后面板·{label}' for label in STATS.values())], bind_rows)
    if generator in ('1.3.0', '1.3.1', '1.3.2', '1.3.3', '1.3.4', '1.3.5'):
        write_csv(directory / '账号资源.csv', ['来源', '类型', '道具ID', '名称', '数量', '堆叠实例ID'], resource_rows)
    print(f'校验通过：{len(chars)} 个角色实例，{len(costumes)} 件服装，{len(gear)} 件装备，'
          f'{len(node_rows)} 条潜能节点记录，{len(bind_rows)} 条换绑场景；表格：{directory}')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('snapshot', type=Path)
    parser.add_argument('--check-only', action='store_true', help='校验 JSON，不生成报表')
    parser.add_argument('--publish-latest', action='store_true', help='同步配装器的本地入口')
    args = parser.parse_args()
    try:
        report(args.snapshot, check_only=args.check_only, publish=args.publish_latest)
    except (ValueError, KeyError, TypeError, OSError) as error:
        parser.exit(1, f'快照处理失败：{error}\n')
