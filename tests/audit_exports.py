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
