"""Compare exported double values against raw native rows without the Studio reader."""
import csv
import pathlib
import sys

root = pathlib.Path(sys.argv[1])


def read(path):
    with path.open(encoding='utf-8-sig', newline='') as stream:
        return list(csv.DictReader(stream))


for periodic in (False, True):
    run = root / ('native-periodic' if periodic else 'native')
    out = run / 'output'
    axis = 'phase_s' if periodic else 'time_s'
    table = read(run / 'comparison.csv')
    assert table
    headers = list(table[0])
    assert len(headers) == 3 and headers[0] == axis
    expected = {}
    if periodic:
        for row in read(out / 'periodic_last.csv'):
            t = float(row[axis])
            assert t not in expected
            expected[t] = {f'p_EON_J{j} [Pa]': float(row[f'p_EON_J{j}']) for j in (1, 2)}
    else:
        for row in read(out / 'interfaces.csv'):
            group = expected.setdefault(float(row[axis]), {})
            key = row['junction'] + ' · P [Pa]'
            assert key not in group
            group[key] = float(row['pressure_pa'])
    assert [float(row[axis]) for row in table] == sorted(expected)
    for row in table:
        assert {h: float(row[h]) for h in headers[1:]} == expected[float(row[axis])]
    print(f'{run.name}: {len(table)} rows, both exported pressure traces exactly match raw CSV')

    # Independently read the final native frame and check displayed units and orientation.
    import math
    if periodic:
        last = read(out / 'periodic_last.csv')[-1]
        labels = {r['channel']: r for r in read(out / 'periodic_labels.csv')}
    else:
        fields = read(out / 'fields.csv')
        final = [r for r in fields if r['time_s'] == fields[-1]['time_s']]
        assert len(final) == 20
    for key, field, scale, unit in [('p', 'pressure_pa', 1 / 133.322387415, 'mmHg'),
                                    ('a', 'area_m2', 1e6, 'mm²'), ('q', 'flow_m3_s', 1e6, 'mL/s')]:
        profile = read(run / f'profile-{key}.csv')
        assert len(profile) == 20
        for i, row in enumerate(profile):
            x, y = row.keys()
            assert x == 'x_mm' and y.startswith('D2 · aorta ') and y.endswith(f' [{unit}]')
            value = float(last[f'd2_aorta_{key}_{i}'] if periodic else final[i][field])
            source = labels[f'd2_aorta_{key}_{i}'] if periodic else final[i]
            assert int(source['cell']) == i and source['domain'] == '2'
            assert source['object' if periodic else 'vessel'] == 'aorta'
            distance = float(source['x_m']) * 1000
            assert math.isclose(float(row[x]), distance, rel_tol=1e-14)
            assert math.isclose(float(row[y]), value * scale, rel_tol=1e-14)
    print(f'{run.name}: verified pressure, signed flow and area along all 20 cells')
